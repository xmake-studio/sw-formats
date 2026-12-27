using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SWFormats
{
    public sealed class Gradient
    {
        public List<ColorF> ColorKeys = new List<ColorF>();
        public List<float> ColorTimes = new List<float>();
        public List<float> AlphaKeys = new List<float>();
        public List<float> AlphaTimes = new List<float>();
    }

    /// <summary>Trailer of the math block.</summary>
    public sealed class MathData
    {
        public string Expression = "";
        public bool DontClampOutput;
        /// <summary>Input wire indices, 255, output wire indices (see docs/structure.md).</summary>
        public byte[] SlotBlockIndices = Array.Empty<byte>();
        public byte[] SlotIds = Array.Empty<byte>();
    }

    /// <summary>Trailer of the microcontroller.</summary>
    public sealed class MicrocontrollerData
    {
        public string StrippedSource = "";
        public bool RunEveryCycle = true;
        public byte[] SlotBlockIndices = Array.Empty<byte>();
        public byte[] SlotIds = Array.Empty<byte>();
        public List<byte[]> DataBlobs = new List<byte[]>();

        /// <summary>The program as the player sees it (<c>[@k]</c> markers expanded).</summary>
        public string Source
        {
            get => Script.Decode(StrippedSource, DataBlobs);
            set => (StrippedSource, DataBlobs) = Script.Encode(value);
        }
    }

    /// <summary>A block's settings panel. Which index means what depends on the block type.</summary>
    public sealed class BlockSettings
    {
        /// <summary>Checkboxes (game: Ticks).</summary>
        public List<bool> Toggles = new List<bool>();
        /// <summary>Sliders and number fields (game: Values).</summary>
        public List<float> Values = new List<float>();
        /// <summary>Block pickers (game: Fields): indices into <see cref="Structure.Blocks"/>, -1 = none.</summary>
        public List<List<int>> BlockRefs = new List<List<int>>();
        /// <summary>Dropdown selections (game: DropFields).</summary>
        public List<int> Dropdowns = new List<int>();
        public List<ColorF> Colors = new List<ColorF>();
        public List<Gradient> Gradients = new List<Gradient>();
        public List<Vec3> Vectors = new List<Vec3>();
        /// <summary><see cref="MathData"/>, <see cref="MicrocontrollerData"/> or null.</summary>
        public object Custom;
    }

    /// <summary>A bearing/absorber-like block holding another block (game: BearingConectedBlock).</summary>
    public sealed class Joint
    {
        /// <summary>Index of the held block in <see cref="Structure.Blocks"/>.</summary>
        public int Target;
        /// <summary>Version 9+: holds a block of another, existing root.</summary>
        public bool External;
        /// <summary>Version 10+: rest pose of the held block in the joint block's local space.</summary>
        public Vec3? RestPosition;
        public Quat? RestRotation;
    }

    public sealed class Block
    {
        public int Id;
        public int Root;
        /// <summary>World units.</summary>
        public Vec3 Position;
        /// <summary>Unity Euler angles in degrees.</summary>
        public Vec3 Rotation;
        /// <summary>Player-given name, or null.</summary>
        public string Name;
        /// <summary>Interaction state 0..1, e.g. switch or slider position (game: EnableState).</summary>
        public float State;
        /// <summary>game: EnableStateCurrent.</summary>
        public float EnableState;
        public Joint Joint;
        /// <summary>Indices of the blocks this block's output is wired to (65535 = missing).</summary>
        public List<int> Wires = new List<int>();
        /// <summary>game: AdditionalInts.</summary>
        public List<int> ExtraInts = new List<int>();
        public BlockSettings Settings;
        /// <summary>Paint color, or null when unpainted.</summary>
        public Rgba32? Color;
        /// <summary>Paint levels from 0 to 14. Null keeps that channel's material default.</summary>
        public int? Metallic, Smoothness;
        public bool HasPaintOverride => Color.HasValue && (Metallic.HasValue || Smoothness.HasValue);
    }

    /// <summary>A rigid body: blocks that move together.</summary>
    public sealed class Root
    {
        public Vec3 Position;
        public Vec3 Rotation;
        /// <summary>Only stored by .save files (freezedRoots).</summary>
        public bool Frozen;
        /// <summary>As read from the file (version 1+). Recomputed when writing.</summary>
        public Vec3? BoundsCenter, BoundsSize;
        /// <summary>As read from the file (version 2+). Recomputed when writing.</summary>
        public int? LastBlockIndex;
    }

    public sealed class StructureWriteOptions
    {
        public byte Version = Structure.LatestVersion;
        /// <summary>Raw floats instead of quantized positions/rotations (version 8+). The game uses it inside .save files.</summary>
        public bool HighPrecision;
        /// <summary>gzip the output (the form buildings travel over the network in).</summary>
        public bool Compress;
        public BlockCatalog Catalog;
    }

    /// <summary>A building: the content of a .structure file and of a .save's world.</summary>
    public sealed class Structure
    {
        public const byte LatestVersion = 10;
        /// <summary>First byte of gzip; never used as a version.</summary>
        public const byte GzipReservedVersion = 31;
        public const byte PaintFlag = 0x40;
        public const byte HighPrecisionFlag = 0x80;

        private const float RotMult = ushort.MaxValue / 360f;

        public List<Root> Roots = new List<Root>();
        public List<Block> Blocks = new List<Block>();
        /// <summary>Version the data was read from.</summary>
        public byte Version = LatestVersion;
        public bool HighPrecision;

        public static Structure Load(string path, BlockCatalog catalog = null) => Read(File.ReadAllBytes(path), catalog);

        public void Save(string path, StructureWriteOptions options = null) => File.WriteAllBytes(path, Write(options));

        public IEnumerable<Block> BlocksOf(int rootIndex) => Blocks.Where(b => b.Root == rootIndex);

        public static bool IsGzip(byte[] data) => data.Length >= 18 && data[0] == 0x1F && data[1] == 0x8B && data[2] == 8;

        // ------------------------------------------------------------------ read

        /// <summary>Parses a building; gzip-compressed input is detected and unpacked.</summary>
        public static Structure Read(byte[] data, BlockCatalog catalog = null)
        {
            if (IsGzip(data))
            {
                using var gz = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
                using var ms = new MemoryStream();
                gz.CopyTo(ms);
                data = ms.ToArray();
            }

            catalog ??= BlockCatalog.Default;
            using var stream = new MemoryStream(data, false);
            using var r = new BinaryReader(stream, Encoding.UTF8);
            try
            {
                var s = Read(r, catalog);
                if (stream.Position != stream.Length)
                    throw new FormatException($"{stream.Length - stream.Position} unexpected bytes after the building");
                return s;
            }
            catch (EndOfStreamException)
            {
                throw new FormatException("unexpected end of data");
            }
        }

        private static Structure Read(BinaryReader r, BlockCatalog catalog)
        {
            byte header = r.ReadByte();
            bool hp = (header & HighPrecisionFlag) != 0;
            bool paint = (header & PaintFlag) != 0;
            byte version = (byte)(header & 0x3F);
            if (paint && version == 0)
                throw new FormatException("paint overrides need version 1 or newer");
            if (version > LatestVersion)
                throw new FormatException($"building version {version} is newer than this library ({LatestVersion})");

            ushort[] colors = null;
            ushort[] rotations = null;
            bool singleByteRot = false;

            if (version > 5 && !hp)
            {
                byte nc = r.ReadByte();
                ushort nr = r.ReadUInt16();
                if (nc != byte.MaxValue)
                {
                    colors = new ushort[nc];
                    for (int i = 0; i < nc; i++) colors[i] = r.ReadUInt16();
                }
                if (nr != ushort.MaxValue)
                {
                    singleByteRot = nr <= 256;
                    rotations = new ushort[nr * 3];
                    for (int i = 0; i < rotations.Length; i++) rotations[i] = r.ReadUInt16();
                }
            }

            var s = new Structure { Version = version, HighPrecision = hp };

            int rootCount = r.ReadUInt16();
            var mults = new Vec3[rootCount];
            for (int i = 0; i < rootCount; i++)
            {
                var root = new Root { Position = Bin.ReadVec3(r), Rotation = Bin.ReadVec3(r) };
                if (version >= 1)
                {
                    root.BoundsCenter = Bin.ReadVec3(r);
                    root.BoundsSize = Bin.ReadVec3(r);
                    mults[i] = PositionMultiplier(root.BoundsSize.Value);
                }
                if (version >= 2) root.LastBlockIndex = r.ReadUInt16();
                s.Roots.Add(root);
            }

            int blockCount = r.ReadUInt16();
            int rootIndex = 0;
            for (int i = 0; i < blockCount; i++)
            {
                if (version >= 2 && rootIndex + 1 < rootCount && i > s.Roots[rootIndex].LastBlockIndex)
                    rootIndex++;
                s.Blocks.Add(ReadBlock(r, s, version, hp, paint, catalog, mults, rootIndex, colors, rotations, singleByteRot));
            }

            return s;
        }

        private static Vec3 PositionMultiplier(Vec3 size) =>
            new Vec3(1f / size.X * short.MaxValue, 1f / size.Y * short.MaxValue, 1f / size.Z * short.MaxValue);

        private static Block ReadBlock(BinaryReader r, Structure s, byte version, bool hp, bool paint, BlockCatalog catalog,
            Vec3[] mults, int rootIndex, ushort[] colors, ushort[] rotations, bool singleByteRot)
        {
            var b = new Block();
            bool hasOverride = false;
            float x, y, z;
            if (version == 0 || hp)
            {
                x = r.ReadSingle(); y = r.ReadSingle(); z = r.ReadSingle();
            }
            else
            {
                // In a signed 15-bit offset, bits 15 and 14 normally match.
                short offset = r.ReadInt16();
                hasOverride = paint && (offset < -16384 || offset > 16383);
                x = hasOverride ? offset ^ 0x4000 : offset;
                y = r.ReadInt16(); z = r.ReadInt16();
            }

            if (hp)
            {
                b.Rotation = Bin.ReadVec3(r);
                // The sign bit also carries the flag when the X angle is -0.0.
                hasOverride = paint && BitConverter.SingleToInt32Bits(b.Rotation.X) < 0;
                if (hasOverride) b.Rotation.X = -b.Rotation.X;
            }
            else if (rotations != null)
            {
                int id = singleByteRot ? r.ReadByte() : r.ReadUInt16();
                if (id * 3 >= rotations.Length) throw new FormatException("rotation index out of range");
                b.Rotation = new Vec3(rotations[id * 3] / RotMult, rotations[id * 3 + 1] / RotMult, rotations[id * 3 + 2] / RotMult);
            }
            else
            {
                b.Rotation = new Vec3(r.ReadUInt16() / RotMult, r.ReadUInt16() / RotMult, r.ReadUInt16() / RotMult);
            }

            b.Id = r.ReadByte();
            if (!catalog.TryGet(b.Id, out var info))
                throw new FormatException($"unknown block id {b.Id}");

            b.Root = version < 2 ? r.ReadByte() : rootIndex;
            if (b.Root >= s.Roots.Count) throw new FormatException("block refers to a missing root");

            byte flags = r.ReadByte();
            bool hasName = (flags & 1) != 0, hasWires = (flags & 2) != 0, noSettings = (flags & 4) != 0,
                noColor = (flags & 8) != 0, noJoint = (flags & 16) != 0, noInts = (flags & 32) != 0,
                stateIsInt = (flags & 64) != 0, hasState = (flags & 128) != 0;

            if (version > 0 && !hp)
            {
                var root = s.Roots[b.Root];
                var m = mults[b.Root];
                var c = root.BoundsCenter.Value;
                b.Position = new Vec3((short)x / m.X + c.X, (short)y / m.Y + c.Y, (short)z / m.Z + c.Z);
            }
            else
            {
                b.Position = new Vec3(x, y, z);
            }

            bool full = version == 0 || !info.Stateless;

            if (full || (version >= 3 && hasState))
                b.EnableState = stateIsInt ? r.ReadByte() : r.ReadByte() / 255f;

            if (full)
            {
                if (hasName) b.Name = r.ReadString();
                b.State = Math.Min(r.ReadByte() / 254f, 1f);
                if (!noJoint)
                {
                    int raw = r.ReadUInt16();
                    var j = new Joint { Target = raw };
                    if (version >= 9)
                    {
                        j.External = (raw & 0x8000) != 0;
                        j.Target = raw & 0x7FFF;
                    }
                    if (version >= 10 && r.ReadBoolean())
                    {
                        j.RestPosition = Bin.ReadVec3(r);
                        j.RestRotation = new Quat(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    }
                    b.Joint = j;
                }
                if (hasWires)
                {
                    int n = version == 0 ? r.ReadUInt16() : r.ReadByte();
                    for (int i = 0; i < n; i++) b.Wires.Add(r.ReadUInt16());
                }
            }

            if (!noInts && full)
            {
                int n = version == 0 ? r.ReadUInt16() : r.ReadByte();
                for (int i = 0; i < n; i++) b.ExtraInts.Add(r.ReadInt32());
            }

            if (!noSettings && full)
                b.Settings = ReadSettings(r, version, info);

            if (!noColor)
            {
                if (version == 0)
                    b.Color = new Rgba32(r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte());
                else if (colors != null)
                {
                    int ci = r.ReadByte();
                    if (ci >= colors.Length) throw new FormatException("color index out of range");
                    b.Color = Rgba32.FromRgb565(colors[ci]);
                }
                else
                    b.Color = Rgba32.FromRgb565(r.ReadUInt16());
                if (hasOverride)
                {
                    byte packed = r.ReadByte();
                    int metallic = packed >> 4, smoothness = packed & 15;
                    if (metallic != 15) b.Metallic = metallic;
                    if (smoothness != 15) b.Smoothness = smoothness;
                }
            }

            return b;
        }

        private static ColorF ReadColor(BinaryReader r) =>
            new ColorF(r.ReadByte() / 255f, r.ReadByte() / 255f, r.ReadByte() / 255f, r.ReadByte() / 255f);

        private static Gradient ReadGradient(BinaryReader r)
        {
            var g = new Gradient();
            int n = r.ReadUInt16();
            for (int i = 0; i < n; i++) g.ColorKeys.Add(ReadColor(r));
            n = r.ReadUInt16();
            for (int i = 0; i < n; i++) g.ColorTimes.Add(r.ReadSingle());
            n = r.ReadUInt16();
            for (int i = 0; i < n; i++) g.AlphaKeys.Add(r.ReadSingle());
            n = r.ReadUInt16();
            for (int i = 0; i < n; i++) g.AlphaTimes.Add(r.ReadSingle());
            return g;
        }

        /// <summary>The game folds the y of the two size vectors into the centers.</summary>
        private static void FoldCustomShape(List<Vec3> v)
        {
            if (v.Count < 4) return;
            var a = v[0]; a.Y += v[1].Y * 0.5f; v[0] = a;
            var c = v[2]; c.Y += v[3].Y * -0.5f; v[2] = c;
            var b = v[1]; b.Y = 0; v[1] = b;
            var d = v[3]; d.Y = 0; v[3] = d;
        }

        private static float MapBack(ushort x, float c, float d) => (float)x / ushort.MaxValue * (d - c) + c;

        private static ushort Map(float x, float a, float b) => a == b ? (ushort)0 : Bin.TruncUShort((x - a) / (b - a) * ushort.MaxValue);

        private static BlockSettings ReadSettings(BinaryReader r, byte version, BlockInfo info)
        {
            var s = new BlockSettings();
            if (version == 0)
            {
                int n = r.ReadUInt16();
                for (int i = 0; i < n; i++) s.Toggles.Add(r.ReadBoolean());
                n = r.ReadUInt16();
                for (int i = 0; i < n; i++) s.Values.Add(r.ReadSingle());
                int fields = r.ReadUInt16();
                if (fields >= ushort.MaxValue / 2)
                {
                    fields -= ushort.MaxValue / 2;
                    n = r.ReadUInt16();
                    for (int i = 0; i < n; i++) s.Vectors.Add(Bin.ReadVec3(r));
                    if (info.CustomShape) FoldCustomShape(s.Vectors);
                }
                for (int f = 0; f < fields; f++)
                {
                    var refs = new List<int>();
                    n = r.ReadUInt16();
                    for (int i = 0; i < n; i++) refs.Add(r.ReadInt32());
                    s.BlockRefs.Add(refs);
                }
                n = r.ReadUInt16();
                for (int i = 0; i < n; i++) s.Dropdowns.Add(r.ReadInt32());
                n = r.ReadUInt16();
                for (int i = 0; i < n; i++) s.Colors.Add(ReadColor(r));
                n = r.ReadUInt16();
                for (int i = 0; i < n; i++) s.Gradients.Add(ReadGradient(r));
            }
            else
            {
                int n = r.ReadByte();
                if (version < 5)
                {
                    for (int i = 0; i < n; i++) s.Toggles.Add(r.ReadBoolean());
                }
                else
                {
                    var packed = Bin.Exactly(r, (n + 7) / 8);
                    for (int i = 0; i < n; i++) s.Toggles.Add((packed[i / 8] & (0x80 >> (i % 8))) != 0);
                }

                n = r.ReadByte();
                for (int i = 0; i < n; i++) s.Values.Add(r.ReadSingle());

                int fields = r.ReadByte();
                if (info.CustomShape)
                {
                    sbyte lo = r.ReadSByte(), hi = r.ReadSByte();
                    for (int i = 0; i < fields; i++)
                    {
                        float vx = MapBack(r.ReadUInt16(), lo, hi);
                        float vy = version >= 7 && i % 2 == 1 ? 0 : MapBack(r.ReadUInt16(), lo, hi);
                        float vz = MapBack(r.ReadUInt16(), lo, hi);
                        s.Vectors.Add(new Vec3(vx, vy, vz));
                    }
                    if (version < 4) FoldCustomShape(s.Vectors);
                    fields = 0;
                }
                else if (fields >= byte.MaxValue / 2)
                {
                    fields -= byte.MaxValue / 2;
                    n = r.ReadByte();
                    for (int i = 0; i < n; i++) s.Vectors.Add(Bin.ReadVec3(r));
                }

                for (int f = 0; f < fields; f++)
                {
                    var refs = new List<int>();
                    n = r.ReadByte();
                    for (int i = 0; i < n; i++)
                    {
                        if (version < 5) refs.Add(r.ReadInt32());
                        else
                        {
                            int v = r.ReadUInt16();
                            refs.Add(v == ushort.MaxValue ? -1 : v);
                        }
                    }
                    s.BlockRefs.Add(refs);
                }

                if (version < 5)
                {
                    n = r.ReadByte();
                    for (int i = 0; i < n; i++) s.Dropdowns.Add(r.ReadInt32());
                    n = r.ReadByte();
                    for (int i = 0; i < n; i++) s.Colors.Add(ReadColor(r));
                    n = r.ReadByte();
                    for (int i = 0; i < n; i++) s.Gradients.Add(ReadGradient(r));
                }
                else
                {
                    byte b = r.ReadByte();
                    for (int i = 0; i < (b & 0x3F); i++) s.Dropdowns.Add(r.ReadByte());
                    if ((b & 0x40) != 0)
                    {
                        n = r.ReadByte();
                        for (int i = 0; i < n; i++) s.Colors.Add(ReadColor(r));
                    }
                    if ((b & 0x80) != 0)
                    {
                        n = r.ReadByte();
                        for (int i = 0; i < n; i++) s.Gradients.Add(ReadGradient(r));
                    }
                }
            }

            if (info.CustomData == CustomData.Math)
            {
                int n = r.ReadUInt16();
                s.Custom = new MathData
                {
                    DontClampOutput = (n & 0x8000) != 0,
                    Expression = Encoding.ASCII.GetString(Bin.Exactly(r, n & 0x7FFF)),
                    SlotBlockIndices = Bin.Exactly(r, r.ReadByte()),
                    SlotIds = Bin.Exactly(r, r.ReadByte()),
                };
            }
            else if (info.CustomData == CustomData.Microcontroller)
            {
                int n = r.ReadUInt16();
                var c = new MicrocontrollerData
                {
                    RunEveryCycle = (n & 0x8000) == 0,
                    StrippedSource = Encoding.UTF8.GetString(Bin.Exactly(r, n & 0x7FFF)),
                    SlotBlockIndices = Bin.Exactly(r, r.ReadByte()),
                    SlotIds = Bin.Exactly(r, r.ReadByte()),
                };
                int blobs = r.ReadUInt16();
                for (int i = 0; i < blobs; i++)
                    c.DataBlobs.Add(Bin.Exactly(r, Math.Max(r.ReadInt32(), 0)));
                s.Custom = c;
            }

            return s;
        }

        // ------------------------------------------------------------------ write

        /// <summary>
        /// Serializes the building like the game. The version is raised when the data needs a newer one
        /// (paint overrides need 1, external joints 9, joint rest poses 10).
        /// </summary>
        public byte[] Write(StructureWriteOptions options = null)
        {
            options ??= new StructureWriteOptions();
            var catalog = options.Catalog ?? BlockCatalog.Default;
            byte version = options.Version;
            if (version > LatestVersion) throw new ArgumentException($"version must be 0..{LatestVersion}");
            bool paint = Blocks.Any(b => b.HasPaintOverride);
            if (paint && version == 0) version = 1;
            foreach (var b in Blocks)
                if (b.Joint != null && b.Joint.External)
                    version = Math.Max(version, b.Joint.RestPosition.HasValue ? (byte)10 : (byte)9);
            bool hp = options.HighPrecision;
            if (hp && version < 8) throw new ArgumentException("high precision needs version 8 or newer");
            Validate(catalog, version);

            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
                WriteTo(w, version, hp, paint, catalog);

            var bytes = ms.ToArray();
            if (!options.Compress) return bytes;
            using var outMs = new MemoryStream();
            using (var gz = new GZipStream(outMs, CompressionLevel.Optimal, true))
                gz.Write(bytes, 0, bytes.Length);
            return outMs.ToArray();
        }

        private void Validate(BlockCatalog catalog, byte version)
        {
            if (Roots.Count > ushort.MaxValue || Blocks.Count > ushort.MaxValue)
                throw new ArgumentException("at most 65535 roots and 65535 blocks");
            int prev = 0;
            var used = new HashSet<int>();
            for (int i = 0; i < Blocks.Count; i++)
            {
                var b = Blocks[i];
                if (b.Root < 0 || b.Root >= Roots.Count) throw new ArgumentException($"block {i}: root {b.Root} does not exist");
                if (version >= 2 && b.Root < prev)
                    throw new ArgumentException($"version 2+ needs blocks grouped by root in ascending order (block {i}); call SortBlocksByRoot() first");
                prev = b.Root;
                used.Add(b.Root);
                if (b.Id < 0 || b.Id > 255 || !catalog.Contains(b.Id)) throw new ArgumentException($"block {i}: unknown block id {b.Id}");
                if (b.Metallic is < 0 or > 14 || b.Smoothness is < 0 or > 14)
                    throw new ArgumentException($"block {i}: metallic and smoothness must be 0..14 or null");
                if (b.Wires.Count > 255 || b.ExtraInts.Count > 255) throw new ArgumentException($"block {i}: at most 255 wires / extra ints");
            }
            if (version >= 2 && used.Count > 0 && used.Max() + 1 != used.Count)
                throw new ArgumentException("version 2+ cannot store an empty root before a non-empty one; call SortBlocksByRoot()");
        }

        private static ushort[] QuantizeRotation(Vec3 rot)
        {
            var q = new ushort[3];
            for (int k = 0; k < 3; k++)
            {
                float a = rot[k] % 360f;
                if (a < 0) a += 360f;
                q[k] = Bin.TruncUShort(a * RotMult);
            }
            return q;
        }

        private static (Vec3 center, Vec3 size) RootBounds(Root root, IEnumerable<Block> blocks)
        {
            // UnityEngine.Bounds(root.Position, Vector3.one), then Encapsulate(block position) for each block
            var center = root.Position;
            var ext = new Vec3(0.5f, 0.5f, 0.5f);
            foreach (var b in blocks)
            {
                for (int k = 0; k < 3; k++)
                {
                    float lo = Math.Min(center[k] - ext[k], b.Position[k]);
                    float hi = Math.Max(center[k] + ext[k], b.Position[k]);
                    ext[k] = (hi - lo) * 0.5f;
                    center[k] = lo + ext[k];
                }
            }
            return (center, new Vec3(ext.X * 2f, ext.Y * 2f, ext.Z * 2f));
        }

        private void WriteTo(BinaryWriter w, byte version, bool hp, bool paint, BlockCatalog catalog)
        {
            w.Write((byte)(version | (hp ? HighPrecisionFlag : 0) | (paint ? PaintFlag : 0)));

            var colorIds = new int[Blocks.Count];
            var rotIds = new int[Blocks.Count];
            bool useColors = false, useRots = false, singleByteRot = false;

            if (version > 5 && !hp)
            {
                var colors = new List<ushort>();
                var colorIndex = new Dictionary<ushort, int>();
                var rots = new List<ushort[]>();
                var rotIndex = new Dictionary<(ushort, ushort, ushort), int>();
                int colored = 0;
                for (int i = 0; i < Blocks.Count; i++)
                {
                    var q = QuantizeRotation(Blocks[i].Rotation);
                    var key = (q[0], q[1], q[2]);
                    if (!rotIndex.TryGetValue(key, out var ri)) { ri = rots.Count; rotIndex[key] = ri; rots.Add(q); }
                    rotIds[i] = ri;
                    if (Blocks[i].Color is Rgba32 c)
                    {
                        colored++;
                        var c565 = c.ToRgb565();
                        if (!colorIndex.TryGetValue(c565, out var ci)) { ci = colors.Count; colorIndex[c565] = ci; colors.Add(c565); }
                        colorIds[i] = ci;
                    }
                }
                float avgColors = colored / (float)colors.Count;
                float avgRots = Blocks.Count / (float)rots.Count;
                useColors = avgColors > 2f && colors.Count < byte.MaxValue;
                singleByteRot = rots.Count <= 256;
                useRots = avgRots > (singleByteRot ? 1.2f : 1.5f) && rots.Count < ushort.MaxValue;
                singleByteRot &= useRots;

                w.Write(useColors ? (byte)colors.Count : byte.MaxValue);
                w.Write(useRots ? (ushort)rots.Count : ushort.MaxValue);
                if (useColors) foreach (var c in colors) w.Write(c);
                if (useRots) foreach (var q in rots) { w.Write(q[0]); w.Write(q[1]); w.Write(q[2]); }
            }

            var lastIndex = new int[Roots.Count];
            for (int i = 0; i < lastIndex.Length; i++) lastIndex[i] = -1;
            for (int i = 0; i < Blocks.Count; i++) lastIndex[Blocks[i].Root] = i;

            var centers = new Vec3[Roots.Count];
            var mults = new Vec3[Roots.Count];
            w.Write((ushort)Roots.Count);
            for (int ri = 0; ri < Roots.Count; ri++)
            {
                var root = Roots[ri];
                Bin.Write(w, root.Position);
                Bin.Write(w, root.Rotation);
                if (version >= 1)
                {
                    var (center, size) = RootBounds(root, Blocks.Where(b => b.Root == ri));
                    centers[ri] = center;
                    mults[ri] = PositionMultiplier(size);
                    Bin.Write(w, center);
                    Bin.Write(w, size);
                }
                if (version >= 2)
                {
                    int li = lastIndex[ri];
                    if (li < 0) li = Math.Max(0, lastIndex.Take(ri).DefaultIfEmpty(0).Max());
                    w.Write((ushort)li);
                }
            }

            w.Write((ushort)Blocks.Count);
            for (int i = 0; i < Blocks.Count; i++)
            {
                var b = Blocks[i];
                var info = catalog[b.Id];
                bool hasOverride = b.HasPaintOverride;

                if (version == 0 || hp)
                    Bin.Write(w, b.Position);
                else
                {
                    var c = centers[b.Root];
                    var m = mults[b.Root];
                    short offset = Bin.TruncShort((b.Position.X - c.X) * m.X);
                    if (paint)
                    {
                        offset = (short)Bin.Clamp(offset, -16384, 16383);
                        if (hasOverride) offset = (short)(offset ^ 0x4000);
                    }
                    w.Write(offset);
                    w.Write(Bin.TruncShort((b.Position.Y - c.Y) * m.Y));
                    w.Write(Bin.TruncShort((b.Position.Z - c.Z) * m.Z));
                }

                if (hp)
                {
                    var rotation = b.Rotation;
                    if (paint)
                    {
                        float x = rotation.X;
                        if (x == 0 || float.IsNaN(x)) x = 0f;
                        else if (x < 0) x = Bin.Clamp(x - MathF.Floor(x / 360f) * 360f, 0f, 360f);
                        rotation.X = hasOverride ? -x : x;
                    }
                    Bin.Write(w, rotation);
                }
                else if (useRots)
                {
                    if (singleByteRot) w.Write((byte)rotIds[i]);
                    else w.Write((ushort)rotIds[i]);
                }
                else
                {
                    var q = QuantizeRotation(b.Rotation);
                    w.Write(q[0]); w.Write(q[1]); w.Write(q[2]);
                }

                w.Write((byte)b.Id);
                if (version < 2) w.Write((byte)b.Root);

                bool hasName = !string.IsNullOrEmpty(b.Name);
                bool hasWires = b.Wires.Count > 0;
                bool stateIsInt = b.EnableState > 1;
                bool hasState = version >= 3 && b.EnableState != 0;
                int flags = (hasName ? 1 : 0) | (hasWires ? 2 : 0) | (b.Settings == null ? 4 : 0) | (b.Color == null ? 8 : 0)
                    | (b.Joint == null ? 16 : 0) | (b.ExtraInts.Count == 0 ? 32 : 0) | (stateIsInt ? 64 : 0) | (hasState ? 128 : 0);
                w.Write((byte)flags);

                bool full = version == 0 || !info.Stateless;
                if (full || hasState)
                    w.Write(stateIsInt ? Bin.TruncByte(b.EnableState) : Bin.TruncByte(b.EnableState * 255));

                if (full)
                {
                    if (hasName) w.Write(b.Name);
                    w.Write(Bin.TruncByte(b.State * 254));
                    if (b.Joint != null)
                    {
                        var j = b.Joint;
                        if (version >= 9) w.Write((ushort)((j.Target & 0x7FFF) | (j.External ? 0x8000 : 0)));
                        else w.Write((ushort)j.Target);
                        if (version >= 10)
                        {
                            bool rest = j.External && j.RestPosition.HasValue;
                            w.Write(rest);
                            if (rest)
                            {
                                Bin.Write(w, j.RestPosition.Value);
                                var q = j.RestRotation ?? Quat.Identity;
                                w.Write(q.X); w.Write(q.Y); w.Write(q.Z); w.Write(q.W);
                            }
                        }
                    }
                    if (hasWires)
                    {
                        if (version == 0) w.Write((ushort)b.Wires.Count); else w.Write((byte)b.Wires.Count);
                        foreach (var v in b.Wires) w.Write((ushort)v);
                    }
                }

                if (b.ExtraInts.Count > 0 && full)
                {
                    if (version == 0) w.Write((ushort)b.ExtraInts.Count); else w.Write((byte)b.ExtraInts.Count);
                    foreach (var v in b.ExtraInts) w.Write(v);
                }

                if (b.Settings != null && full)
                    WriteSettings(w, b.Settings, version, info);

                if (b.Color is Rgba32 col)
                {
                    if (version == 0) { w.Write(col.R); w.Write(col.G); w.Write(col.B); w.Write(col.A); }
                    else if (useColors) w.Write((byte)colorIds[i]);
                    else w.Write(col.ToRgb565());
                    if (hasOverride) w.Write((byte)(((b.Metallic ?? 15) << 4) | (b.Smoothness ?? 15)));
                }
            }
        }

        private static void WriteColor(BinaryWriter w, ColorF c)
        {
            w.Write(Bin.TruncByte(c.R * 255)); w.Write(Bin.TruncByte(c.G * 255));
            w.Write(Bin.TruncByte(c.B * 255)); w.Write(Bin.TruncByte(c.A * 255));
        }

        private static void WriteGradient(BinaryWriter w, Gradient g)
        {
            w.Write((ushort)g.ColorKeys.Count);
            foreach (var c in g.ColorKeys) WriteColor(w, c);
            foreach (var list in new[] { g.ColorTimes, g.AlphaKeys, g.AlphaTimes })
            {
                w.Write((ushort)list.Count);
                foreach (var v in list) w.Write(v);
            }
        }

        private static void Check255(string name, int count)
        {
            if (count > 255) throw new ArgumentException($"settings {name}: at most 255 entries");
        }

        private static void WriteSettings(BinaryWriter w, BlockSettings s, byte version, BlockInfo info)
        {
            if (version == 0)
            {
                w.Write((ushort)s.Toggles.Count); foreach (var v in s.Toggles) w.Write(v);
                w.Write((ushort)s.Values.Count); foreach (var v in s.Values) w.Write(v);
                w.Write((ushort)(s.BlockRefs.Count + (s.Vectors.Count > 0 ? ushort.MaxValue / 2 : 0)));
                if (s.Vectors.Count > 0)
                {
                    w.Write((ushort)s.Vectors.Count);
                    foreach (var v in s.Vectors) Bin.Write(w, v);
                }
                foreach (var refs in s.BlockRefs) { w.Write((ushort)refs.Count); foreach (var v in refs) w.Write(v); }
                w.Write((ushort)s.Dropdowns.Count); foreach (var v in s.Dropdowns) w.Write(v);
                w.Write((ushort)s.Colors.Count); foreach (var c in s.Colors) WriteColor(w, c);
                w.Write((ushort)s.Gradients.Count); foreach (var g in s.Gradients) WriteGradient(w, g);
            }
            else
            {
                Check255("toggles", s.Toggles.Count); Check255("values", s.Values.Count); Check255("vectors", s.Vectors.Count);
                Check255("colors", s.Colors.Count); Check255("gradients", s.Gradients.Count);

                w.Write((byte)s.Toggles.Count);
                if (version < 5)
                    foreach (var v in s.Toggles) w.Write(v);
                else
                    for (int k = 0; k < s.Toggles.Count; k += 8)
                    {
                        int packed = 0;
                        for (int bit = 0; bit < 8 && k + bit < s.Toggles.Count; bit++)
                            if (s.Toggles[k + bit]) packed |= 0x80 >> bit;
                        w.Write((byte)packed);
                    }

                w.Write((byte)s.Values.Count);
                foreach (var v in s.Values) w.Write(v);

                IList<List<int>> refsToWrite;
                if (info.CustomShape)
                {
                    w.Write((byte)s.Vectors.Count);
                    var v = new List<Vec3>(s.Vectors);
                    FoldCustomShape(v);
                    float min = float.MaxValue, max = float.MinValue;
                    foreach (var vec in v)
                        for (int k = 0; k < 3; k++) { min = Math.Min(min, vec[k]); max = Math.Max(max, vec[k]); }
                    float lo = v.Count > 0 ? (float)Math.Floor(min) : 0, hi = v.Count > 0 ? (float)Math.Ceiling(max) : 0;
                    if (lo < -128 || hi > 127) throw new ArgumentException("custom shape vectors must lie within -128..127");
                    w.Write((sbyte)lo);
                    w.Write((sbyte)hi);
                    for (int i = 0; i < v.Count; i++)
                    {
                        w.Write(Map(v[i].X, lo, hi));
                        if (version < 7 || i % 2 == 0) w.Write(Map(v[i].Y, lo, hi));
                        w.Write(Map(v[i].Z, lo, hi));
                    }
                    refsToWrite = Array.Empty<List<int>>();
                }
                else
                {
                    if (s.BlockRefs.Count >= byte.MaxValue / 2) throw new ArgumentException("at most 126 block reference fields");
                    w.Write((byte)(s.BlockRefs.Count + (s.Vectors.Count > 0 ? byte.MaxValue / 2 : 0)));
                    if (s.Vectors.Count > 0)
                    {
                        w.Write((byte)s.Vectors.Count);
                        foreach (var vec in s.Vectors) Bin.Write(w, vec);
                    }
                    refsToWrite = s.BlockRefs;
                }

                foreach (var refs in refsToWrite)
                {
                    Check255("block refs", refs.Count);
                    w.Write((byte)refs.Count);
                    foreach (var v in refs)
                    {
                        if (version < 5) w.Write(v);
                        else w.Write(v == -1 ? ushort.MaxValue : (ushort)v);
                    }
                }

                if (version < 5)
                {
                    w.Write((byte)s.Dropdowns.Count); foreach (var v in s.Dropdowns) w.Write(v);
                    w.Write((byte)s.Colors.Count); foreach (var c in s.Colors) WriteColor(w, c);
                    w.Write((byte)s.Gradients.Count); foreach (var g in s.Gradients) WriteGradient(w, g);
                }
                else
                {
                    if (s.Dropdowns.Count > 63) throw new ArgumentException("at most 63 dropdowns");
                    w.Write((byte)(s.Dropdowns.Count | (s.Colors.Count > 0 ? 0x40 : 0) | (s.Gradients.Count > 0 ? 0x80 : 0)));
                    foreach (var v in s.Dropdowns) w.Write((byte)v);
                    if (s.Colors.Count > 0) { w.Write((byte)s.Colors.Count); foreach (var c in s.Colors) WriteColor(w, c); }
                    if (s.Gradients.Count > 0) { w.Write((byte)s.Gradients.Count); foreach (var g in s.Gradients) WriteGradient(w, g); }
                }
            }

            if (info.CustomData == CustomData.Math)
            {
                var c = s.Custom as MathData ?? new MathData();
                var data = Encoding.ASCII.GetBytes(c.Expression ?? "");
                int len = Math.Min(data.Length, 32767);
                w.Write((ushort)(len | (c.DontClampOutput ? 0x8000 : 0)));
                w.Write(data, 0, len);
                WriteBytes255(w, c.SlotBlockIndices);
                WriteBytes255(w, c.SlotIds);
            }
            else if (info.CustomData == CustomData.Microcontroller)
            {
                var c = s.Custom as MicrocontrollerData ?? new MicrocontrollerData();
                var data = Encoding.UTF8.GetBytes(c.StrippedSource ?? "");
                int len = Math.Min(data.Length, 32767);
                w.Write((ushort)(len | (c.RunEveryCycle ? 0 : 0x8000)));
                w.Write(data, 0, len);
                WriteBytes255(w, c.SlotBlockIndices);
                WriteBytes255(w, c.SlotIds);
                w.Write((ushort)c.DataBlobs.Count);
                foreach (var blob in c.DataBlobs)
                {
                    w.Write(blob.Length);
                    w.Write(blob);
                }
            }
        }

        private static void WriteBytes255(BinaryWriter w, byte[] b)
        {
            b ??= Array.Empty<byte>();
            if (b.Length > 255) throw new ArgumentException("slot tables hold at most 255 entries");
            w.Write((byte)b.Length);
            w.Write(b);
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>
        /// Reorders blocks so each root's blocks are contiguous (required by version 2+), drops roots
        /// without blocks and remaps every block index stored in the data.
        /// </summary>
        public void SortBlocksByRoot()
        {
            var used = Blocks.Select(b => b.Root).Distinct().OrderBy(r => r).ToList();
            var rootMap = used.Select((old, i) => (old, i)).ToDictionary(p => p.old, p => p.i);
            var order = Enumerable.Range(0, Blocks.Count).OrderBy(i => Blocks[i].Root).ThenBy(i => i).ToList();
            var indexMap = new Dictionary<int, int>();
            for (int n = 0; n < order.Count; n++) indexMap[order[n]] = n;
            int Remap(int i) => indexMap.TryGetValue(i, out var n) ? n : i;

            var blocks = order.Select(i => Blocks[i]).ToList();
            foreach (var b in blocks)
            {
                b.Root = rootMap[b.Root];
                if (b.Joint != null) b.Joint.Target = Remap(b.Joint.Target);
                for (int k = 0; k < b.Wires.Count; k++) if (b.Wires[k] != 0xFFFF) b.Wires[k] = Remap(b.Wires[k]);
                if (b.Settings != null)
                    foreach (var refs in b.Settings.BlockRefs)
                        for (int k = 0; k < refs.Count; k++) if (refs[k] >= 0) refs[k] = Remap(refs[k]);
            }
            Roots = used.Select(i => Roots[i]).ToList();
            Blocks = blocks;
        }
    }

    /// <summary>The game's microcontroller source packing: <c>data NAME = [..]</c> literals become byte blobs.</summary>
    public static class Script
    {
        private static readonly Regex DataLiteral = new Regex(@"(data\s+\w+\s*=\s*)\[([^\]]*)\]");
        private static readonly Regex Marker = new Regex(@"\[@(\d+)\]");

        public static (string stripped, List<byte[]> blobs) Encode(string source)
        {
            var blobs = new List<byte[]>();
            if (string.IsNullOrEmpty(source)) return (source ?? "", blobs);
            var stripped = DataLiteral.Replace(source, m =>
            {
                var bytes = new List<byte>();
                foreach (var raw in m.Groups[2].Value.Split(','))
                {
                    var tok = raw.Trim();
                    if (tok.Length == 0) continue;
                    int value;
                    if (tok.StartsWith("0x") || tok.StartsWith("0X"))
                    {
                        if (!int.TryParse(tok.Substring(2), System.Globalization.NumberStyles.HexNumber,
                                System.Globalization.CultureInfo.InvariantCulture, out value)) continue;
                    }
                    else if (!int.TryParse(tok, System.Globalization.NumberStyles.Integer,
                                 System.Globalization.CultureInfo.InvariantCulture, out value)) continue;
                    bytes.Add((byte)(value & 0xFF));
                }
                blobs.Add(bytes.ToArray());
                return m.Groups[1].Value + "[@" + (blobs.Count - 1) + "]";
            });
            return (stripped, blobs);
        }

        public static string Decode(string stripped, IReadOnlyList<byte[]> blobs)
        {
            if (string.IsNullOrEmpty(stripped) || blobs == null || blobs.Count == 0) return stripped ?? "";
            return Marker.Replace(stripped, m =>
            {
                if (!int.TryParse(m.Groups[1].Value, out var k) || k < 0 || k >= blobs.Count) return m.Value;
                return "[" + string.Join(", ", blobs[k]) + "]";
            });
        }
    }
}
