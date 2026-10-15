"""Minimal reader/writer for the .NET Remoting Binary Format (MS-NRBF).

This is the format ``System.Runtime.Serialization.Formatters.Binary.BinaryFormatter``
produces. Sandbox World uses it for ``.save`` files. Only the record types that
BinaryFormatter emits for plain ``[Serializable]`` classes are supported; method
call records and generic multi-dimensional arrays are not.

The reader never instantiates types named in the stream: it builds plain Python
objects (:class:`NrbfObject`, lists, primitives), so it is safe on untrusted files.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from typing import Any, Dict, List, Optional, Tuple

from ._binary import FormatError, Reader, Writer

# RecordTypeEnumeration
SERIALIZED_STREAM_HEADER = 0
CLASS_WITH_ID = 1
SYSTEM_CLASS_WITH_MEMBERS = 2
CLASS_WITH_MEMBERS = 3
SYSTEM_CLASS_WITH_MEMBERS_AND_TYPES = 4
CLASS_WITH_MEMBERS_AND_TYPES = 5
BINARY_OBJECT_STRING = 6
BINARY_ARRAY = 7
MEMBER_PRIMITIVE_TYPED = 8
MEMBER_REFERENCE = 9
OBJECT_NULL = 10
MESSAGE_END = 11
BINARY_LIBRARY = 12
OBJECT_NULL_MULTIPLE_256 = 13
OBJECT_NULL_MULTIPLE = 14
ARRAY_SINGLE_PRIMITIVE = 15
ARRAY_SINGLE_OBJECT = 16
ARRAY_SINGLE_STRING = 17

# BinaryTypeEnumeration
BT_PRIMITIVE = 0
BT_STRING = 1
BT_OBJECT = 2
BT_SYSTEM_CLASS = 3
BT_CLASS = 4
BT_OBJECT_ARRAY = 5
BT_STRING_ARRAY = 6
BT_PRIMITIVE_ARRAY = 7

# PrimitiveTypeEnumeration
PT_BOOLEAN = 1
PT_BYTE = 2
PT_CHAR = 3
PT_DECIMAL = 5
PT_DOUBLE = 6
PT_INT16 = 7
PT_INT32 = 8
PT_INT64 = 9
PT_SBYTE = 10
PT_SINGLE = 11
PT_TIMESPAN = 12
PT_DATETIME = 13
PT_UINT16 = 14
PT_UINT32 = 15
PT_UINT64 = 16
PT_NULL = 17
PT_STRING = 18

_PRIM_READ = {
    PT_BOOLEAN: Reader.bool, PT_BYTE: Reader.u8, PT_SBYTE: Reader.i8,
    PT_INT16: Reader.i16, PT_UINT16: Reader.u16, PT_INT32: Reader.i32,
    PT_UINT32: Reader.u32, PT_INT64: Reader.i64, PT_SINGLE: Reader.f32,
    PT_DOUBLE: Reader.f64, PT_TIMESPAN: Reader.i64, PT_DATETIME: Reader.i64,
}


def _read_prim(r: Reader, pt: int):
    if pt in _PRIM_READ:
        return _PRIM_READ[pt](r)
    if pt == PT_UINT64:
        lo, hi = r.u32(), r.u32()
        return lo | (hi << 32)
    if pt == PT_CHAR:
        # one UTF-8 encoded character
        first = r.u8()
        n = 1 if first < 0x80 else 2 if first < 0xE0 else 3 if first < 0xF0 else 4
        return (bytes([first]) + r.bytes(n - 1)).decode("utf-8", errors="replace")
    if pt in (PT_DECIMAL, PT_STRING):
        return r.dotnet_string()
    raise FormatError("unsupported primitive type %d" % pt)


def _write_prim(w: Writer, pt: int, v) -> None:
    if pt == PT_BOOLEAN:
        w.bool(v)
    elif pt == PT_BYTE:
        w.u8(v)
    elif pt == PT_SBYTE:
        w.i8(v)
    elif pt == PT_INT16:
        w.i16(v)
    elif pt == PT_UINT16:
        w.u16(v)
    elif pt == PT_INT32:
        w.i32(v)
    elif pt == PT_UINT32:
        w.u32(v)
    elif pt in (PT_INT64, PT_TIMESPAN, PT_DATETIME):
        w.i64(v)
    elif pt == PT_UINT64:
        w.u32(v & 0xFFFFFFFF)
        w.u32(v >> 32)
    elif pt == PT_SINGLE:
        w.f32(v)
    elif pt == PT_DOUBLE:
        w.f64(v)
    elif pt == PT_CHAR:
        w.bytes(v.encode("utf-8"))
    elif pt in (PT_DECIMAL, PT_STRING):
        w.dotnet_string(v)
    else:
        raise ValueError("unsupported primitive type %d" % pt)


@dataclass
class MemberType:
    """How a class member is encoded (BinaryTypeEnumeration + additional info)."""
    binary_type: int
    primitive: int = 0          # for BT_PRIMITIVE / BT_PRIMITIVE_ARRAY
    class_name: str = ""        # for BT_SYSTEM_CLASS / BT_CLASS
    library_id: int = 0         # for BT_CLASS


@dataclass
class ClassInfo:
    name: str
    member_names: List[str]
    member_types: Optional[List[MemberType]]   # None for *WithMembers (no type info)
    library: Optional[str]                      # None = system class (mscorlib)


@dataclass
class NrbfObject:
    """An instance of a serialized class. ``fields`` maps member names to values."""
    class_name: str
    library: Optional[str]
    fields: Dict[str, Any] = field(default_factory=dict)

    def __getitem__(self, key):
        return self.fields[key]

    def get(self, key, default=None):
        return self.fields.get(key, default)

    def __repr__(self):
        return "NrbfObject(%s, %s)" % (self.class_name, list(self.fields))


@dataclass
class PrimitiveArray:
    """A ``T[]`` of a primitive type; ``items`` is a ``bytes`` for ``byte[]``."""
    primitive: int
    items: Any


class _Ref:
    __slots__ = ("id",)

    def __init__(self, oid: int):
        self.id = oid


class _Null:
    __slots__ = ("count",)

    def __init__(self, count: int = 1):
        self.count = count


def read(data: bytes) -> Any:
    """Decode an NRBF stream and return the root object (references resolved)."""
    r = Reader(data)
    libraries: Dict[int, str] = {}
    classes: Dict[int, ClassInfo] = {}
    objects: Dict[int, Any] = {}
    pending: List[Tuple[Any, Any, int]] = []   # (container, key, object id)

    def read_record():
        rt = r.u8()
        if rt == BINARY_LIBRARY:
            lid = r.i32()
            libraries[lid] = r.dotnet_string()
            return read_record()
        if rt in (CLASS_WITH_MEMBERS_AND_TYPES, SYSTEM_CLASS_WITH_MEMBERS_AND_TYPES,
                  CLASS_WITH_MEMBERS, SYSTEM_CLASS_WITH_MEMBERS):
            oid = r.i32()
            name = r.dotnet_string()
            count = r.i32()
            names = [r.dotnet_string() for _ in range(count)]
            types = None
            if rt in (CLASS_WITH_MEMBERS_AND_TYPES, SYSTEM_CLASS_WITH_MEMBERS_AND_TYPES):
                bts = [r.u8() for _ in range(count)]
                types = []
                for bt in bts:
                    mt = MemberType(bt)
                    if bt in (BT_PRIMITIVE, BT_PRIMITIVE_ARRAY):
                        mt.primitive = r.u8()
                    elif bt == BT_SYSTEM_CLASS:
                        mt.class_name = r.dotnet_string()
                    elif bt == BT_CLASS:
                        mt.class_name = r.dotnet_string()
                        mt.library_id = r.i32()
                    types.append(mt)
            lib = None
            if rt in (CLASS_WITH_MEMBERS_AND_TYPES, CLASS_WITH_MEMBERS):
                lib = libraries.get(r.i32())
            info = ClassInfo(name, names, types, lib)
            classes[oid] = info
            return read_members(oid, info)
        if rt == CLASS_WITH_ID:
            oid = r.i32()
            info = classes.get(r.i32())
            if info is None:
                raise FormatError("ClassWithId refers to an unknown class")
            return read_members(oid, info)
        if rt == BINARY_OBJECT_STRING:
            oid = r.i32()
            s = r.dotnet_string()
            objects[oid] = s
            return s
        if rt == MEMBER_REFERENCE:
            return _Ref(r.i32())
        if rt == OBJECT_NULL:
            return _Null()
        if rt == OBJECT_NULL_MULTIPLE_256:
            return _Null(r.u8())
        if rt == OBJECT_NULL_MULTIPLE:
            return _Null(r.i32())
        if rt == MEMBER_PRIMITIVE_TYPED:
            return _read_prim(r, r.u8())
        if rt == ARRAY_SINGLE_PRIMITIVE:
            oid = r.i32()
            n = r.i32()
            pt = r.u8()
            if pt == PT_BYTE:
                arr = PrimitiveArray(pt, r.bytes(n))
            else:
                arr = PrimitiveArray(pt, [_read_prim(r, pt) for _ in range(n)])
            objects[oid] = arr
            return arr
        if rt in (ARRAY_SINGLE_OBJECT, ARRAY_SINGLE_STRING):
            oid = r.i32()
            n = r.i32()
            items: List[Any] = []
            objects[oid] = items
            read_elements(items, n, None)
            return items
        if rt == BINARY_ARRAY:
            oid = r.i32()
            kind = r.u8()
            rank = r.i32()
            lengths = [r.i32() for _ in range(rank)]
            if kind in (3, 4, 5):   # *Offset variants
                [r.i32() for _ in range(rank)]
            bt = r.u8()
            mt = MemberType(bt)
            if bt in (BT_PRIMITIVE, BT_PRIMITIVE_ARRAY):
                mt.primitive = r.u8()
            elif bt == BT_SYSTEM_CLASS:
                mt.class_name = r.dotnet_string()
            elif bt == BT_CLASS:
                mt.class_name = r.dotnet_string()
                mt.library_id = r.i32()
            if rank != 1:
                raise FormatError("multi-dimensional arrays are not supported")
            items = []
            objects[oid] = items
            read_elements(items, lengths[0], mt)
            return items
        raise FormatError("unsupported NRBF record type %d at offset %d" % (rt, r.pos - 1))

    def read_elements(items: List[Any], n: int, mt: Optional[MemberType]):
        while len(items) < n:
            if mt is not None and mt.binary_type == BT_PRIMITIVE:
                items.append(_read_prim(r, mt.primitive))
                continue
            v = read_record()
            if isinstance(v, _Null):
                items.extend([None] * v.count)
            elif isinstance(v, _Ref):
                pending.append((items, len(items), v.id))
                items.append(None)
            else:
                items.append(v)
        if len(items) != n:
            raise FormatError("array null run overflows its length")

    def read_members(oid: int, info: ClassInfo) -> NrbfObject:
        obj = NrbfObject(info.name, info.library)
        objects[oid] = obj
        for i, name in enumerate(info.member_names):
            mt = info.member_types[i] if info.member_types else None
            if mt is not None and mt.binary_type == BT_PRIMITIVE:
                obj.fields[name] = _read_prim(r, mt.primitive)
                continue
            v = read_record()
            if isinstance(v, _Null):
                if v.count != 1:
                    raise FormatError("null run inside a class")
                obj.fields[name] = None
            elif isinstance(v, _Ref):
                obj.fields[name] = None
                pending.append((obj.fields, name, v.id))
            else:
                obj.fields[name] = v
        return obj

    if r.u8() != SERIALIZED_STREAM_HEADER:
        raise FormatError("not an NRBF stream")
    root_id = r.i32()
    r.i32()  # header id
    major, minor = r.i32(), r.i32()
    if (major, minor) != (1, 0):
        raise FormatError("unsupported NRBF version %d.%d" % (major, minor))

    while True:
        if r.remaining == 0:
            raise FormatError("missing MessageEnd record")
        if r.data[r.pos] == MESSAGE_END:
            r.pos += 1
            break
        read_record()

    for container, key, oid in pending:
        if oid not in objects:
            raise FormatError("reference to unknown object %d" % oid)
        container[key] = objects[oid]
    if root_id not in objects:
        raise FormatError("root object missing")
    return objects[root_id]


# --------------------------------------------------------------------------- writer

class Class:
    """Describes a class for :class:`NrbfWriter`: name, library and typed members."""

    def __init__(self, name: str, library: Optional[str], members: List[Tuple[str, MemberType]]):
        self.name = name
        self.library = library
        self.members = members


def prim(pt: int) -> MemberType:
    return MemberType(BT_PRIMITIVE, primitive=pt)


def prim_array(pt: int) -> MemberType:
    return MemberType(BT_PRIMITIVE_ARRAY, primitive=pt)


def string_type() -> MemberType:
    return MemberType(BT_STRING)


def string_array() -> MemberType:
    return MemberType(BT_STRING_ARRAY)


def class_type(name: str) -> MemberType:
    return MemberType(BT_CLASS, class_name=name)


def class_array_type(name: str) -> MemberType:
    """A ``Name[]`` member: BinaryFormatter types it as a class named ``Name[]``."""
    return MemberType(BT_CLASS, class_name=name + "[]")


@dataclass
class Instance:
    """A value to serialize: ``cls`` plus member values (by member name)."""
    cls: Class
    values: Dict[str, Any]


@dataclass
class ClassArray:
    """``T[]`` of a user class (elements are :class:`Instance` or ``None``)."""
    element: Class
    items: List[Optional[Instance]]


class NrbfWriter:
    """Writes an object graph the way BinaryFormatter does.

    Layout rules reproduced from BinaryFormatter so that output matches the
    game's own files byte for byte:

    * the root object gets id 1, the header's root id is 1 and header id -1;
    * a library record precedes the first class that uses it;
    * the first instance of a class is a ClassWithMembersAndTypes record, later
      ones are ClassWithId records pointing at it;
    * strings are written inline (BinaryObjectString) the first time a string
      object is seen and as MemberReference afterwards;
    * class instances and arrays are never inlined: a MemberReference is written
      and the object is queued, then written after the current object (FIFO);
    * consecutive nulls in object arrays collapse into ObjectNullMultiple256.
    """

    def __init__(self):
        self.w = Writer()
        self.next_id = 1
        self.libraries: Dict[str, int] = {}
        self.class_ids: Dict[int, int] = {}   # id(Class) -> object id of first instance
        self.ids: Dict[int, int] = {}          # id(value) -> object id
        self.queue: List[Any] = []

    def _id_for(self, value) -> Tuple[int, bool]:
        key = id(value)
        if key in self.ids:
            return self.ids[key], False
        oid = self.next_id
        self.next_id += 1
        self.ids[key] = oid
        return oid, True

    def _library(self, name: str) -> int:
        if name not in self.libraries:
            lid = self.next_id
            self.next_id += 1
            self.libraries[name] = lid
            self.w.u8(BINARY_LIBRARY)
            self.w.i32(lid)
            self.w.dotnet_string(name)
        return self.libraries[name]

    def write(self, root: Instance) -> bytes:
        w = self.w
        w.u8(SERIALIZED_STREAM_HEADER)
        w.i32(1)
        w.i32(-1)
        w.i32(1)
        w.i32(0)
        self._id_for(root)
        self.queue.append(root)
        while self.queue:
            self._write_object(self.queue.pop(0))
        w.u8(MESSAGE_END)
        return w.getvalue()

    # ---- objects

    def _write_object(self, value) -> None:
        oid = self.ids[id(value)]
        if isinstance(value, Instance):
            self._write_instance(oid, value)
        elif isinstance(value, PrimitiveArray):
            self.w.u8(ARRAY_SINGLE_PRIMITIVE)
            self.w.i32(oid)
            items = value.items
            self.w.i32(len(items))
            self.w.u8(value.primitive)
            if value.primitive == PT_BYTE:
                self.w.bytes(bytes(items))
            else:
                for v in items:
                    _write_prim(self.w, value.primitive, v)
        elif isinstance(value, StringArray):
            self.w.u8(ARRAY_SINGLE_STRING)
            self.w.i32(oid)
            self.w.i32(len(value.items))
            self._write_elements(value.items)
        elif isinstance(value, ClassArray):
            lib = self._library(value.element.library) if value.element.library else None
            self.w.u8(BINARY_ARRAY)
            self.w.i32(oid)
            self.w.u8(0)          # Single
            self.w.i32(1)         # rank
            self.w.i32(len(value.items))
            self.w.u8(BT_CLASS)
            self.w.dotnet_string(value.element.name)
            self.w.i32(lib if lib is not None else 0)
            self._write_elements(value.items)
        else:
            raise TypeError("cannot serialize %r" % type(value))

    def _write_instance(self, oid: int, inst: Instance) -> None:
        w = self.w
        cls = inst.cls
        first = self.class_ids.get(id(cls))
        if first is not None:
            w.u8(CLASS_WITH_ID)
            w.i32(oid)
            w.i32(first)
        else:
            lib = self._library(cls.library) if cls.library else None
            self.class_ids[id(cls)] = oid
            w.u8(CLASS_WITH_MEMBERS_AND_TYPES if lib is not None else SYSTEM_CLASS_WITH_MEMBERS_AND_TYPES)
            w.i32(oid)
            w.dotnet_string(cls.name)
            w.i32(len(cls.members))
            for name, _ in cls.members:
                w.dotnet_string(name)
            for _, mt in cls.members:
                w.u8(mt.binary_type)
            for _, mt in cls.members:
                if mt.binary_type in (BT_PRIMITIVE, BT_PRIMITIVE_ARRAY):
                    w.u8(mt.primitive)
                elif mt.binary_type == BT_SYSTEM_CLASS:
                    w.dotnet_string(mt.class_name)
                elif mt.binary_type == BT_CLASS:
                    w.dotnet_string(mt.class_name)
                    w.i32(self._class_library_id(cls, mt))
            if lib is not None:
                w.i32(lib)
        for name, mt in cls.members:
            v = inst.values.get(name)
            if mt.binary_type == BT_PRIMITIVE:
                _write_prim(w, mt.primitive, v)
            else:
                self._write_member(v)

    def _class_library_id(self, cls: Class, mt: MemberType) -> int:
        # every user class of the game lives in the same assembly
        return self._library(cls.library) if cls.library else 0

    def _write_member(self, v) -> None:
        w = self.w
        if v is None:
            w.u8(OBJECT_NULL)
            return
        if isinstance(v, str):
            oid, new = self._id_for_string(v)
            if new:
                w.u8(BINARY_OBJECT_STRING)
                w.i32(oid)
                w.dotnet_string(v)
            else:
                w.u8(MEMBER_REFERENCE)
                w.i32(oid)
            return
        oid, new = self._id_for(v)
        w.u8(MEMBER_REFERENCE)
        w.i32(oid)
        if new:
            self.queue.append(v)

    def _id_for_string(self, s: str) -> Tuple[int, bool]:
        # BinaryFormatter tracks strings by object identity; equal strings built
        # separately are separate objects. Python interns some strings, so each
        # string is treated as a new object, matching the common case.
        oid = self.next_id
        self.next_id += 1
        return oid, True

    def _write_elements(self, items: List[Any]) -> None:
        i = 0
        while i < len(items):
            if items[i] is None:
                j = i
                while j < len(items) and items[j] is None:
                    j += 1
                run = j - i
                while run > 0:
                    if run == 1:
                        self.w.u8(OBJECT_NULL)
                        run = 0
                    else:
                        chunk = min(run, 255)
                        self.w.u8(OBJECT_NULL_MULTIPLE_256)
                        self.w.u8(chunk)
                        run -= chunk
                i = j
            else:
                self._write_member(items[i])
                i += 1


@dataclass
class StringArray:
    """``string[]`` (elements are ``str`` or ``None``)."""
    items: List[Optional[str]]


def write(root: Instance) -> bytes:
    """Serialize ``root`` like BinaryFormatter would."""
    return NrbfWriter().write(root)
