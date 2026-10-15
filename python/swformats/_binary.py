"""Little-endian binary reader/writer matching .NET's BinaryReader/BinaryWriter."""

from __future__ import annotations

import struct
from typing import List

_F32 = struct.Struct("<f")


def f32(x: float) -> float:
    """Round a Python float (a double) to the nearest IEEE-754 single, like a C# ``float``."""
    return _F32.unpack(_F32.pack(x))[0]


class FormatError(ValueError):
    """Raised when a file does not follow the format."""


class Reader:
    __slots__ = ("data", "pos")

    def __init__(self, data: bytes, pos: int = 0):
        self.data = memoryview(data) if not isinstance(data, memoryview) else data
        self.pos = pos

    @property
    def remaining(self) -> int:
        return len(self.data) - self.pos

    def bytes(self, n: int) -> bytes:
        if n < 0 or self.pos + n > len(self.data):
            raise FormatError("unexpected end of data")
        b = bytes(self.data[self.pos:self.pos + n])
        self.pos += n
        return b

    def _unpack(self, fmt: struct.Struct):
        if self.pos + fmt.size > len(self.data):
            raise FormatError("unexpected end of data")
        v = fmt.unpack_from(self.data, self.pos)[0]
        self.pos += fmt.size
        return v

    def u8(self) -> int:
        return self._unpack(_U8)

    def i8(self) -> int:
        return self._unpack(_I8)

    def bool(self) -> bool:
        return self.u8() != 0

    def u16(self) -> int:
        return self._unpack(_U16)

    def i16(self) -> int:
        return self._unpack(_I16)

    def u32(self) -> int:
        return self._unpack(_U32)

    def i32(self) -> int:
        return self._unpack(_I32)

    def i64(self) -> int:
        return self._unpack(_I64)

    def f32(self) -> float:
        return self._unpack(_F32)

    def f64(self) -> float:
        return self._unpack(_F64)

    def leb128(self) -> int:
        """Unsigned LEB128 ("7-bit encoded int"), at most 5 bytes / 32 bits."""
        result = shift = 0
        while True:
            b = self.u8()
            result |= (b & 0x7F) << shift
            if not b & 0x80:
                return result
            shift += 7
            if shift > 28:
                raise FormatError("bad varint")

    def zigzag(self) -> int:
        u = self.leb128()
        return (u >> 1) ^ -(u & 1)

    def dotnet_string(self) -> str:
        """``BinaryWriter.Write(string)``: LEB128 byte length, then UTF-8."""
        n = self.leb128()
        return self.bytes(n).decode("utf-8", errors="replace")


class Writer:
    __slots__ = ("buf",)

    def __init__(self):
        self.buf = bytearray()

    def getvalue(self) -> bytes:
        return bytes(self.buf)

    def bytes(self, b: bytes) -> None:
        self.buf += b

    def u8(self, v: int) -> None:
        self.buf += _U8.pack(v & 0xFF)

    def i8(self, v: int) -> None:
        self.buf += _I8.pack(v)

    def bool(self, v: bool) -> None:
        self.buf.append(1 if v else 0)

    def u16(self, v: int) -> None:
        self.buf += _U16.pack(v & 0xFFFF)

    def i16(self, v: int) -> None:
        self.buf += _I16.pack(v)

    def u32(self, v: int) -> None:
        self.buf += _U32.pack(v & 0xFFFFFFFF)

    def i32(self, v: int) -> None:
        self.buf += _I32.pack(v)

    def i64(self, v: int) -> None:
        self.buf += _I64.pack(v)

    def f32(self, v: float) -> None:
        self.buf += _F32.pack(v)

    def f64(self, v: float) -> None:
        self.buf += _F64.pack(v)

    def leb128(self, v: int) -> None:
        if v < 0:
            raise ValueError("leb128 value must be non-negative")
        while v >= 0x80:
            self.buf.append((v & 0x7F) | 0x80)
            v >>= 7
        self.buf.append(v)

    def zigzag(self, v: int) -> None:
        self.leb128(((v << 1) ^ (v >> 31)) & 0xFFFFFFFF)

    def dotnet_string(self, s: str) -> None:
        b = s.encode("utf-8")
        self.leb128(len(b))
        self.buf += b


def pack_bits_lsb(bits: List[bool]) -> int:
    """8 bools into a byte, element 0 in the least significant bit."""
    v = 0
    for i, b in enumerate(bits[:8]):
        if b:
            v |= 1 << i
    return v


def unpack_bits_lsb(v: int) -> List[bool]:
    return [bool(v & (1 << i)) for i in range(8)]


_U8 = struct.Struct("<B")
_I8 = struct.Struct("<b")
_U16 = struct.Struct("<H")
_I16 = struct.Struct("<h")
_U32 = struct.Struct("<I")
_I32 = struct.Struct("<i")
_I64 = struct.Struct("<q")
_F64 = struct.Struct("<d")
