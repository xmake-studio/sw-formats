"""Read and write Sandbox World ``.structure`` files (saved buildings).

The same encoding is embedded in ``.save`` files (the ``building`` field). See
``docs/structure.md`` for the byte-level specification.
"""

from __future__ import annotations

import gzip
import math
import re
from dataclasses import dataclass, field
from typing import List, Optional, Sequence, Tuple, Union

from ._binary import FormatError, Reader, Writer, f32, pack_bits_lsb, unpack_bits_lsb
from .catalog import (CUSTOM_DATA_MATH, CUSTOM_DATA_MICROCONTROLLER, BlockCatalog)

Vec3 = Tuple[float, float, float]
Quat = Tuple[float, float, float, float]
RGBA = Tuple[int, int, int, int]
RGBAf = Tuple[float, float, float, float]

LATEST_VERSION = 10
#: First byte of a gzip stream; never used as a version so compressed files can be detected.
GZIP_RESERVED_VERSION = 31
PAINT_FLAG = 0x40
HIGH_PRECISION_FLAG = 0x80

_ROT_MULT = f32(65535 / 360)   # degrees -> u16 steps
_I16_MAX = 32767


# --------------------------------------------------------------------------- model

@dataclass
class Gradient:
    color_keys: List[RGBAf] = field(default_factory=list)
    color_times: List[float] = field(default_factory=list)
    alpha_keys: List[float] = field(default_factory=list)
    alpha_times: List[float] = field(default_factory=list)


@dataclass
class MathData:
    """Trailer of the math block (``customData == "math"``)."""
    expression: str = ""
    dont_clamp_output: bool = False
    slot_block_indices: bytes = b""     # input wire indices, 255, output wire indices
    slot_ids: bytes = b""


@dataclass
class MicrocontrollerData:
    """Trailer of the microcontroller (``customData == "microcontroller"``)."""
    stripped_source: str = ""
    run_every_cycle: bool = True
    slot_block_indices: bytes = b""
    slot_ids: bytes = b""
    data_blobs: List[bytes] = field(default_factory=list)

    @property
    def source(self) -> str:
        """The program as the player sees it (``[@k]`` markers expanded)."""
        return decode_script(self.stripped_source, self.data_blobs)

    @source.setter
    def source(self, value: str) -> None:
        self.stripped_source, self.data_blobs = encode_script(value)


@dataclass
class BlockSettings:
    """The block's settings panel. Which index means what depends on the block type."""
    toggles: List[bool] = field(default_factory=list)          # game: Ticks
    values: List[float] = field(default_factory=list)          # game: Values (sliders, numbers)
    block_refs: List[List[int]] = field(default_factory=list)  # game: Fields; block indices, -1 = none
    dropdowns: List[int] = field(default_factory=list)         # game: DropFields
    colors: List[RGBAf] = field(default_factory=list)          # 0..1 floats
    gradients: List[Gradient] = field(default_factory=list)
    vectors: List[Vec3] = field(default_factory=list)
    custom: Optional[Union[MathData, MicrocontrollerData]] = None


@dataclass
class Joint:
    """A bearing/absorber-like block holding another block (game: BearingConectedBlock)."""
    target: int                                   # index of the held block in Structure.blocks
    external: bool = False                        # v9+: holds a block of another, existing root
    rest_position: Optional[Vec3] = None          # v10+: rest pose of the held block,
    rest_rotation: Optional[Quat] = None          #       in the joint block's local space


@dataclass
class Block:
    id: int
    root: int = 0
    position: Vec3 = (0.0, 0.0, 0.0)              # world units
    rotation: Vec3 = (0.0, 0.0, 0.0)              # Unity Euler angles, degrees
    name: Optional[str] = None                    # player-given name
    state: float = 0.0                            # game: EnableState, 0..1 (switch/slider position)
    enable_state: float = 0.0                     # game: EnableStateCurrent
    joint: Optional[Joint] = None
    wires: List[int] = field(default_factory=list)   # game: ConnectedIds_global; 65535 = missing
    extra_ints: List[int] = field(default_factory=list)  # game: AdditionalInts
    settings: Optional[BlockSettings] = None
    color: Optional[RGBA] = None                  # paint (0..255); None = unpainted
    metallic: Optional[int] = None                # paint levels 0..14, None = material default
    smoothness: Optional[int] = None

    @property
    def has_paint_override(self) -> bool:
        return self.color is not None and (self.metallic is not None or self.smoothness is not None)


@dataclass
class Root:
    """A rigid body: blocks that move together."""
    position: Vec3 = (0.0, 0.0, 0.0)
    rotation: Vec3 = (0.0, 0.0, 0.0)
    frozen: bool = False                          # only stored by .save files (freezedRoots)
    # as read from the file (v1+); recomputed when writing
    bounds_center: Optional[Vec3] = None
    bounds_size: Optional[Vec3] = None
    last_block_index: Optional[int] = None


@dataclass
class Structure:
    roots: List[Root] = field(default_factory=list)
    blocks: List[Block] = field(default_factory=list)
    version: int = LATEST_VERSION                 # version the data was read from
    high_precision: bool = False

    # ---- convenience

    @classmethod
    def load(cls, path, catalog: Optional[BlockCatalog] = None) -> "Structure":
        with open(path, "rb") as f:
            return read(f.read(), catalog)

    def save(self, path, **kwargs) -> None:
        with open(path, "wb") as f:
            f.write(write(self, **kwargs))

    def to_bytes(self, **kwargs) -> bytes:
        return write(self, **kwargs)

    def blocks_of(self, root_index: int) -> List[Block]:
        return [b for b in self.blocks if b.root == root_index]

    def sort_blocks_by_root(self) -> None:
        """Reorder blocks so each root's blocks are contiguous (required by version 2+),
        drop roots without blocks, and remap every block index stored in the data."""
        used = sorted({b.root for b in self.blocks})
        root_map = {old: new for new, old in enumerate(used)}
        order = sorted(range(len(self.blocks)), key=lambda i: (self.blocks[i].root, i))
        index_map = {old: new for new, old in enumerate(order)}

        def remap(i: int) -> int:
            return index_map.get(i, i)

        blocks = [self.blocks[i] for i in order]
        for b in blocks:
            b.root = root_map[b.root]
            if b.joint is not None:
                b.joint.target = remap(b.joint.target)
            b.wires = [w if w == 0xFFFF else remap(w) for w in b.wires]
            if b.settings is not None:
                b.settings.block_refs = [[r if r < 0 else remap(r) for r in refs] for refs in b.settings.block_refs]
        self.roots = [self.roots[i] for i in used]
        self.blocks = blocks


# --------------------------------------------------------------------------- reading

def read(data: bytes, catalog: Optional[BlockCatalog] = None) -> Structure:
    """Parse a building. gzip-compressed input is detected and unpacked."""
    if is_gzip(data):
        data = gzip.decompress(data)
    catalog = catalog or BlockCatalog.default()
    r = Reader(data)
    s = _read(r, catalog)
    if r.remaining:
        raise FormatError("%d unexpected bytes after the building" % r.remaining)
    return s


def is_gzip(data: bytes) -> bool:
    return len(data) >= 18 and data[0] == 0x1F and data[1] == 0x8B and data[2] == 8


def _read(r: Reader, catalog: BlockCatalog) -> Structure:
    header = r.u8()
    hp = bool(header & HIGH_PRECISION_FLAG)
    paint = bool(header & PAINT_FLAG)
    version = header & 0x3F
    if paint and version == 0:
        raise FormatError("paint overrides need version 1 or newer")
    if version > LATEST_VERSION:
        raise FormatError("building version %d is newer than this library (%d)" % (version, LATEST_VERSION))

    colors: Optional[List[int]] = None
    rotations: Optional[List[Tuple[int, int, int]]] = None
    single_byte_rot = False
    if version > 5 and not hp:
        nc = r.u8()
        nr = r.u16()
        if nc != 0xFF:
            colors = [r.u16() for _ in range(nc)]
        if nr != 0xFFFF:
            rotations = [(r.u16(), r.u16(), r.u16()) for _ in range(nr)]
            single_byte_rot = nr <= 256

    roots = []
    for _ in range(r.u16()):
        root = Root(position=_read_vec3(r), rotation=_read_vec3(r))
        if version >= 1:
            root.bounds_center = _read_vec3(r)
            root.bounds_size = _read_vec3(r)
        if version >= 2:
            root.last_block_index = r.u16()
        roots.append(root)

    mults = [_pos_mult(rt.bounds_size) if rt.bounds_size else None for rt in roots]

    blocks = []
    root_index = 0
    for i in range(r.u16()):
        if version >= 2 and root_index + 1 < len(roots) and i > roots[root_index].last_block_index:
            root_index += 1
        blocks.append(_read_block(r, version, hp, paint, catalog, roots, mults, root_index,
                                  colors, rotations, single_byte_rot))

    return Structure(roots=roots, blocks=blocks, version=version, high_precision=hp)


def _read_vec3(r: Reader) -> Vec3:
    return (r.f32(), r.f32(), r.f32())


def _pos_mult(size: Vec3) -> Vec3:
    return tuple(f32(f32(1.0 / s) * _I16_MAX) if s != 0 else math.inf for s in size)


def _read_block(r, version, hp, paint, catalog, roots, mults, root_index, colors, rotations, single_byte_rot) -> Block:
    override = False
    if version == 0 or hp:
        raw_pos = (r.f32(), r.f32(), r.f32())
    else:
        x = r.i16()
        # In a signed 15-bit offset, bits 15 and 14 normally match.
        if paint and not -16384 <= x <= 16383:
            override = True
            x ^= 0x4000
        raw_pos = (x, r.i16(), r.i16())

    if hp:
        angle = r.f32()
        # The sign bit also carries the flag when the X angle is -0.0.
        override = paint and math.copysign(1.0, angle) < 0
        rot = (-angle if override else angle, r.f32(), r.f32())
    else:
        if rotations is not None:
            q = rotations[r.u8() if single_byte_rot else r.u16()]
        else:
            q = (r.u16(), r.u16(), r.u16())
        rot = tuple(f32(v / _ROT_MULT) for v in q)

    block_id = r.u8()
    if block_id not in catalog:
        raise FormatError("unknown block id %d" % block_id)
    info = catalog[block_id]

    if version < 2:
        root = r.u8()
    else:
        root = root_index

    bits = unpack_bits_lsb(r.u8())
    has_name, has_wires, no_settings, no_color, no_joint, no_ints, state_is_int, has_state = bits

    if version > 0 and not hp:
        rt, m = roots[root], mults[root]
        pos = tuple(f32(f32(raw_pos[k] / m[k]) + rt.bounds_center[k]) for k in range(3))
    else:
        pos = raw_pos

    b = Block(id=block_id, root=root, position=pos, rotation=rot)
    full = version == 0 or not info.stateless

    if full or (version >= 3 and has_state):
        v = r.u8()
        b.enable_state = float(v) if state_is_int else f32(v / 255)

    if full:
        if has_name:
            b.name = r.dotnet_string()
        b.state = min(f32(r.u8() / 254), 1.0)
        if not no_joint:
            raw = r.u16()
            joint = Joint(target=raw)
            if version >= 9:
                joint.external = bool(raw & 0x8000)
                joint.target = raw & 0x7FFF
            if version >= 10 and r.bool():
                joint.rest_position = (r.f32(), r.f32(), r.f32())
                joint.rest_rotation = (r.f32(), r.f32(), r.f32(), r.f32())
            b.joint = joint
        if has_wires:
            n = r.u16() if version == 0 else r.u8()
            b.wires = [r.u16() for _ in range(n)]

    if not no_ints and full:
        n = r.u16() if version == 0 else r.u8()
        b.extra_ints = [r.i32() for _ in range(n)]

    if not no_settings and full:
        b.settings = _read_settings(r, version, info)

    if not no_color:
        if version == 0:
            b.color = (r.u8(), r.u8(), r.u8(), r.u8())
        elif colors is not None:
            b.color = rgb565_to_rgba(colors[r.u8()])
        else:
            b.color = rgb565_to_rgba(r.u16())
        if override:
            packed = r.u8()
            metallic, smoothness = packed >> 4, packed & 15
            b.metallic = None if metallic == 15 else metallic
            b.smoothness = None if smoothness == 15 else smoothness
    return b


def _read_color(r: Reader) -> RGBAf:
    return tuple(f32(r.u8() / 255) for _ in range(4))


def _read_gradient(r: Reader) -> Gradient:
    return Gradient(
        color_keys=[_read_color(r) for _ in range(r.u16())],
        color_times=[r.f32() for _ in range(r.u16())],
        alpha_keys=[r.f32() for _ in range(r.u16())],
        alpha_times=[r.f32() for _ in range(r.u16())],
    )


def _fold_custom_shape(vectors: List[List[float]]) -> None:
    """The game merges the y of the two size vectors into the centers (see docs)."""
    if len(vectors) >= 4:
        vectors[0][1] = f32(vectors[0][1] + f32(vectors[1][1] * 0.5))
        vectors[2][1] = f32(vectors[2][1] + f32(vectors[3][1] * -0.5))
        vectors[1][1] = 0.0
        vectors[3][1] = 0.0


def _read_settings(r: Reader, version: int, info) -> BlockSettings:
    s = BlockSettings()
    if version == 0:
        s.toggles = [r.bool() for _ in range(r.u16())]
        s.values = [r.f32() for _ in range(r.u16())]
        n = r.u16()
        if n >= 32767:
            n -= 32767
            vecs = [list(_read_vec3(r)) for _ in range(r.u16())]
            if info.custom_shape:
                _fold_custom_shape(vecs)
            s.vectors = [tuple(v) for v in vecs]
        s.block_refs = [[r.i32() for _ in range(r.u16())] for _ in range(n)]
        s.dropdowns = [r.i32() for _ in range(r.u16())]
        s.colors = [_read_color(r) for _ in range(r.u16())]
        s.gradients = [_read_gradient(r) for _ in range(r.u16())]
    else:
        if version < 5:
            s.toggles = [r.bool() for _ in range(r.u8())]
        else:
            n = r.u8()
            packed = r.bytes((n + 7) // 8)
            s.toggles = [bool(packed[k // 8] & (0x80 >> (k % 8))) for k in range(n)]
        s.values = [r.f32() for _ in range(r.u8())]
        n = r.u8()
        if info.custom_shape:
            lo, hi = r.i8(), r.i8()
            vecs = []
            for k in range(n):
                x = _map_back(r.u16(), lo, hi)
                y = 0.0 if (version >= 7 and k % 2 == 1) else _map_back(r.u16(), lo, hi)
                z = _map_back(r.u16(), lo, hi)
                vecs.append([x, y, z])
            if version < 4:
                _fold_custom_shape(vecs)
            s.vectors = [tuple(v) for v in vecs]
            n = 0
        elif n >= 127:
            n -= 127
            s.vectors = [_read_vec3(r) for _ in range(r.u8())]
        for _ in range(n):
            if version < 5:
                s.block_refs.append([r.i32() for _ in range(r.u8())])
            else:
                s.block_refs.append([(-1 if v == 0xFFFF else v) for v in (r.u16() for _ in range(r.u8()))])
        if version < 5:
            s.dropdowns = [r.i32() for _ in range(r.u8())]
            s.colors = [_read_color(r) for _ in range(r.u8())]
            s.gradients = [_read_gradient(r) for _ in range(r.u8())]
        else:
            b = r.u8()
            s.dropdowns = [r.u8() for _ in range(b & 0x3F)]
            if b & 0x40:
                s.colors = [_read_color(r) for _ in range(r.u8())]
            if b & 0x80:
                s.gradients = [_read_gradient(r) for _ in range(r.u8())]

    if info.custom_data == CUSTOM_DATA_MATH:
        n = r.u16()
        s.custom = MathData(dont_clamp_output=bool(n & 0x8000))
        s.custom.expression = r.bytes(n & 0x7FFF).decode("ascii", errors="replace")
        s.custom.slot_block_indices = r.bytes(r.u8())
        s.custom.slot_ids = r.bytes(r.u8())
    elif info.custom_data == CUSTOM_DATA_MICROCONTROLLER:
        n = r.u16()
        c = MicrocontrollerData(run_every_cycle=not (n & 0x8000))
        c.stripped_source = r.bytes(n & 0x7FFF).decode("utf-8", errors="replace")
        c.slot_block_indices = r.bytes(r.u8())
        c.slot_ids = r.bytes(r.u8())
        for _ in range(r.u16()):
            ln = r.i32()
            c.data_blobs.append(r.bytes(max(ln, 0)))
        s.custom = c
    return s


def _map_back(v: int, lo: int, hi: int) -> float:
    return f32(f32(f32(v / 65535) * (hi - lo)) + lo)


def rgb565_to_rgba(c: int) -> RGBA:
    """Expand the game's 16-bit color: blue in bits 11-15, green 5-10, red 0-4.

    Each channel's missing low bits are filled with the low bits of the channel
    itself (``v5 << 3 | v5 & 7``, ``v6 << 2 | v6 & 3``), exactly like the game.
    Alpha is always 255.
    """
    b5, g6, r5 = c >> 11, (c >> 5) & 0x3F, c & 0x1F
    return ((r5 << 3) | (r5 & 7), (g6 << 2) | (g6 & 3), (b5 << 3) | (b5 & 7), 255)


def rgba_to_rgb565(c: Sequence[int]) -> int:
    """Pack RGB into the game's 16-bit color (blue high, red low); alpha is dropped."""
    return ((c[2] & 0xF8) << 8) | ((c[1] & 0xFC) << 3) | ((c[0] & 0xF8) >> 3)


# --------------------------------------------------------------------------- writing

def write(s: Structure, version: int = LATEST_VERSION, high_precision: bool = False,
          compress: bool = False, catalog: Optional[BlockCatalog] = None) -> bytes:
    """Serialize a building the way the game does.

    ``version`` is raised automatically when the data needs a newer one (paint
    overrides need 1, external joints 9, joint rest poses 10). ``high_precision`` (version 8+) stores
    raw floats instead of quantized positions/rotations; the game uses it inside
    ``.save`` files and the quantized form for ``.structure`` files.
    """
    catalog = catalog or BlockCatalog.default()
    if not 0 <= version <= LATEST_VERSION:
        raise ValueError("version must be 0..%d" % LATEST_VERSION)
    paint = any(b.has_paint_override for b in s.blocks)
    if paint:
        version = max(version, 1)
    for b in s.blocks:
        if b.joint and b.joint.external:
            version = max(version, 10 if b.joint.rest_position is not None else 9)
    hp = high_precision
    if hp and version < 8:
        raise ValueError("high precision needs version 8 or newer")
    _validate(s, catalog, version)

    w = Writer()
    w.u8(version | (HIGH_PRECISION_FLAG if hp else 0) | (PAINT_FLAG if paint else 0))

    color_ids: List[int] = []
    rot_ids: List[int] = []
    use_colors = use_rots = single_byte_rot = False
    if version > 5 and not hp:
        colors: dict = {}
        rots: dict = {}
        colored = 0
        for b in s.blocks:
            rot_ids.append(rots.setdefault(_quantize_rot(b.rotation), len(rots)))
            if b.color is not None:
                colored += 1
                color_ids.append(colors.setdefault(rgba_to_rgb565(b.color), len(colors)))
            else:
                color_ids.append(-1)
        avg_colors = f32(colored / len(colors)) if colors else math.nan
        avg_rots = f32(len(s.blocks) / len(rots)) if rots else math.nan
        use_colors = avg_colors > 2.0 and len(colors) < 255
        single_byte_rot = len(rots) <= 256
        use_rots = avg_rots > (f32(1.2) if single_byte_rot else 1.5) and len(rots) < 65535
        single_byte_rot = single_byte_rot and use_rots
        w.u8(len(colors) if use_colors else 0xFF)
        w.u16(len(rots) if use_rots else 0xFFFF)
        if use_colors:
            for c in colors:
                w.u16(c)
        if use_rots:
            for q in rots:
                for v in q:
                    w.u16(v)

    # roots
    last_index = [-1] * len(s.roots)
    for i, b in enumerate(s.blocks):
        last_index[b.root] = i
    mults: List[Vec3] = []
    centers: List[Vec3] = []
    w.u16(len(s.roots))
    for ri, root in enumerate(s.roots):
        _write_vec3(w, root.position)
        _write_vec3(w, root.rotation)
        if version >= 1:
            center, size = _root_bounds(root, [b for b in s.blocks if b.root == ri])
            centers.append(center)
            mults.append(_pos_mult(size))
            _write_vec3(w, center)
            _write_vec3(w, size)
        if version >= 2:
            li = last_index[ri]
            if li < 0:   # an empty root: the game keeps the previous root's last index
                li = max(last_index[:ri] + [0])
            w.u16(li)

    w.u16(len(s.blocks))
    for i, b in enumerate(s.blocks):
        info = catalog[b.id]
        override = b.has_paint_override
        if version == 0 or hp:
            _write_vec3(w, b.position)
        else:
            c, m = centers[b.root], mults[b.root]
            for k in range(3):
                offset = _trunc_i16(f32(f32(b.position[k] - c[k]) * m[k]))
                if paint and k == 0:
                    offset = max(-16384, min(16383, offset))
                    if override:
                        offset ^= 0x4000
                w.i16(offset)
        if hp:
            x, y, z = b.rotation
            if paint:
                x = f32(x)
                if x == 0 or math.isnan(x):
                    x = 0.0
                elif x < 0:
                    # Match Unity's Mathf.Repeat in single precision.
                    turns = math.floor(f32(x / 360.0))
                    x = min(360.0, max(0.0, f32(x - f32(turns * 360.0))))
                if override:
                    x = -x
            _write_vec3(w, (x, y, z))
        elif use_rots:
            (w.u8 if single_byte_rot else w.u16)(rot_ids[i])
        else:
            for v in _quantize_rot(b.rotation):
                w.u16(v)
        w.u8(b.id)
        if version < 2:
            w.u8(b.root)

        bits = [
            bool(b.name),
            bool(b.wires),
            b.settings is None,
            b.color is None,
            b.joint is None,
            not b.extra_ints,
            b.enable_state > 1,
            version >= 3 and b.enable_state != 0,
        ]
        w.u8(pack_bits_lsb(bits))

        full = version == 0 or not info.stateless
        if full or bits[7]:
            if bits[6]:
                w.u8(int(b.enable_state))
            else:
                w.u8(int(f32(b.enable_state * 255)))
        if full:
            if bits[0]:
                w.dotnet_string(b.name)
            w.u8(int(f32(b.state * 254)))
            if b.joint is not None:
                j = b.joint
                if version >= 9:
                    w.u16((j.target & 0x7FFF) | (0x8000 if j.external else 0))
                else:
                    w.u16(j.target)
                if version >= 10:
                    rest = j.external and j.rest_position is not None
                    w.bool(rest)
                    if rest:
                        _write_vec3(w, j.rest_position)
                        for v in (j.rest_rotation or (0.0, 0.0, 0.0, 1.0)):
                            w.f32(v)
            if bits[1]:
                (w.u16 if version == 0 else w.u8)(len(b.wires))
                for v in b.wires:
                    w.u16(v)
        if b.extra_ints and full:
            (w.u16 if version == 0 else w.u8)(len(b.extra_ints))
            for v in b.extra_ints:
                w.i32(v)
        if b.settings is not None and full:
            _write_settings(w, b.settings, version, info)
        if b.color is not None:
            if version == 0:
                for v in b.color:
                    w.u8(v)
            elif use_colors:
                w.u8(color_ids[i])
            else:
                w.u16(rgba_to_rgb565(b.color))
            if override:
                metallic = 15 if b.metallic is None else b.metallic
                smoothness = 15 if b.smoothness is None else b.smoothness
                w.u8((metallic << 4) | smoothness)

    data = w.getvalue()
    return gzip.compress(data, mtime=0) if compress else data


def _validate(s: Structure, catalog: BlockCatalog, version: int) -> None:
    if len(s.roots) > 65535 or len(s.blocks) > 65535:
        raise ValueError("at most 65535 roots and 65535 blocks")
    prev = 0
    for i, b in enumerate(s.blocks):
        if not 0 <= b.root < len(s.roots):
            raise ValueError("block %d: root %d does not exist" % (i, b.root))
        if version >= 2 and b.root < prev:
            raise ValueError("version 2+ needs blocks grouped by root in ascending order (block %d); "
                             "call Structure.sort_blocks_by_root() first" % i)
        prev = b.root
        if not 0 <= b.id <= 255 or b.id not in catalog:
            raise ValueError("block %d: unknown block id %d" % (i, b.id))
        for level in (b.metallic, b.smoothness):
            if level is not None and (not isinstance(level, int) or not 0 <= level <= 14):
                raise ValueError("block %d: metallic and smoothness must be 0..14 or None" % i)
        if len(b.wires) > 255 or len(b.extra_ints) > 255:
            raise ValueError("block %d: at most 255 wires / extra ints" % i)
    used = {b.root for b in s.blocks}
    if version >= 2 and used and used != set(range(max(used) + 1)):
        raise ValueError("version 2+ cannot store an empty root before a non-empty one (the reader "
                         "assigns blocks by each root's last block index); call sort_blocks_by_root()")


def _write_vec3(w: Writer, v: Sequence[float]) -> None:
    w.f32(v[0])
    w.f32(v[1])
    w.f32(v[2])


def _quantize_rot(rot: Vec3) -> Tuple[int, int, int]:
    out = []
    for a in rot:
        a = a % 360.0
        out.append(min(int(f32(f32(a) * _ROT_MULT)), 65535))
    return tuple(out)


def _trunc_i16(v: float) -> int:
    i = int(v)  # truncation toward zero, like a C# cast
    return max(-32768, min(32767, i))


def _root_bounds(root: Root, blocks: List[Block]) -> Tuple[Vec3, Vec3]:
    """UnityEngine.Bounds(root.position, Vector3.one) grown over every block position."""
    center = [f32(v) for v in root.position]
    ext = [0.5, 0.5, 0.5]
    for b in blocks:
        for k in range(3):
            p = f32(b.position[k])
            lo = min(f32(center[k] - ext[k]), p)
            hi = max(f32(center[k] + ext[k]), p)
            ext[k] = f32(f32(hi - lo) * 0.5)
            center[k] = f32(lo + ext[k])
    return tuple(center), tuple(f32(e * 2) for e in ext)


def _write_color(w: Writer, c: RGBAf) -> None:
    for v in c:
        w.u8(int(f32(v * 255)) & 0xFF)


def _write_gradient(w: Writer, g: Gradient) -> None:
    w.u16(len(g.color_keys))
    for c in g.color_keys:
        _write_color(w, c)
    for arr in (g.color_times, g.alpha_keys, g.alpha_times):
        w.u16(len(arr))
        for v in arr:
            w.f32(v)


def _check255(name: str, items) -> None:
    if len(items) > 255:
        raise ValueError("settings %s: at most 255 entries" % name)


def _write_settings(w: Writer, s: BlockSettings, version: int, info) -> None:
    if version == 0:
        w.u16(len(s.toggles))
        for v in s.toggles:
            w.bool(v)
        w.u16(len(s.values))
        for v in s.values:
            w.f32(v)
        w.u16(len(s.block_refs) + (32767 if s.vectors else 0))
        if s.vectors:
            w.u16(len(s.vectors))
            for v in s.vectors:
                _write_vec3(w, v)
        for refs in s.block_refs:
            w.u16(len(refs))
            for v in refs:
                w.i32(v)
        w.u16(len(s.dropdowns))
        for v in s.dropdowns:
            w.i32(v)
        w.u16(len(s.colors))
        for c in s.colors:
            _write_color(w, c)
        w.u16(len(s.gradients))
        for g in s.gradients:
            _write_gradient(w, g)
    else:
        for name in ("toggles", "values", "vectors", "colors", "gradients"):
            _check255(name, getattr(s, name))
        if version < 5:
            w.u8(len(s.toggles))
            for v in s.toggles:
                w.bool(v)
        else:
            w.u8(len(s.toggles))
            for k in range(0, len(s.toggles), 8):
                byte = 0
                for bit, v in enumerate(s.toggles[k:k + 8]):
                    if v:
                        byte |= 0x80 >> bit
                w.u8(byte)
        w.u8(len(s.values))
        for v in s.values:
            w.f32(v)
        if info.custom_shape:
            w.u8(len(s.vectors))
            vecs = [[f32(c) for c in v] for v in s.vectors]
            _fold_custom_shape(vecs)
            flat = [c for v in vecs for c in v]
            lo = math.floor(min(flat)) if flat else 0
            hi = math.ceil(max(flat)) if flat else 0
            if not -128 <= lo <= hi <= 127:
                raise ValueError("custom shape vectors must lie within -128..127")
            w.i8(lo)
            w.i8(hi)
            for k, v in enumerate(vecs):
                w.u16(_map(v[0], lo, hi))
                if version < 7 or k % 2 == 0:
                    w.u16(_map(v[1], lo, hi))
                w.u16(_map(v[2], lo, hi))
            refs: List[List[int]] = []
        else:
            if len(s.block_refs) >= 127:
                raise ValueError("at most 126 block reference fields")
            w.u8(len(s.block_refs) + (127 if s.vectors else 0))
            if s.vectors:
                w.u8(len(s.vectors))
                for v in s.vectors:
                    _write_vec3(w, v)
            refs = s.block_refs
        for field_refs in refs:
            _check255("block_refs", field_refs)
            w.u8(len(field_refs))
            for v in field_refs:
                if version < 5:
                    w.i32(v)
                else:
                    w.u16(0xFFFF if v == -1 else v)
        if version < 5:
            w.u8(len(s.dropdowns))
            for v in s.dropdowns:
                w.i32(v)
            w.u8(len(s.colors))
            for c in s.colors:
                _write_color(w, c)
            w.u8(len(s.gradients))
            for g in s.gradients:
                _write_gradient(w, g)
        else:
            if len(s.dropdowns) > 63:
                raise ValueError("at most 63 dropdowns")
            w.u8(len(s.dropdowns) | (0x40 if s.colors else 0) | (0x80 if s.gradients else 0))
            for v in s.dropdowns:
                w.u8(v)
            if s.colors:
                w.u8(len(s.colors))
                for c in s.colors:
                    _write_color(w, c)
            if s.gradients:
                w.u8(len(s.gradients))
                for g in s.gradients:
                    _write_gradient(w, g)

    c = s.custom
    if info.custom_data == CUSTOM_DATA_MATH:
        c = c if isinstance(c, MathData) else MathData()
        data = c.expression.encode("ascii", errors="replace")[:32767]
        w.u16(len(data) | (0x8000 if c.dont_clamp_output else 0))
        w.bytes(data)
        _write_bytes255(w, c.slot_block_indices)
        _write_bytes255(w, c.slot_ids)
    elif info.custom_data == CUSTOM_DATA_MICROCONTROLLER:
        c = c if isinstance(c, MicrocontrollerData) else MicrocontrollerData()
        data = c.stripped_source.encode("utf-8")[:32767]
        w.u16(len(data) | (0 if c.run_every_cycle else 0x8000))
        w.bytes(data)
        _write_bytes255(w, c.slot_block_indices)
        _write_bytes255(w, c.slot_ids)
        w.u16(len(c.data_blobs))
        for blob in c.data_blobs:
            w.i32(len(blob))
            w.bytes(blob)


def _write_bytes255(w: Writer, b: bytes) -> None:
    if len(b) > 255:
        raise ValueError("slot tables hold at most 255 entries")
    w.u8(len(b))
    w.bytes(bytes(b))


def _map(v: float, lo: int, hi: int) -> int:
    if hi == lo:
        return 0
    return max(0, min(65535, int(f32(f32(f32(v - lo) / (hi - lo)) * 65535))))


# --------------------------------------------------------------------------- microcontroller source

_DATA_LITERAL = re.compile(r"(data\s+\w+\s*=\s*)\[([^\]]*)\]")
_MARKER = re.compile(r"\[@(\d+)\]")


def encode_script(source: str) -> Tuple[str, List[bytes]]:
    """Split ``data NAME = [1, 2, 0x03]`` literals out of a program, like the game."""
    blobs: List[bytes] = []

    def repl(m):
        out = bytearray()
        for tok in m.group(2).split(","):
            tok = tok.strip()
            if not tok:
                continue
            try:
                v = int(tok[2:], 16) if tok[:2] in ("0x", "0X") else int(tok, 10)
            except ValueError:
                continue
            out.append(v & 0xFF)
        blobs.append(bytes(out))
        return "%s[@%d]" % (m.group(1), len(blobs) - 1)

    return _DATA_LITERAL.sub(repl, source or ""), blobs


def decode_script(stripped: str, blobs: Sequence[bytes]) -> str:
    if not stripped or not blobs:
        return stripped or ""

    def repl(m):
        k = int(m.group(1))
        if k >= len(blobs):
            return m.group(0)
        return "[" + ", ".join(str(v) for v in blobs[k]) + "]"

    return _MARKER.sub(repl, stripped)
