using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SWFormats.Nrbf
{
    /// <summary>MS-NRBF primitive type codes.</summary>
    public enum PrimitiveType : byte
    {
        Boolean = 1, Byte = 2, Char = 3, Decimal = 5, Double = 6, Int16 = 7, Int32 = 8, Int64 = 9,
        SByte = 10, Single = 11, TimeSpan = 12, DateTime = 13, UInt16 = 14, UInt32 = 15, UInt64 = 16, String = 18,
    }

    /// <summary>MS-NRBF binary type codes (how a member is encoded).</summary>
    public enum BinaryType : byte
    {
        Primitive = 0, String = 1, Object = 2, SystemClass = 3, Class = 4, ObjectArray = 5, StringArray = 6, PrimitiveArray = 7,
    }

    public sealed class MemberType
    {
        public BinaryType Binary;
        public PrimitiveType Primitive;
        public string ClassName;

        public static MemberType Prim(PrimitiveType t) => new MemberType { Binary = BinaryType.Primitive, Primitive = t };
        public static MemberType PrimArray(PrimitiveType t) => new MemberType { Binary = BinaryType.PrimitiveArray, Primitive = t };
        public static MemberType Str() => new MemberType { Binary = BinaryType.String };
        public static MemberType StrArray() => new MemberType { Binary = BinaryType.StringArray };
        public static MemberType Class(string name) => new MemberType { Binary = BinaryType.Class, ClassName = name };
    }

    /// <summary>A deserialized class instance: member values by name. Never instantiates real types.</summary>
    public sealed class NrbfObject
    {
        public string ClassName;
        public string Library;
        public readonly Dictionary<string, object> Fields = new Dictionary<string, object>();

        public object this[string name] => Fields.TryGetValue(name, out var v) ? v : null;
        public T Get<T>(string name, T fallback = default) => Fields.TryGetValue(name, out var v) && v is T t ? t : fallback;
        public override string ToString() => $"NrbfObject({ClassName})";
    }

    /// <summary>Reads MS-NRBF streams (what BinaryFormatter writes) into <see cref="NrbfObject"/>s, arrays and primitives.</summary>
    public static class NrbfReader
    {
        private sealed class ClassInfo
        {
            public string Name;
            public string[] Members;
            public MemberType[] Types;
            public string Library;
        }

        private sealed class Ref { public int Id; }
        private sealed class Nulls { public int Count; }

        public static object Read(byte[] data)
        {
            using var ms = new MemoryStream(data, false);
            using var r = new BinaryReader(ms, Encoding.UTF8);
            try { return new State(r).Run(); }
            catch (EndOfStreamException) { throw new FormatException("unexpected end of NRBF data"); }
        }

        private sealed class State
        {
            private readonly BinaryReader r;
            private readonly Dictionary<int, string> libraries = new Dictionary<int, string>();
            private readonly Dictionary<int, ClassInfo> classes = new Dictionary<int, ClassInfo>();
            private readonly Dictionary<int, object> objects = new Dictionary<int, object>();
            private readonly List<Action> fixups = new List<Action>();

            public State(BinaryReader r) { this.r = r; }

            public object Run()
            {
                if (r.ReadByte() != 0) throw new FormatException("not an NRBF stream");
                int rootId = r.ReadInt32();
                r.ReadInt32();
                if (r.ReadInt32() != 1 || r.ReadInt32() != 0) throw new FormatException("unsupported NRBF version");
                while (true)
                {
                    if (r.BaseStream.Position >= r.BaseStream.Length) throw new FormatException("missing MessageEnd record");
                    if (r.PeekChar() == 11) { r.ReadByte(); break; }
                    ReadRecord();
                }
                foreach (var f in fixups) f();
                if (!objects.TryGetValue(rootId, out var root)) throw new FormatException("root object missing");
                return root;
            }

            private object Resolve(int id) =>
                objects.TryGetValue(id, out var o) ? o : throw new FormatException($"reference to unknown object {id}");

            private MemberType ReadTypeInfo(BinaryType bt)
            {
                var t = new MemberType { Binary = bt };
                if (bt == BinaryType.Primitive || bt == BinaryType.PrimitiveArray) t.Primitive = (PrimitiveType)r.ReadByte();
                else if (bt == BinaryType.SystemClass) t.ClassName = r.ReadString();
                else if (bt == BinaryType.Class) { t.ClassName = r.ReadString(); r.ReadInt32(); }
                return t;
            }

            private object ReadPrimitive(PrimitiveType t)
            {
                switch (t)
                {
                    case PrimitiveType.Boolean: return r.ReadBoolean();
                    case PrimitiveType.Byte: return r.ReadByte();
                    case PrimitiveType.SByte: return r.ReadSByte();
                    case PrimitiveType.Char: return r.ReadChar();
                    case PrimitiveType.Int16: return r.ReadInt16();
                    case PrimitiveType.UInt16: return r.ReadUInt16();
                    case PrimitiveType.Int32: return r.ReadInt32();
                    case PrimitiveType.UInt32: return r.ReadUInt32();
                    case PrimitiveType.Int64: case PrimitiveType.TimeSpan: case PrimitiveType.DateTime: return r.ReadInt64();
                    case PrimitiveType.UInt64: return r.ReadUInt64();
                    case PrimitiveType.Single: return r.ReadSingle();
                    case PrimitiveType.Double: return r.ReadDouble();
                    case PrimitiveType.Decimal: case PrimitiveType.String: return r.ReadString();
                    default: throw new FormatException($"unsupported primitive type {t}");
                }
            }

            private object ReadRecord()
            {
                byte rt = r.ReadByte();
                switch (rt)
                {
                    case 12: // BinaryLibrary
                        libraries[r.ReadInt32()] = r.ReadString();
                        return ReadRecord();
                    case 5: case 4: case 3: case 2:
                    {
                        int id = r.ReadInt32();
                        var info = new ClassInfo { Name = r.ReadString() };
                        int n = r.ReadInt32();
                        info.Members = new string[n];
                        for (int i = 0; i < n; i++) info.Members[i] = r.ReadString();
                        if (rt == 5 || rt == 4)
                        {
                            var bts = new BinaryType[n];
                            for (int i = 0; i < n; i++) bts[i] = (BinaryType)r.ReadByte();
                            info.Types = new MemberType[n];
                            for (int i = 0; i < n; i++) info.Types[i] = ReadTypeInfo(bts[i]);
                        }
                        if (rt == 5 || rt == 3) info.Library = libraries.TryGetValue(r.ReadInt32(), out var lib) ? lib : null;
                        classes[id] = info;
                        return ReadMembers(id, info);
                    }
                    case 1: // ClassWithId
                    {
                        int id = r.ReadInt32();
                        if (!classes.TryGetValue(r.ReadInt32(), out var info)) throw new FormatException("ClassWithId refers to an unknown class");
                        return ReadMembers(id, info);
                    }
                    case 6: // BinaryObjectString
                    {
                        int id = r.ReadInt32();
                        var s = r.ReadString();
                        objects[id] = s;
                        return s;
                    }
                    case 9: return new Ref { Id = r.ReadInt32() };
                    case 10: return new Nulls { Count = 1 };
                    case 13: return new Nulls { Count = r.ReadByte() };
                    case 14: return new Nulls { Count = r.ReadInt32() };
                    case 8: return ReadPrimitive((PrimitiveType)r.ReadByte());
                    case 15: // ArraySinglePrimitive
                    {
                        int id = r.ReadInt32();
                        int n = r.ReadInt32();
                        var t = (PrimitiveType)r.ReadByte();
                        Array arr;
                        if (t == PrimitiveType.Byte) arr = Bin.Exactly(r, n);
                        else
                        {
                            arr = CreatePrimitiveArray(t, n);
                            for (int i = 0; i < n; i++) arr.SetValue(ReadPrimitive(t), i);
                        }
                        objects[id] = arr;
                        return arr;
                    }
                    case 16: case 17: // ArraySingleObject / ArraySingleString
                    {
                        int id = r.ReadInt32();
                        var items = new object[r.ReadInt32()];
                        objects[id] = items;
                        ReadElements(items, null);
                        return items;
                    }
                    case 7: // BinaryArray
                    {
                        int id = r.ReadInt32();
                        byte kind = r.ReadByte();
                        int rank = r.ReadInt32();
                        var lengths = new int[rank];
                        for (int i = 0; i < rank; i++) lengths[i] = r.ReadInt32();
                        if (kind >= 3) for (int i = 0; i < rank; i++) r.ReadInt32();
                        var t = ReadTypeInfo((BinaryType)r.ReadByte());
                        if (rank != 1) throw new FormatException("multi-dimensional arrays are not supported");
                        var items = new object[lengths[0]];
                        objects[id] = items;
                        ReadElements(items, t);
                        return items;
                    }
                    default:
                        throw new FormatException($"unsupported NRBF record type {rt}");
                }
            }

            private static Array CreatePrimitiveArray(PrimitiveType t, int n)
            {
                switch (t)
                {
                    case PrimitiveType.Boolean: return new bool[n];
                    case PrimitiveType.SByte: return new sbyte[n];
                    case PrimitiveType.Char: return new char[n];
                    case PrimitiveType.Int16: return new short[n];
                    case PrimitiveType.UInt16: return new ushort[n];
                    case PrimitiveType.Int32: return new int[n];
                    case PrimitiveType.UInt32: return new uint[n];
                    case PrimitiveType.Int64: case PrimitiveType.TimeSpan: case PrimitiveType.DateTime: return new long[n];
                    case PrimitiveType.UInt64: return new ulong[n];
                    case PrimitiveType.Single: return new float[n];
                    case PrimitiveType.Double: return new double[n];
                    default: return new object[n];
                }
            }

            private void ReadElements(object[] items, MemberType t)
            {
                int i = 0;
                while (i < items.Length)
                {
                    if (t != null && t.Binary == BinaryType.Primitive) { items[i++] = ReadPrimitive(t.Primitive); continue; }
                    var v = ReadRecord();
                    if (v is Nulls nulls)
                    {
                        if (i + nulls.Count > items.Length) throw new FormatException("array null run overflows its length");
                        i += nulls.Count;
                    }
                    else if (v is Ref rf)
                    {
                        int index = i++;
                        fixups.Add(() => items[index] = Resolve(rf.Id));
                    }
                    else items[i++] = v;
                }
            }

            private NrbfObject ReadMembers(int id, ClassInfo info)
            {
                var obj = new NrbfObject { ClassName = info.Name, Library = info.Library };
                objects[id] = obj;
                for (int i = 0; i < info.Members.Length; i++)
                {
                    var name = info.Members[i];
                    var t = info.Types?[i];
                    if (t != null && t.Binary == BinaryType.Primitive) { obj.Fields[name] = ReadPrimitive(t.Primitive); continue; }
                    var v = ReadRecord();
                    if (v is Nulls) obj.Fields[name] = null;
                    else if (v is Ref rf)
                    {
                        obj.Fields[name] = null;
                        fixups.Add(() => obj.Fields[name] = Resolve(rf.Id));
                    }
                    else obj.Fields[name] = v;
                }
                return obj;
            }
        }
    }

    /// <summary>Describes a class for <see cref="NrbfWriter"/>.</summary>
    public sealed class ClassSpec
    {
        public string Name;
        public string Library;
        public (string name, MemberType type)[] Members;
    }

    /// <summary>A value to serialize: a class and its member values.</summary>
    public sealed class Instance
    {
        public ClassSpec Class;
        public Dictionary<string, object> Values = new Dictionary<string, object>();
    }

    /// <summary>Writes object graphs exactly like BinaryFormatter (see docs/save.md for the rules).</summary>
    public sealed class NrbfWriter
    {
        private readonly BinaryWriter w;
        private int nextId = 1;
        private readonly Dictionary<string, int> libraries = new Dictionary<string, int>();
        private readonly Dictionary<ClassSpec, int> classIds = new Dictionary<ClassSpec, int>();
        private readonly Dictionary<object, int> ids = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        private readonly Queue<object> queue = new Queue<object>();

        private NrbfWriter(BinaryWriter w) { this.w = w; }

        public static byte[] Write(Instance root)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
                new NrbfWriter(w).Run(root);
            return ms.ToArray();
        }

        private void Run(Instance root)
        {
            w.Write((byte)0);
            w.Write(1);
            w.Write(-1);
            w.Write(1);
            w.Write(0);
            ids[root] = nextId++;
            queue.Enqueue(root);
            while (queue.Count > 0) WriteObject(queue.Dequeue());
            w.Write((byte)11);
        }

        private int Library(string name)
        {
            if (!libraries.TryGetValue(name, out var id))
            {
                id = nextId++;
                libraries[name] = id;
                w.Write((byte)12);
                w.Write(id);
                w.Write(name);
            }
            return id;
        }

        private void WriteObject(object value)
        {
            int id = ids[value];
            switch (value)
            {
                case Instance inst:
                    WriteInstance(id, inst);
                    break;
                case byte[] bytes:
                    w.Write((byte)15); w.Write(id); w.Write(bytes.Length); w.Write((byte)PrimitiveType.Byte); w.Write(bytes);
                    break;
                case bool[] bools:
                    w.Write((byte)15); w.Write(id); w.Write(bools.Length); w.Write((byte)PrimitiveType.Boolean);
                    foreach (var b in bools) w.Write(b);
                    break;
                case int[] ints:
                    w.Write((byte)15); w.Write(id); w.Write(ints.Length); w.Write((byte)PrimitiveType.Int32);
                    foreach (var v in ints) w.Write(v);
                    break;
                case string[] strings:
                    w.Write((byte)17); w.Write(id); w.Write(strings.Length);
                    WriteElements(strings);
                    break;
                default:
                    throw new ArgumentException($"cannot serialize {value.GetType()}");
            }
        }

        private void WriteInstance(int id, Instance inst)
        {
            var c = inst.Class;
            if (classIds.TryGetValue(c, out var first))
            {
                w.Write((byte)1);
                w.Write(id);
                w.Write(first);
            }
            else
            {
                int lib = Library(c.Library);
                classIds[c] = id;
                w.Write((byte)5);
                w.Write(id);
                w.Write(c.Name);
                w.Write(c.Members.Length);
                foreach (var m in c.Members) w.Write(m.name);
                foreach (var m in c.Members) w.Write((byte)m.type.Binary);
                foreach (var m in c.Members)
                {
                    var t = m.type;
                    if (t.Binary == BinaryType.Primitive || t.Binary == BinaryType.PrimitiveArray) w.Write((byte)t.Primitive);
                    else if (t.Binary == BinaryType.SystemClass) w.Write(t.ClassName);
                    else if (t.Binary == BinaryType.Class) { w.Write(t.ClassName); w.Write(lib); }
                }
                w.Write(lib);
            }

            foreach (var m in c.Members)
            {
                inst.Values.TryGetValue(m.name, out var v);
                if (m.type.Binary == BinaryType.Primitive) WritePrimitive(m.type.Primitive, v);
                else WriteMember(v);
            }
        }

        private void WritePrimitive(PrimitiveType t, object v)
        {
            switch (t)
            {
                case PrimitiveType.Boolean: w.Write(Convert.ToBoolean(v)); break;
                case PrimitiveType.Byte: w.Write(Convert.ToByte(v)); break;
                case PrimitiveType.Int32: w.Write(Convert.ToInt32(v)); break;
                case PrimitiveType.Single: w.Write(Convert.ToSingle(v)); break;
                case PrimitiveType.Double: w.Write(Convert.ToDouble(v)); break;
                case PrimitiveType.Int64: w.Write(Convert.ToInt64(v)); break;
                case PrimitiveType.Int16: w.Write(Convert.ToInt16(v)); break;
                case PrimitiveType.UInt16: w.Write(Convert.ToUInt16(v)); break;
                case PrimitiveType.UInt32: w.Write(Convert.ToUInt32(v)); break;
                default: throw new ArgumentException($"unsupported primitive {t}");
            }
        }

        private void WriteMember(object v)
        {
            if (v == null) { w.Write((byte)10); return; }
            if (v is string s)
            {
                // every string value is a new object, as BinaryFormatter sees them for these classes
                w.Write((byte)6);
                w.Write(nextId++);
                w.Write(s);
                return;
            }
            if (!ids.TryGetValue(v, out var id))
            {
                id = nextId++;
                ids[v] = id;
                queue.Enqueue(v);
            }
            w.Write((byte)9);
            w.Write(id);
        }

        private void WriteElements(object[] items)
        {
            int i = 0;
            while (i < items.Length)
            {
                if (items[i] == null)
                {
                    int j = i;
                    while (j < items.Length && items[j] == null) j++;
                    int run = j - i;
                    while (run > 0)
                    {
                        if (run == 1) { w.Write((byte)10); run = 0; }
                        else
                        {
                            int chunk = Math.Min(run, 255);
                            w.Write((byte)13);
                            w.Write((byte)chunk);
                            run -= chunk;
                        }
                    }
                    i = j;
                }
                else WriteMember(items[i++]);
            }
        }

        private sealed class ReferenceEqualityComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceEqualityComparer Instance = new ReferenceEqualityComparer();
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
        }
    }
}
