using System;
using System.IO;
using System.Text;

namespace SWFormats
{
    /// <summary>Thrown when a file does not follow its format.</summary>
    public class FormatException : Exception
    {
        public FormatException(string message) : base(message) { }
    }

    public struct Vec3 : IEquatable<Vec3>
    {
        public float X, Y, Z;

        public Vec3(float x, float y, float z) { X = x; Y = y; Z = z; }

        public static readonly Vec3 Zero = new Vec3(0, 0, 0);
        public static readonly Vec3 One = new Vec3(1, 1, 1);

        public float this[int i]
        {
            get => i == 0 ? X : i == 1 ? Y : Z;
            set { if (i == 0) X = value; else if (i == 1) Y = value; else Z = value; }
        }

        public bool Equals(Vec3 o) => X == o.X && Y == o.Y && Z == o.Z;
        public override bool Equals(object obj) => obj is Vec3 v && Equals(v);
        public override int GetHashCode() => HashCode.Combine(X, Y, Z);
        public override string ToString() => $"({X}, {Y}, {Z})";
    }

    /// <summary>Quaternion in Unity's convention (x, y, z, w).</summary>
    public struct Quat : IEquatable<Quat>
    {
        public float X, Y, Z, W;

        public Quat(float x, float y, float z, float w) { X = x; Y = y; Z = z; W = w; }

        public static readonly Quat Identity = new Quat(0, 0, 0, 1);

        /// <summary>A rotation of <paramref name="degrees"/> about the vertical axis.</summary>
        public static Quat FromYaw(double degrees)
        {
            double h = degrees * Math.PI / 360.0;
            return new Quat(0, (float)Math.Sin(h), 0, (float)Math.Cos(h));
        }

        public bool Equals(Quat o) => X == o.X && Y == o.Y && Z == o.Z && W == o.W;
        public override bool Equals(object obj) => obj is Quat q && Equals(q);
        public override int GetHashCode() => HashCode.Combine(X, Y, Z, W);
        public override string ToString() => $"({X}, {Y}, {Z}, {W})";
    }

    /// <summary>8-bit RGBA color.</summary>
    public struct Rgba32 : IEquatable<Rgba32>
    {
        public byte R, G, B, A;

        public Rgba32(byte r, byte g, byte b, byte a = 255) { R = r; G = g; B = b; A = a; }

        /// <summary>
        /// Expands the game's 16-bit color: blue in bits 11-15, green 5-10, red 0-4. Each channel's missing
        /// low bits are filled with its own low bits (<c>v5 &lt;&lt; 3 | v5 &amp; 7</c>), exactly like the game. Alpha is 255.
        /// </summary>
        public static Rgba32 FromRgb565(ushort c)
        {
            int b5 = c >> 11, g6 = (c >> 5) & 0x3F, r5 = c & 0x1F;
            return new Rgba32((byte)((r5 << 3) | (r5 & 7)), (byte)((g6 << 2) | (g6 & 3)), (byte)((b5 << 3) | (b5 & 7)));
        }

        /// <summary>Packs RGB into the game's 16-bit color (blue high, red low); alpha is dropped.</summary>
        public ushort ToRgb565() => (ushort)(((B & 0xF8) << 8) | ((G & 0xFC) << 3) | ((R & 0xF8) >> 3));

        public bool Equals(Rgba32 o) => R == o.R && G == o.G && B == o.B && A == o.A;
        public override bool Equals(object obj) => obj is Rgba32 c && Equals(c);
        public override int GetHashCode() => HashCode.Combine(R, G, B, A);
        public override string ToString() => $"#{R:x2}{G:x2}{B:x2}{A:x2}";
    }

    /// <summary>Float RGBA color (0..1), stored in files as 4 bytes.</summary>
    public struct ColorF : IEquatable<ColorF>
    {
        public float R, G, B, A;

        public ColorF(float r, float g, float b, float a = 1f) { R = r; G = g; B = b; A = a; }

        public bool Equals(ColorF o) => R == o.R && G == o.G && B == o.B && A == o.A;
        public override bool Equals(object obj) => obj is ColorF c && Equals(c);
        public override int GetHashCode() => HashCode.Combine(R, G, B, A);
    }

    internal static class Bin
    {
        public static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public static byte[] Exactly(BinaryReader r, int count)
        {
            if (count < 0) throw new FormatException("negative length");
            var b = r.ReadBytes(count);
            if (b.Length != count) throw new EndOfStreamException();
            return b;
        }

        public static void WriteLeb128(BinaryWriter w, uint v)
        {
            while (v >= 0x80)
            {
                w.Write((byte)(v | 0x80));
                v >>= 7;
            }
            w.Write((byte)v);
        }

        public static uint ReadLeb128(BinaryReader r)
        {
            uint result = 0;
            int shift = 0;
            while (true)
            {
                var b = r.ReadByte();
                result |= (uint)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
                if (shift > 28) throw new FormatException("bad varint");
            }
        }

        public static void WriteZigZag(BinaryWriter w, int v) => WriteLeb128(w, (uint)((v << 1) ^ (v >> 31)));

        public static int ReadZigZag(BinaryReader r)
        {
            var u = ReadLeb128(r);
            return (int)(u >> 1) ^ -(int)(u & 1);
        }

        public static Vec3 ReadVec3(BinaryReader r) => new Vec3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        public static void Write(BinaryWriter w, Vec3 v)
        {
            w.Write(v.X);
            w.Write(v.Y);
            w.Write(v.Z);
        }

        public static float Clamp(float v, float lo, float hi) => v < lo ? lo : v > hi ? hi : v;
        public static int Clamp(int v, int lo, int hi) => v < lo ? lo : v > hi ? hi : v;

        /// <summary>UnityEngine.Mathf.RoundToInt (banker's rounding).</summary>
        public static int RoundToInt(float v) => (int)Math.Round(v);

        /// <summary>A C# float-to-short cast as the game performs it (truncation, saturated here).</summary>
        public static short TruncShort(float v)
        {
            if (float.IsNaN(v)) return 0;
            if (v >= 32767f) return short.MaxValue;
            if (v <= -32768f) return short.MinValue;
            return (short)v;
        }

        public static ushort TruncUShort(float v)
        {
            if (float.IsNaN(v) || v <= 0f) return 0;
            if (v >= 65535f) return ushort.MaxValue;
            return (ushort)v;
        }

        public static byte TruncByte(float v)
        {
            if (float.IsNaN(v) || v <= 0f) return 0;
            if (v >= 255f) return 255;
            return (byte)v;
        }
    }
}
