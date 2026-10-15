using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SWFormats.Nrbf;

namespace SWFormats
{
    public sealed class Player
    {
        public Vec3 Position = new Vec3(0, 5, 0);
        /// <summary>Body Euler angles (only Y is used).</summary>
        public Vec3 Rotation;
        /// <summary>Camera pitch in X.</summary>
        public Vec3 CameraRotation;
        /// <summary>Block id per hotbar slot (game: Inventory).</summary>
        public int[] Hotbar;
        public int SelectedSlot;
        /// <summary>game: AdditionalInts (unused; kept for round-trips).</summary>
        public int[] ExtraInts;
        public string[] ExtraStrings;
    }

    /// <summary>The world's map and rules (game: LevelSettings).</summary>
    public sealed class WorldSettings
    {
        /// <summary>game: TextureMapID, terrain coloring of a heightmap world.</summary>
        public int ColorMapId;
        /// <summary>game: _heightMapID. Negative: multiplayer map -(id + 1).</summary>
        public int HeightMapId;
        /// <summary>game: TextureName. Resolves <see cref="HeightMapId"/> by name.</summary>
        public string HeightMapName;
        public bool DisableDestruction = true;
        /// <summary>game: ChangeTime.</summary>
        public bool DayNightCycle;
        /// <summary>game: TimeF2. Sun position minus 2; 0 = default.</summary>
        public float Time = -1.15f;
        public float MinHeight = -4.9f;
        public float MaxHeight = 30.1f;
        /// <summary>World units per heightmap pixel.</summary>
        public float PartScale = 10f;
        /// <summary>game: TextureMapHashCode.</summary>
        public string HeightMapHash;
        public bool Vegetation = true;
        public bool DamageDisplay = true;
        /// <summary>0 clear, 1 sunny, 2 cloudy, 3 rain, 4 snow, 5 storm.</summary>
        public byte Weather = 1;
        /// <summary>32-hex id of the .swmap the world is played on, or null.</summary>
        public string CustomMapId;

        /// <summary>Sun position on the 0..2 scale (1 = noon), as .swmap files store it.</summary>
        public float SunTime => Time + 2f;
    }

    /// <summary>A singleplayer world: the content of a .save file.</summary>
    public sealed class SaveFile
    {
        /// <summary>Assembly that defines the game's classes; current builds write this exact string.</summary>
        public const string Assembly = "Assembly-CSharp, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";
        public const string Extension = ".save";
        public const int HotbarSlots = 25;
        private const string P = "LevelSavingManager+";

        public Player Player = new Player();
        public Structure World = new Structure();
        public WorldSettings Settings = new WorldSettings();
        /// <summary>Very old saves stored roots/blocks as objects instead of a building blob (raw NRBF values).</summary>
        public object LegacyRoots, LegacyBlocks;

        public static SaveFile Load(string path, BlockCatalog catalog = null) => Read(File.ReadAllBytes(path), catalog);
        public void Save(string path) => File.WriteAllBytes(path, Write());

        // ------------------------------------------------------------------ read

        private static Vec3 V(object o) => o is NrbfObject v
            ? new Vec3(v.Get<float>("x"), v.Get<float>("y"), v.Get<float>("z"))
            : Vec3.Zero;

        private static int[] Ints(object o) => o as int[];

        public static SaveFile Read(byte[] data, BlockCatalog catalog = null)
        {
            if (!(NrbfReader.Read(data) is NrbfObject root) || root.ClassName != P + "SaveData")
                throw new FormatException("not a Sandbox World save");

            var s = new SaveFile { World = null, Settings = null };
            if (root["_Player"] is NrbfObject p)
            {
                s.Player = new Player
                {
                    Position = V(p["Position"]),
                    Rotation = V(p["GlobalRotation"]),
                    CameraRotation = V(p["GlobalRotationCamera"]),
                    Hotbar = Ints(p["Inventory"]),
                    SelectedSlot = p.Get<int>("SelectedSlot"),
                    ExtraInts = Ints(p["AdditionalInts"]),
                    ExtraStrings = (p["AdditionalStrings"] as object[])?.Select(x => x as string).ToArray(),
                };
            }

            if (root["building"] is byte[] building && building.Length > 0)
            {
                s.World = ReadBuilding(building, catalog);
                if (root["freezedRoots"] is bool[] frozen && frozen.Length == s.World.Roots.Count)
                    for (int i = 0; i < frozen.Length; i++) s.World.Roots[i].Frozen = frozen[i];
            }

            if (root["Settings"] is NrbfObject st)
            {
                var d = new WorldSettings();
                s.Settings = new WorldSettings
                {
                    ColorMapId = st.Get("TextureMapID", d.ColorMapId),
                    HeightMapId = st.Get("_heightMapID", d.HeightMapId),
                    HeightMapName = st.Get<string>("TextureName"),
                    DisableDestruction = st.Get("DisableDestruction", d.DisableDestruction),
                    DayNightCycle = st.Get("ChangeTime", d.DayNightCycle),
                    Time = st.Get("TimeF2", d.Time),
                    MinHeight = st.Get("MinHeight", d.MinHeight),
                    MaxHeight = st.Get("MaxHeight", d.MaxHeight),
                    PartScale = st.Get("PartScale", d.PartScale),
                    HeightMapHash = st.Get<string>("TextureMapHashCode"),
                    Vegetation = st.Get("EnableVegetation", d.Vegetation),
                    // added in later game versions, absent in older files
                    DamageDisplay = st.Get("EnableDamageDisplay", false),
                    Weather = st.Get("WeatherType", d.Weather),
                    CustomMapId = st.Get<string>("CustomMapId"),
                };
            }

            s.LegacyRoots = root["Roots"];
            s.LegacyBlocks = root["Blocks"];
            return s;
        }

        private static Structure ReadBuilding(byte[] data, BlockCatalog catalog)
        {
            try
            {
                return Structure.Read(data, catalog);
            }
            catch (FormatException) when (data[0] == 8)
            {
                // A development build in mid-2025 wrote high-precision buildings without the 0x80 flag.
                var copy = (byte[])data.Clone();
                copy[0] = 8 | Structure.HighPrecisionFlag;
                return Structure.Read(copy, catalog);
            }
        }

        // ------------------------------------------------------------------ write

        /// <summary>
        /// Serializes the world like the current game: building in high precision, Roots/Blocks null,
        /// one freezedRoots flag per root.
        /// </summary>
        public byte[] Write(BlockCatalog catalog = null, string assembly = Assembly, byte buildingVersion = Structure.LatestVersion)
        {
            if (LegacyRoots != null || LegacyBlocks != null)
                throw new InvalidOperationException("legacy saves cannot be re-written; set LegacyRoots/LegacyBlocks to null to drop them");

            var vec = new ClassSpec
            {
                Name = P + "SerializableVector3", Library = assembly,
                Members = new[]
                {
                    ("x", MemberType.Prim(PrimitiveType.Single)), ("y", MemberType.Prim(PrimitiveType.Single)),
                    ("z", MemberType.Prim(PrimitiveType.Single)),
                },
            };
            var playerCls = new ClassSpec
            {
                Name = P + "Player", Library = assembly,
                Members = new[]
                {
                    ("Position", MemberType.Class(vec.Name)), ("GlobalRotation", MemberType.Class(vec.Name)),
                    ("GlobalRotationCamera", MemberType.Class(vec.Name)), ("Inventory", MemberType.PrimArray(PrimitiveType.Int32)),
                    ("SelectedSlot", MemberType.Prim(PrimitiveType.Int32)), ("AdditionalInts", MemberType.PrimArray(PrimitiveType.Int32)),
                    ("AdditionalStrings", MemberType.StrArray()),
                },
            };
            var settingsCls = new ClassSpec
            {
                Name = P + "LevelSettings", Library = assembly,
                Members = new[]
                {
                    ("TextureMapID", MemberType.Prim(PrimitiveType.Int32)), ("_heightMapID", MemberType.Prim(PrimitiveType.Int32)),
                    ("TextureName", MemberType.Str()), ("DisableDestruction", MemberType.Prim(PrimitiveType.Boolean)),
                    ("ChangeTime", MemberType.Prim(PrimitiveType.Boolean)), ("TimeF2", MemberType.Prim(PrimitiveType.Single)),
                    ("MinHeight", MemberType.Prim(PrimitiveType.Single)), ("MaxHeight", MemberType.Prim(PrimitiveType.Single)),
                    ("PartScale", MemberType.Prim(PrimitiveType.Single)), ("TextureMapHashCode", MemberType.Str()),
                    ("EnableVegetation", MemberType.Prim(PrimitiveType.Boolean)), ("EnableDamageDisplay", MemberType.Prim(PrimitiveType.Boolean)),
                    ("WeatherType", MemberType.Prim(PrimitiveType.Byte)), ("CustomMapId", MemberType.Str()),
                },
            };
            var saveCls = new ClassSpec
            {
                Name = P + "SaveData", Library = assembly,
                Members = new[]
                {
                    ("_Player", MemberType.Class(playerCls.Name)), ("building", MemberType.PrimArray(PrimitiveType.Byte)),
                    ("Roots", MemberType.Class(P + "Root[]")), ("Blocks", MemberType.Class(P + "Block[]")),
                    ("freezedRoots", MemberType.PrimArray(PrimitiveType.Boolean)), ("Settings", MemberType.Class(settingsCls.Name)),
                },
            };

            Instance V3(Vec3 v) => new Instance
            {
                Class = vec, Values = { ["x"] = v.X, ["y"] = v.Y, ["z"] = v.Z },
            };

            var p = Player ?? new Player();
            var player = new Instance
            {
                Class = playerCls,
                Values =
                {
                    ["Position"] = V3(p.Position), ["GlobalRotation"] = V3(p.Rotation), ["GlobalRotationCamera"] = V3(p.CameraRotation),
                    ["Inventory"] = p.Hotbar ?? new int[HotbarSlots], ["SelectedSlot"] = p.SelectedSlot,
                    ["AdditionalInts"] = p.ExtraInts, ["AdditionalStrings"] = p.ExtraStrings,
                },
            };

            var world = World ?? new Structure();
            var building = world.Write(new StructureWriteOptions
            {
                Version = buildingVersion, HighPrecision = buildingVersion >= 8, Catalog = catalog,
            });

            Instance settings = null;
            if (Settings != null)
            {
                var st = Settings;
                settings = new Instance
                {
                    Class = settingsCls,
                    Values =
                    {
                        ["TextureMapID"] = st.ColorMapId, ["_heightMapID"] = st.HeightMapId, ["TextureName"] = st.HeightMapName,
                        ["DisableDestruction"] = st.DisableDestruction, ["ChangeTime"] = st.DayNightCycle, ["TimeF2"] = st.Time,
                        ["MinHeight"] = st.MinHeight, ["MaxHeight"] = st.MaxHeight, ["PartScale"] = st.PartScale,
                        ["TextureMapHashCode"] = st.HeightMapHash, ["EnableVegetation"] = st.Vegetation,
                        ["EnableDamageDisplay"] = st.DamageDisplay, ["WeatherType"] = st.Weather, ["CustomMapId"] = st.CustomMapId,
                    },
                };
            }

            var root = new Instance
            {
                Class = saveCls,
                Values =
                {
                    ["_Player"] = player, ["building"] = building, ["Roots"] = null, ["Blocks"] = null,
                    ["freezedRoots"] = world.Roots.Select(r => r.Frozen).ToArray(), ["Settings"] = settings,
                },
            };
            return NrbfWriter.Write(root);
        }
    }
}
