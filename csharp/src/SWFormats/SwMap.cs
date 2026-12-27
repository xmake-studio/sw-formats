using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace SWFormats
{
    public enum MapObjectKind : byte { Prop = 0, Spawn = 1, CapturePoint = 2, PlayerSpawn = 3 }
    public enum PropCollision : byte { Default = 0, On = 1, Off = 2 }
    public enum Team : byte { DeathMatch = 0, Red = 1, Blue = 2 }
    public enum SpawnType : byte { Ground = 1, Water = 2, Aircraft = 4 }
    public enum FogMode : byte { Linear = 1, Exponential = 2, ExponentialSquared = 3 }

    public sealed class MapEnvironment
    {
        public bool Water = true;
        public bool Ice;
        /// <summary>Invisible walls at the terrain edge.</summary>
        public bool EdgeWalls = true;
        /// <summary>Sun position 0..2, 1 = noon.</summary>
        public float Time = 0.85f;
        /// <summary>0 clear, 1 sunny, 2 cloudy, 3 rain.</summary>
        public byte Weather = 1;
        /// <summary>World units.</summary>
        public float ShadowDistance = SwMap.DefaultShadowDistance;
        public bool Fog;
        public FogMode FogMode = FogMode.Linear;
        public Rgba32 FogColor = new Rgba32(160, 170, 180);
        /// <summary>World units.</summary>
        public float FogDistance = SwMap.DefaultFogDistance;
    }

    public sealed class Terrain
    {
        public float SizeMeters = 1024f;
        public int HeightRes;
        /// <summary>Row-major, index = z * HeightRes + x.</summary>
        public ushort[] Heights;
        public int AlphaRes;
        public ushort[] LayerIds = Array.Empty<ushort>();
        /// <summary>Weights 0..255, index = (z * AlphaRes + x) * LayerCount + layer; each texel sums to 255.</summary>
        public byte[] Splat;

        public float WorldSize => SizeMeters * SwMap.MetersToUnits;
        public int LayerCount => LayerIds.Length;

        public static ushort UnitsToSample(float units) =>
            (ushort)Bin.Clamp(Bin.RoundToInt((units - SwMap.MinHeightUnits) / SwMap.HeightRangeUnits * 65535f), 0, 65535);

        public static float SampleToUnits(ushort sample) => SwMap.MinHeightUnits + sample / 65535f * SwMap.HeightRangeUnits;

        public float HeightUnits(int x, int z) => SampleToUnits(Heights[z * HeightRes + x]);

        public static int NextPowerOfTwo(int v)
        {
            int p = 1;
            while (p < v) p <<= 1;
            return p;
        }

        public static int DefaultHeightRes(float sizeMeters) =>
            Bin.Clamp(NextPowerOfTwo((int)Math.Ceiling(sizeMeters / 2f)), 128, 512) + 1;

        public static int DefaultAlphaRes(float sizeMeters) =>
            Bin.Clamp(NextPowerOfTwo((int)Math.Ceiling(sizeMeters / 2f)), 128, 512);

        public static float ClampSize(float meters) =>
            Bin.Clamp((float)Math.Round(meters / 16f) * 16f, SwMap.MinSizeMeters, SwMap.MaxSizeMeters);

        public static bool IsValidSize(float meters) => !float.IsNaN(meters) && !float.IsInfinity(meters) && meters == ClampSize(meters);
        public static bool IsValidHeightRes(int res) => Array.IndexOf(SwMap.HeightResOptions, res) >= 0;
        public static bool IsValidAlphaRes(int res) => Array.IndexOf(SwMap.AlphaResOptions, res) >= 0;

        /// <param name="heightRes">0 = <see cref="DefaultHeightRes"/>.</param>
        /// <param name="alphaRes">0 = <see cref="DefaultAlphaRes"/>.</param>
        public static Terrain CreateFlat(float sizeMeters, ushort[] layerIds, int heightRes = 0, int alphaRes = 0,
            float groundUnits = SwMap.DefaultGroundUnits)
        {
            sizeMeters = ClampSize(sizeMeters);
            int h = IsValidHeightRes(heightRes) ? heightRes : DefaultHeightRes(sizeMeters);
            int a = IsValidAlphaRes(alphaRes) ? alphaRes : DefaultAlphaRes(sizeMeters);
            var t = new Terrain
            {
                SizeMeters = sizeMeters,
                HeightRes = h,
                Heights = new ushort[h * h],
                AlphaRes = a,
                LayerIds = layerIds,
                Splat = new byte[a * a * layerIds.Length],
            };
            var ground = UnitsToSample(groundUnits);
            for (int i = 0; i < t.Heights.Length; i++) t.Heights[i] = ground;
            if (layerIds.Length > 0)
                for (int i = 0; i < t.Splat.Length; i += layerIds.Length) t.Splat[i] = 255;
            return t;
        }
    }

    public sealed class MapObject
    {
        public MapObjectKind Kind;
        /// <summary>Catalog prop id (props only).</summary>
        public ushort PropId;
        /// <summary>World units, map center at x = z = 0.</summary>
        public Vec3 Position;
        public Quat Rotation = Quat.Identity;
        /// <summary>Capture points: X is the radius.</summary>
        public Vec3 Scale = Vec3.One;
        /// <summary>Props only. Alpha below 255 only for transparent props.</summary>
        public Rgba32? Color;
        /// <summary>Floors of a procedural city building; 0 = as designed.</summary>
        public byte Floors;
        public PropCollision Collision;
        public bool Glow;
        public Team Team;
        public SpawnType SpawnType = SpawnType.Ground;
        public bool Reserve;
        /// <summary>Capture point letter: 0 = A .. 3 = D.</summary>
        public byte Letter;

        public MapObject Clone() => (MapObject)MemberwiseClone();
    }

    /// <summary>Header summary stored uncompressed so menus can filter maps by game mode.</summary>
    public sealed class MapCaps : IEquatable<MapCaps>
    {
        public const int Bytes = 11;
        /// <summary>[team * 3 + typeIndex], typeIndex: 0 ground, 1 water, 2 aircraft.</summary>
        public byte[] SpawnCounts = new byte[9];
        public byte CapturePoints;
        public byte PlayerSpawns;

        public static MapCaps Compute(IEnumerable<MapObject> objects)
        {
            var caps = new MapCaps();
            foreach (var o in objects)
            {
                switch (o.Kind)
                {
                    case MapObjectKind.Spawn:
                        int t = Bin.Clamp((int)o.Team, 0, 2);
                        int ti = o.SpawnType == SpawnType.Water ? 1 : o.SpawnType == SpawnType.Aircraft ? 2 : 0;
                        if (caps.SpawnCounts[t * 3 + ti] < 255) caps.SpawnCounts[t * 3 + ti]++;
                        break;
                    case MapObjectKind.CapturePoint:
                        if (caps.CapturePoints < 255) caps.CapturePoints++;
                        break;
                    case MapObjectKind.PlayerSpawn:
                        if (caps.PlayerSpawns < 255) caps.PlayerSpawns++;
                        break;
                }
            }
            return caps;
        }

        public byte[] ToBytes()
        {
            var b = new byte[Bytes];
            Array.Copy(SpawnCounts, b, 9);
            b[9] = CapturePoints;
            b[10] = PlayerSpawns;
            return b;
        }

        public static MapCaps FromBytes(byte[] b)
        {
            var c = new MapCaps { CapturePoints = b[9], PlayerSpawns = b[10] };
            Array.Copy(b, c.SpawnCounts, 9);
            return c;
        }

        public bool Equals(MapCaps o) => o != null && CapturePoints == o.CapturePoints && PlayerSpawns == o.PlayerSpawns &&
                                         ((ReadOnlySpan<byte>)SpawnCounts).SequenceEqual(o.SpawnCounts);
        public override bool Equals(object obj) => Equals(obj as MapCaps);
        public override int GetHashCode() => HashCode.Combine(CapturePoints, PlayerSpawns, SpawnCounts[0]);
    }

    /// <summary>Header-only view of a map (cheap to read).</summary>
    public sealed class MapHeader
    {
        public string Id;
        public string Name;
        public string Author;
        public long ModifiedTicks;
        public float SizeMeters;
        public MapCaps Caps;
        public byte[] PreviewJpeg;
        public ushort Version;
    }

    /// <summary>A custom map: the content of a .swmap file.</summary>
    public sealed class SwMap
    {
        public const uint Magic = 0x504D5753; // "SWMP"
        public const ushort FormatVersion = 1;
        /// <summary>Prop colors carry alpha. Written only for maps that need it.</summary>
        public const ushort AlphaVersion = 2;
        public const string Extension = ".swmap";

        public const int MaxNameLength = 48;
        public const int MaxAuthorLength = 32;
        /// <summary>Limit of a map used online (hosting, publishing, downloading).</summary>
        public const int MaxOnlineFileBytes = 1024 * 1024;
        public const int MaxLocalFileBytes = 32 * 1024 * 1024;
        public const int MaxObjects = 20000;
        public const int MaxCapturePoints = 4;
        public const int MaxFloors = 40;
        public const float MinScale = 0.05f, MaxScale = 5000f;
        public const float MinObjectY = -1000f, MaxObjectY = 4000f;
        public const int MaxPreviewBytes = 256 * 1024;
        public const int MaxPreviewSide = 1024;

        public const float MinSizeMeters = 128f, MaxSizeMeters = 8000f;
        public const float MetersToUnits = 2f;
        public const int MaxLayers = 4;
        public const float MinHeightUnits = -200f;
        public const float HeightRangeUnits = 1000f;
        public const float DefaultGroundUnits = 4f;
        public static readonly int[] HeightResOptions = { 129, 257, 513, 1025, 2049 };
        public static readonly int[] AlphaResOptions = { 128, 256, 512, 1024 };

        public const int WeatherCount = 4;
        public const float MinShadowDistance = 100f, MaxShadowDistance = 4000f, DefaultShadowDistance = 300f;
        public const float MinFogDistance = 50f, MaxFogDistance = 20000f, DefaultFogDistance = 1500f;

        private const float PositionQuant = 64f;
        private const int MaxBodyBytes = 16 + 2049 * 2049 * 2 + 16 + 1024 * 1024 * 3 + 8 + MaxObjects * 48;

        private const byte ObjYawOnly = 1, ObjUniformScale = 2, ObjFreeScale = 4, ObjColor = 8, ObjFloors = 16,
            ObjCollisionOn = 32, ObjCollisionOff = 64, ObjGlow = 128;
        private const byte PropFlags = 255;
        private const byte MarkerFlags = ObjYawOnly | ObjUniformScale | ObjFreeScale;

        /// <summary>32 lowercase hex characters (a GUID).</summary>
        public string Id = Guid.NewGuid().ToString("N");
        public string Name = "";
        public string Author = "";
        /// <summary>.NET ticks (100 ns since 0001-01-01), UTC.</summary>
        public long ModifiedTicks;
        public byte[] PreviewJpeg;
        public MapEnvironment Env = new MapEnvironment();
        public Terrain Terrain;
        public List<MapObject> Objects = new List<MapObject>();

        public DateTime Modified
        {
            get => new DateTime(ModifiedTicks, DateTimeKind.Utc);
            set => ModifiedTicks = value.ToUniversalTime().Ticks;
        }

        public MapCaps ComputeCaps() => MapCaps.Compute(Objects);

        public static SwMap Create(string name, float sizeMeters = 1024f, ushort[] layerIds = null, int heightRes = 0, int alphaRes = 0) =>
            new SwMap
            {
                Name = name ?? "",
                ModifiedTicks = DateTime.UtcNow.Ticks,
                Terrain = Terrain.CreateFlat(sizeMeters, layerIds ?? new ushort[] { 2, 4, 5, 9 }, heightRes, alphaRes),
            };

        public static SwMap Load(string path, int maxBytes = 0) => Read(File.ReadAllBytes(path), maxBytes);
        public void Save(string path) => File.WriteAllBytes(path, Write());

        /// <summary>Lowercase hex SHA-256 of the file: how the game identifies a map online.</summary>
        public static string ComputeHash(byte[] fileBytes)
        {
            using var sha = SHA256.Create();
            var sb = new StringBuilder(64);
            foreach (var b in sha.ComputeHash(fileBytes)) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        /// <summary>The oldest format version that can hold the map.</summary>
        public ushort VersionFor()
        {
            foreach (var o in Objects)
                if (o.Kind == MapObjectKind.Prop && o.Color is Rgba32 c && c.A < 255)
                    return AlphaVersion;
            return FormatVersion;
        }

        // ------------------------------------------------------------------ write

        /// <summary>Serializes the map, clamping values into range exactly like the game.</summary>
        public byte[] Write()
        {
            CheckTerrain(Terrain);
            var version = VersionFor();
            var body = Deflate(WriteBody(version));

            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(Magic);
                w.Write(version);
                var id = Guid.TryParseExact(Id ?? "", "N", out var g) && g != Guid.Empty ? g : Guid.NewGuid();
                w.Write(id.ToByteArray());
                WriteString(w, MapText.Clean(Name, MaxNameLength));
                WriteString(w, MapText.Clean(Author, MaxAuthorLength));
                w.Write(Math.Max(0, ModifiedTicks));
                w.Write(Terrain.SizeMeters);
                w.Write(ComputeCaps().ToBytes());
                var preview = PreviewJpeg != null && MapJpeg.IsValid(PreviewJpeg) ? PreviewJpeg : Array.Empty<byte>();
                w.Write(preview.Length);
                w.Write(preview);
                w.Write(body.Length);
                w.Write(body);
            }
            return ms.ToArray();
        }

        private static void CheckTerrain(Terrain t)
        {
            if (t == null) throw new ArgumentException("the map has no terrain");
            if (!Terrain.IsValidSize(t.SizeMeters)) throw new ArgumentException("terrain size must be a multiple of 16 m within 128..8000");
            if (!Terrain.IsValidHeightRes(t.HeightRes) || t.Heights == null || t.Heights.Length != t.HeightRes * t.HeightRes)
                throw new ArgumentException("heights must be HeightRes^2 samples");
            if (!Terrain.IsValidAlphaRes(t.AlphaRes)) throw new ArgumentException("bad alpha resolution");
            if (t.LayerIds.Length < 1 || t.LayerIds.Length > MaxLayers) throw new ArgumentException("a terrain has 1..4 layers");
            if (t.Splat == null || t.Splat.Length != t.AlphaRes * t.AlphaRes * t.LayerIds.Length)
                throw new ArgumentException("splat must be AlphaRes^2 * layers bytes");
        }

        private static byte[] Deflate(byte[] data)
        {
            using var ms = new MemoryStream();
            using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, true))
                ds.Write(data, 0, data.Length);
            return ms.ToArray();
        }

        private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        private byte[] WriteBody(ushort version)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                var e = Env;
                w.Write((byte)((e.Water ? 1 : 0) | (e.Ice ? 2 : 0) | (e.EdgeWalls ? 4 : 0) | (e.Fog ? 8 : 0)));
                w.Write(Finite(e.Time) ? Bin.Clamp(e.Time, 0f, 2f) : 0.85f);
                w.Write((byte)Bin.Clamp(e.Weather, 0, WeatherCount - 1));
                w.Write((ushort)Bin.RoundToInt(Bin.Clamp(Finite(e.ShadowDistance) ? e.ShadowDistance : DefaultShadowDistance,
                    MinShadowDistance, MaxShadowDistance)));
                var fogMode = e.FogMode >= FogMode.Linear && e.FogMode <= FogMode.ExponentialSquared ? e.FogMode : FogMode.Linear;
                w.Write((byte)fogMode);
                w.Write(e.FogColor.R);
                w.Write(e.FogColor.G);
                w.Write(e.FogColor.B);
                w.Write((ushort)Bin.RoundToInt(Bin.Clamp(Finite(e.FogDistance) ? e.FogDistance : DefaultFogDistance,
                    MinFogDistance, MaxFogDistance)));

                var t = Terrain;
                w.Write((ushort)t.HeightRes);
                WritePredicted16(w, t.Heights, t.HeightRes);
                w.Write((ushort)t.AlphaRes);
                w.Write((byte)t.LayerCount);
                foreach (var id in t.LayerIds) w.Write(id);
                WriteSplat(w, t);

                Bin.WriteLeb128(w, (uint)Objects.Count);
                float half = t.WorldSize / 2f;
                foreach (var o in Objects) WriteObject(w, o, half, version);
            }
            return ms.ToArray();
        }

        private static float ClampScale(float s) => Finite(s) ? Bin.Clamp(s, MinScale, MaxScale) : 1f;
        private static bool Approximately(float a, float b) => Math.Abs(a - b) < 0.0005f;

        private static float YawOf(Quat q)
        {
            float fx = 2 * (q.X * q.Z + q.W * q.Y);
            float fz = 1 - 2 * (q.X * q.X + q.Y * q.Y);
            if (fx * fx + fz * fz < 1e-6f) return 0f;
            return (float)(Math.Atan2(fx, fz) * 180.0 / Math.PI);
        }

        private static void WriteObject(BinaryWriter w, MapObject o, float half, ushort version)
        {
            bool prop = o.Kind == MapObjectKind.Prop;
            // the game: yaw-only when the Euler x and z angles are within 0.01 degrees of 0
            bool yawOnly = !prop || (Math.Abs(o.Rotation.X) < 1e-4f && Math.Abs(o.Rotation.Z) < 1e-4f);
            byte flags = yawOnly ? ObjYawOnly : (byte)0;

            var s = new Vec3(ClampScale(o.Scale.X), ClampScale(o.Scale.Y), ClampScale(o.Scale.Z));
            if (o.Kind == MapObjectKind.CapturePoint) s = new Vec3(s.X, s.X, s.X);
            bool unit = Approximately(s.X, 1) && Approximately(s.Y, 1) && Approximately(s.Z, 1);
            bool uniform = Approximately(s.X, s.Y) && Approximately(s.X, s.Z);
            if (!unit) flags |= uniform ? ObjUniformScale : ObjFreeScale;

            if (prop)
            {
                if (o.Color.HasValue) flags |= ObjColor;
                if (o.Floors > 0) flags |= ObjFloors;
                if (o.Collision == PropCollision.On) flags |= ObjCollisionOn;
                if (o.Collision == PropCollision.Off) flags |= ObjCollisionOff;
                if (o.Glow) flags |= ObjGlow;
            }

            w.Write((byte)o.Kind);
            w.Write(flags);
            if (prop) Bin.WriteLeb128(w, o.PropId);

            Bin.WriteZigZag(w, Bin.RoundToInt(Bin.Clamp(o.Position.X, -half, half) * PositionQuant));
            Bin.WriteZigZag(w, Bin.RoundToInt(Bin.Clamp(o.Position.Y, MinObjectY, MaxObjectY) * PositionQuant));
            Bin.WriteZigZag(w, Bin.RoundToInt(Bin.Clamp(o.Position.Z, -half, half) * PositionQuant));

            if (yawOnly)
            {
                float yaw = o.Kind == MapObjectKind.CapturePoint ? 0f : YawOf(o.Rotation);
                float rep = yaw - (float)Math.Floor(yaw / 360f) * 360f;
                w.Write((ushort)(Bin.RoundToInt(rep / 360f * 65536f) & 0xFFFF));
            }
            else
            {
                var q = o.Rotation;
                float mag = (float)Math.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
                if (mag == 0) mag = 1;
                w.Write((short)Bin.RoundToInt(q.X / mag * 32767f));
                w.Write((short)Bin.RoundToInt(q.Y / mag * 32767f));
                w.Write((short)Bin.RoundToInt(q.Z / mag * 32767f));
                w.Write((short)Bin.RoundToInt(q.W / mag * 32767f));
            }

            if ((flags & ObjUniformScale) != 0) w.Write(s.X);
            else if ((flags & ObjFreeScale) != 0) { w.Write(s.X); w.Write(s.Y); w.Write(s.Z); }

            if ((flags & ObjColor) != 0)
            {
                var c = o.Color.Value;
                w.Write(c.R); w.Write(c.G); w.Write(c.B);
                if (version >= AlphaVersion) w.Write(c.A);
            }

            if ((flags & ObjFloors) != 0) w.Write((byte)Bin.Clamp(o.Floors, 1, MaxFloors));

            switch (o.Kind)
            {
                case MapObjectKind.Spawn:
                    w.Write((byte)Bin.Clamp((int)o.Team, 0, 2));
                    var type = o.SpawnType == SpawnType.Water || o.SpawnType == SpawnType.Aircraft ? o.SpawnType : SpawnType.Ground;
                    w.Write((byte)((int)type | (o.Reserve ? 0x80 : 0)));
                    break;
                case MapObjectKind.CapturePoint:
                    w.Write((byte)Bin.Clamp(o.Letter, 0, MaxCapturePoints - 1));
                    break;
            }
        }

        private static int Predict16(ushort[] d, int i, int x, int z, int res)
        {
            if (x > 0 && z > 0) return Bin.Clamp(d[i - 1] + d[i - res] - d[i - res - 1], 0, 65535);
            if (x > 0) return d[i - 1];
            if (z > 0) return d[i - res];
            return 0;
        }

        private static int Predict8(byte[] d, int i, int x, int z, int res)
        {
            if (x > 0 && z > 0) return Bin.Clamp(d[i - 1] + d[i - res] - d[i - res - 1], 0, 255);
            if (x > 0) return d[i - 1];
            if (z > 0) return d[i - res];
            return 0;
        }

        private static void WritePredicted16(BinaryWriter w, ushort[] d, int res)
        {
            int n = res * res;
            var lo = new byte[n];
            var hi = new byte[n];
            for (int z = 0, i = 0; z < res; z++)
                for (int x = 0; x < res; x++, i++)
                {
                    var s = (short)(d[i] - Predict16(d, i, x, z, res));
                    var zz = (ushort)((s << 1) ^ (s >> 15));
                    lo[i] = (byte)zz;
                    hi[i] = (byte)(zz >> 8);
                }
            w.Write(lo);
            w.Write(hi);
        }

        private static void WriteSplat(BinaryWriter w, Terrain t)
        {
            int res = t.AlphaRes, layers = t.LayerCount, n = res * res;
            var plane = new byte[n];
            var cur = new byte[n];
            var sum = new int[n];
            for (int l = 0; l < layers - 1; l++)
            {
                for (int i = 0; i < n; i++)
                {
                    cur[i] = (byte)Math.Min(t.Splat[i * layers + l], 255 - sum[i]);
                    sum[i] += cur[i];
                }
                for (int z = 0, i = 0; z < res; z++)
                    for (int x = 0; x < res; x++, i++)
                        plane[i] = (byte)(cur[i] - Predict8(cur, i, x, z, res));
                w.Write(plane);
            }
        }

        private static void WriteString(BinaryWriter w, string s)
        {
            var b = Bin.StrictUtf8.GetBytes(s ?? "");
            Bin.WriteLeb128(w, (uint)b.Length);
            w.Write(b);
        }

        // ------------------------------------------------------------------ read

        /// <summary>Reads only the uncompressed header (cheap; what map lists use).</summary>
        public static MapHeader ReadHeader(byte[] data)
        {
            if (data.Length > MaxLocalFileBytes) throw new FormatException("map file too large");
            using var ms = new MemoryStream(data, false);
            using var r = new BinaryReader(ms, Encoding.UTF8);
            return Guard(() => ReadHeader(r));
        }

        private static T Guard<T>(Func<T> f)
        {
            try { return f(); }
            catch (EndOfStreamException) { throw new FormatException("unexpected end of data"); }
            catch (InvalidDataException e) { throw new FormatException("bad map body: " + e.Message); }
        }

        private static MapHeader ReadHeader(BinaryReader r, bool legacy = false)
        {
            if (r.ReadUInt32() != Magic) throw new FormatException("not a custom map file");
            var version = r.ReadUInt16();
            if (version != FormatVersion && version != AlphaVersion) throw new FormatException("unsupported custom map format");
            Guid id;
            if (legacy)
            {
                if (version != FormatVersion || r.ReadByte() != 32)
                    throw new FormatException("expected a legacy v1 map with a text id");
                if (!Guid.TryParseExact(Encoding.ASCII.GetString(Bin.Exactly(r, 32)), "N", out id))
                    throw new FormatException("bad map id");
            }
            else id = new Guid(Bin.Exactly(r, 16));
            if (id == Guid.Empty) throw new FormatException("bad map id");
            var h = new MapHeader
            {
                Id = id.ToString("N"),
                Name = ReadCleanString(r, MaxNameLength),
                Author = ReadCleanString(r, legacy ? 64 : MaxAuthorLength),
                Version = version,
            };
            if (legacy)
            {
                ReadCleanString(r, 128); // author UID, absent in the current layout
                r.ReadInt64(); // creation time
            }
            h.ModifiedTicks = r.ReadInt64();
            if (h.ModifiedTicks < 0 || h.ModifiedTicks > DateTime.MaxValue.Ticks) throw new FormatException("bad date");
            h.SizeMeters = r.ReadSingle();
            if (!Terrain.IsValidSize(h.SizeMeters)) throw new FormatException("bad map size");
            h.Caps = MapCaps.FromBytes(Bin.Exactly(r, MapCaps.Bytes));
            int previewLen = r.ReadInt32();
            if (previewLen < 0 || previewLen > MaxPreviewBytes) throw new FormatException("bad preview");
            h.PreviewJpeg = Bin.Exactly(r, previewLen);
            if (previewLen > 0 && !MapJpeg.IsValid(h.PreviewJpeg)) throw new FormatException("bad preview");
            return h;
        }

        /// <summary>Parses and fully validates a map.</summary>
        /// <param name="maxBytes">0 = <see cref="MaxLocalFileBytes"/>; use <see cref="MaxOnlineFileBytes"/> for downloads.</param>
        public static SwMap Read(byte[] data, int maxBytes = 0) => ReadMap(data, maxBytes, false);

        /// <summary>Imports an early v1 map with a text GUID. Saving it writes the current layout.</summary>
        public static SwMap ReadLegacy(byte[] data, int maxBytes = 0) => ReadMap(data, maxBytes, true);

        private static SwMap ReadMap(byte[] data, int maxBytes, bool legacy)
        {
            if (data == null || data.Length > (maxBytes > 0 ? maxBytes : MaxLocalFileBytes))
                throw new FormatException("map file too large");
            return Guard(() =>
            {
                using var ms = new MemoryStream(data, false);
                using var r = new BinaryReader(ms, Encoding.UTF8);
                var h = ReadHeader(r, legacy);
                var map = new SwMap
                {
                    Id = h.Id, Name = h.Name, Author = h.Author, ModifiedTicks = h.ModifiedTicks,
                    PreviewJpeg = h.PreviewJpeg.Length > 0 ? h.PreviewJpeg : null,
                };
                int bodyLen = r.ReadInt32();
                if (bodyLen <= 0 || bodyLen != ms.Length - ms.Position) throw new FormatException("bad body length");
                map.ReadBody(Inflate(Bin.Exactly(r, bodyLen)), h.SizeMeters, h.Version, legacy);
                if (!map.ComputeCaps().Equals(h.Caps)) throw new FormatException("header does not match the map");
                return map;
            });
        }

        private static byte[] Inflate(byte[] data)
        {
            using var input = new MemoryStream(data, false);
            using var ds = new DeflateStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = ds.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, read);
                if (output.Length > MaxBodyBytes) throw new FormatException("map body too large");
            }
            return output.ToArray();
        }

        private void ReadBody(byte[] body, float sizeMeters, ushort version, bool legacy)
        {
            using var ms = new MemoryStream(body, false);
            using var r = new BinaryReader(ms, Encoding.UTF8);

            byte envFlags = r.ReadByte();
            if ((envFlags & ~(legacy ? 7 : 15)) != 0) throw new FormatException("bad environment");
            Env = new MapEnvironment
            {
                Water = (envFlags & 1) != 0,
                Ice = (envFlags & 2) != 0,
                EdgeWalls = (envFlags & 4) != 0,
                Fog = (envFlags & 8) != 0,
                Time = r.ReadSingle(),
                Weather = r.ReadByte(),
            };
            if (legacy)
            {
                if (r.ReadSingle() != sizeMeters) throw new FormatException("header does not match the map size");
            }
            else
            {
                Env.ShadowDistance = r.ReadUInt16();
                Env.FogMode = (FogMode)r.ReadByte();
                Env.FogColor = new Rgba32(r.ReadByte(), r.ReadByte(), r.ReadByte());
                Env.FogDistance = r.ReadUInt16();
            }
            if (Env.FogMode < FogMode.Linear || Env.FogMode > FogMode.ExponentialSquared ||
                Env.FogDistance < MinFogDistance || Env.FogDistance > MaxFogDistance)
                throw new FormatException("bad fog");
            if (Env.ShadowDistance < MinShadowDistance || Env.ShadowDistance > MaxShadowDistance)
                throw new FormatException("bad shadow distance");
            if (!Finite(Env.Time) || Env.Time < 0f || Env.Time > 2f || Env.Weather >= WeatherCount)
                throw new FormatException("bad environment");

            var t = new Terrain { SizeMeters = sizeMeters, HeightRes = legacy ? r.ReadInt32() : r.ReadUInt16() };
            if (!Terrain.IsValidHeightRes(t.HeightRes)) throw new FormatException("bad heightmap resolution");
            t.Heights = ReadPredicted16(r, t.HeightRes);
            t.AlphaRes = legacy ? r.ReadInt32() : r.ReadUInt16();
            if (!Terrain.IsValidAlphaRes(t.AlphaRes)) throw new FormatException("bad alphamap resolution");
            int layerCount = r.ReadByte();
            if (layerCount < 1 || layerCount > MaxLayers) throw new FormatException("bad layer count");
            t.LayerIds = new ushort[layerCount];
            for (int i = 0; i < layerCount; i++) t.LayerIds[i] = r.ReadUInt16();
            t.Splat = ReadSplat(r, t.AlphaRes, layerCount);
            Terrain = t;

            uint count = Bin.ReadLeb128(r);
            if (count > MaxObjects) throw new FormatException("too many objects");
            float half = t.WorldSize / 2f + 1f;
            var letters = new bool[MaxCapturePoints];
            Objects = new List<MapObject>((int)count);
            for (int i = 0; i < count; i++)
            {
                var o = ReadObject(r, half, version);
                if (legacy)
                {
                    // Every marker used to end in two bytes, even for unused fields.
                    if (o.Kind == MapObjectKind.CapturePoint) r.ReadByte();
                    else if (o.Kind == MapObjectKind.PlayerSpawn) r.ReadUInt16();
                    if (o.Glow) throw new FormatException("bad object flags");
                }
                if (o.Kind == MapObjectKind.CapturePoint)
                {
                    if (letters[o.Letter]) throw new FormatException("duplicate capture point");
                    letters[o.Letter] = true;
                }
                Objects.Add(o);
            }

            if (legacy && Bin.ReadLeb128(r) != 0) throw new FormatException("unsupported embedded models");
            if (ms.Position != ms.Length) throw new FormatException("unexpected data after the map");
            if (version != VersionFor()) throw new FormatException("bad format version");
        }

        private static ushort[] ReadPredicted16(BinaryReader r, int res)
        {
            int n = res * res;
            var lo = Bin.Exactly(r, n);
            var hi = Bin.Exactly(r, n);
            var d = new ushort[n];
            for (int z = 0, i = 0; z < res; z++)
                for (int x = 0; x < res; x++, i++)
                {
                    int pred = Predict16(d, i, x, z, res);
                    var zz = (ushort)(lo[i] | (hi[i] << 8));
                    var s = (short)((zz >> 1) ^ -(zz & 1));
                    d[i] = (ushort)(pred + s);
                }
            return d;
        }

        private static byte[] ReadSplat(BinaryReader r, int res, int layers)
        {
            int n = res * res;
            var splat = new byte[n * layers];
            var cur = new byte[n];
            var sum = new int[n];
            for (int l = 0; l < layers - 1; l++)
            {
                var plane = Bin.Exactly(r, n);
                for (int z = 0, i = 0; z < res; z++)
                    for (int x = 0; x < res; x++, i++)
                        cur[i] = (byte)(plane[i] + Predict8(cur, i, x, z, res));
                for (int i = 0; i < n; i++)
                {
                    sum[i] += cur[i];
                    if (sum[i] > 255) throw new FormatException("bad texture weights");
                    splat[i * layers + l] = cur[i];
                }
            }
            for (int i = 0; i < n; i++) splat[i * layers + layers - 1] = (byte)(255 - sum[i]);
            return splat;
        }

        private static float ReadScale(BinaryReader r)
        {
            float s = r.ReadSingle();
            if (!Finite(s) || s < MinScale || s > MaxScale) throw new FormatException("bad scale");
            return s;
        }

        private static MapObject ReadObject(BinaryReader r, float half, ushort version)
        {
            var o = new MapObject { Kind = (MapObjectKind)r.ReadByte() };
            if (o.Kind > MapObjectKind.PlayerSpawn) throw new FormatException("bad object kind");
            byte flags = r.ReadByte();
            bool prop = o.Kind == MapObjectKind.Prop;

            if ((flags & ~(prop ? PropFlags : MarkerFlags)) != 0 ||
                (!prop && (flags & ObjYawOnly) == 0) ||
                (flags & (ObjUniformScale | ObjFreeScale)) == (ObjUniformScale | ObjFreeScale) ||
                (flags & (ObjCollisionOn | ObjCollisionOff)) == (ObjCollisionOn | ObjCollisionOff) ||
                (o.Kind == MapObjectKind.CapturePoint && (flags & ObjFreeScale) != 0))
                throw new FormatException("bad object flags");

            if (prop)
            {
                uint id = Bin.ReadLeb128(r);
                if (id > ushort.MaxValue) throw new FormatException("bad prop id");
                o.PropId = (ushort)id;
            }

            o.Position = new Vec3(Bin.ReadZigZag(r) / PositionQuant, Bin.ReadZigZag(r) / PositionQuant, Bin.ReadZigZag(r) / PositionQuant);
            if (Math.Abs(o.Position.X) > half || Math.Abs(o.Position.Z) > half ||
                o.Position.Y < MinObjectY || o.Position.Y > MaxObjectY)
                throw new FormatException("object outside the map");

            if ((flags & ObjYawOnly) != 0)
            {
                ushort yaw = r.ReadUInt16();
                if (o.Kind == MapObjectKind.CapturePoint && yaw != 0) throw new FormatException("bad capture point");
                o.Rotation = Quat.FromYaw(yaw / 65536.0 * 360.0);
            }
            else
            {
                float x = r.ReadInt16() / 32767f, y = r.ReadInt16() / 32767f, z = r.ReadInt16() / 32767f, w = r.ReadInt16() / 32767f;
                float mag = (float)Math.Sqrt(x * x + y * y + z * z + w * w);
                if (mag < 0.9f || mag > 1.1f) throw new FormatException("bad rotation");
                o.Rotation = new Quat(x / mag, y / mag, z / mag, w / mag);
            }

            if ((flags & ObjUniformScale) != 0)
            {
                float s = ReadScale(r);
                o.Scale = new Vec3(s, s, s);
            }
            else if ((flags & ObjFreeScale) != 0)
                o.Scale = new Vec3(ReadScale(r), ReadScale(r), ReadScale(r));

            if ((flags & ObjColor) != 0)
                o.Color = new Rgba32(r.ReadByte(), r.ReadByte(), r.ReadByte(), version >= AlphaVersion ? r.ReadByte() : (byte)255);

            if ((flags & ObjFloors) != 0)
            {
                o.Floors = r.ReadByte();
                if (o.Floors < 1 || o.Floors > MaxFloors) throw new FormatException("bad floor count");
            }

            if (prop)
            {
                o.Collision = (flags & ObjCollisionOn) != 0 ? PropCollision.On
                    : (flags & ObjCollisionOff) != 0 ? PropCollision.Off : PropCollision.Default;
                o.Glow = (flags & ObjGlow) != 0;
            }

            switch (o.Kind)
            {
                case MapObjectKind.Spawn:
                    byte team = r.ReadByte(), b = r.ReadByte();
                    int type = b & 0x7F;
                    if (team > 2 || (type != 1 && type != 2 && type != 4)) throw new FormatException("bad spawn");
                    o.Team = (Team)team;
                    o.SpawnType = (SpawnType)type;
                    o.Reserve = (b & 0x80) != 0;
                    break;
                case MapObjectKind.CapturePoint:
                    o.Letter = r.ReadByte();
                    if (o.Letter >= MaxCapturePoints) throw new FormatException("bad capture point");
                    break;
            }
            return o;
        }

        private static string ReadCleanString(BinaryReader r, int maxChars)
        {
            uint len = Bin.ReadLeb128(r);
            if (len > maxChars * 4) throw new FormatException("string too long");
            string s;
            try { s = Bin.StrictUtf8.GetString(Bin.Exactly(r, (int)len)); }
            catch (ArgumentException) { throw new FormatException("bad text"); }
            if (s != MapText.Clean(s, maxChars)) throw new FormatException("bad text");
            return s;
        }
    }

    /// <summary>The game's sanitizer for player-written map text (names, authors).</summary>
    public static class MapText
    {
        public static string Clean(string s, int maxChars)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(Math.Min(s.Length, maxChars));
            foreach (var c in s)
            {
                if (IsForbidden(c)) continue;
                sb.Append(c == '<' ? '‹' : c == '>' ? '›' : c);
            }
            var result = sb.ToString().Trim();
            if (result.Length > maxChars) result = result.Substring(0, maxChars).TrimEnd();
            if (result.Length > 0 && char.IsHighSurrogate(result[result.Length - 1])) result = result.Substring(0, result.Length - 1);
            return result;
        }

        private static bool IsForbidden(char c) =>
            c < 0x20 || (c >= 0x7F && c <= 0x9F) ||
            (c >= 0x200B && c <= 0x200F) || (c >= 0x2028 && c <= 0x202E) ||
            (c >= 0x2060 && c <= 0x206F) || c == 0xFEFF || c == 0xFFFD;
    }

    /// <summary>Strict check of a map preview: a baseline JPEG as Unity's EncodeToJPG writes it.</summary>
    public static class MapJpeg
    {
        public static bool IsValid(byte[] b) => TryGetSize(b, out _, out _);

        public static bool TryGetSize(byte[] b, out int width, out int height)
        {
            width = height = 0;
            if (b == null || b.Length < 4 || b.Length > SwMap.MaxPreviewBytes || b[0] != 0xFF || b[1] != 0xD8) return false;
            int i = 2;
            bool sof = false;
            while (true)
            {
                if (i + 4 > b.Length || b[i] != 0xFF) return false;
                int marker = b[i + 1];
                int len = (b[i + 2] << 8) | b[i + 3];
                if (len < 2 || i + 2 + len > b.Length) return false;
                switch (marker)
                {
                    case 0xE0: case 0xDB: case 0xC4: case 0xDD:
                        break;
                    case 0xC0:
                        if (sof || len < 8) return false;
                        sof = true;
                        height = (b[i + 5] << 8) | b[i + 6];
                        width = (b[i + 7] << 8) | b[i + 8];
                        if (width < 1 || height < 1 || width > SwMap.MaxPreviewSide || height > SwMap.MaxPreviewSide) return false;
                        break;
                    case 0xDA:
                        if (!sof) return false;
                        return ScanToEnd(b, i + 2 + len);
                    default:
                        return false;
                }
                i += 2 + len;
            }
        }

        private static bool ScanToEnd(byte[] b, int i)
        {
            for (; i < b.Length - 1; i++)
            {
                if (b[i] != 0xFF) continue;
                var next = b[i + 1];
                if (next == 0x00 || (next >= 0xD0 && next <= 0xD7)) { i++; continue; }
                return next == 0xD9 && i + 2 == b.Length;
            }
            return false;
        }
    }
}
