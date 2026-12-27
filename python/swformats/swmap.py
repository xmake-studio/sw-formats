"""Read and write Sandbox World ``.swmap`` files (custom maps).

The reader is as strict as the game's: a file must be exactly what the game
writes for some valid map, otherwise :class:`FormatError` is raised. See
``docs/swmap.md`` for the byte-level specification.
"""

from __future__ import annotations

import datetime as _dt
import hashlib
import math
import struct
import unicodedata
import uuid
import zlib
from dataclasses import dataclass, field
from typing import List, Optional, Sequence, Tuple

from ._binary import FormatError, Reader, Writer, f32

Vec3 = Tuple[float, float, float]
Quat = Tuple[float, float, float, float]
RGBA = Tuple[int, int, int, int]

MAGIC = 0x504D5753            # "SWMP"
VERSION = 1
VERSION_ALPHA = 2             # prop colors carry alpha (written only when a prop needs it)
EXTENSION = ".swmap"

MAX_NAME_LENGTH = 48
MAX_AUTHOR_LENGTH = 32
MAX_ONLINE_FILE_BYTES = 1024 * 1024       # hosting / publishing / downloading limit
MAX_LOCAL_FILE_BYTES = 32 * 1024 * 1024
MAX_OBJECTS = 20000
MAX_CAPTURE_POINTS = 4
MAX_FLOORS = 40
MIN_SCALE, MAX_SCALE = 0.05, 5000.0
MIN_OBJECT_Y, MAX_OBJECT_Y = -1000.0, 4000.0
MAX_PREVIEW_BYTES = 256 * 1024
MAX_PREVIEW_SIDE = 1024

MIN_SIZE_METERS, MAX_SIZE_METERS = 128.0, 8000.0
METERS_TO_UNITS = 2.0
MAX_LAYERS = 4
MIN_HEIGHT_UNITS = -200.0
HEIGHT_RANGE_UNITS = 1000.0
DEFAULT_GROUND_UNITS = 4.0
HEIGHT_RES_OPTIONS = (129, 257, 513, 1025, 2049)
ALPHA_RES_OPTIONS = (128, 256, 512, 1024)

WEATHER_COUNT = 4
MIN_SHADOW, MAX_SHADOW, DEFAULT_SHADOW = 100, 4000, 300
MIN_FOG, MAX_FOG, DEFAULT_FOG = 50, 20000, 1500

FOG_LINEAR, FOG_EXPONENTIAL, FOG_EXPONENTIAL_SQUARED = 1, 2, 3

# object kinds
PROP, SPAWN, CAPTURE_POINT, PLAYER_SPAWN = 0, 1, 2, 3
# prop collision
COLLISION_DEFAULT, COLLISION_ON, COLLISION_OFF = 0, 1, 2
# spawn teams and vehicle types
TEAM_DEATHMATCH, TEAM_RED, TEAM_BLUE = 0, 1, 2
SPAWN_GROUND, SPAWN_WATER, SPAWN_AIRCRAFT = 1, 2, 4

_OBJ_YAW_ONLY, _OBJ_UNIFORM, _OBJ_FREE, _OBJ_COLOR = 1, 2, 4, 8
_OBJ_FLOORS, _OBJ_COLL_ON, _OBJ_COLL_OFF, _OBJ_GLOW = 16, 32, 64, 128
_PROP_FLAGS = 0xFF
_MARKER_FLAGS = _OBJ_YAW_ONLY | _OBJ_UNIFORM | _OBJ_FREE
_POS_QUANT = 64.0
_MAX_BODY = 16 + 2049 * 2049 * 2 + 16 + 1024 * 1024 * 3 + 8 + MAX_OBJECTS * 48


# --------------------------------------------------------------------------- model

@dataclass
class Environment:
    water: bool = True
    ice: bool = False
    edge_walls: bool = True        # invisible walls at the terrain edge
    time: float = 0.85             # sun position 0..2, 1 = noon
    weather: int = 1               # 0 clear, 1 sunny, 2 cloudy, 3 rain
    shadow_distance: int = DEFAULT_SHADOW   # world units
    fog: bool = False
    fog_mode: int = FOG_LINEAR
    fog_color: Tuple[int, int, int] = (160, 170, 180)
    fog_distance: int = DEFAULT_FOG         # world units


@dataclass
class Terrain:
    size_meters: float = 1024.0
    height_res: int = 513
    heights: List[int] = field(default_factory=list)   # u16, index = z * height_res + x
    alpha_res: int = 512
    layer_ids: List[int] = field(default_factory=list)
    splat: bytearray = field(default_factory=bytearray)  # index = (z * alpha_res + x) * layers + layer

    @property
    def world_size(self) -> float:
        return self.size_meters * METERS_TO_UNITS

    @property
    def layer_count(self) -> int:
        return len(self.layer_ids)

    def height_units(self, x: int, z: int) -> float:
        """Height of sample (x, z) in world units (water surface = 0)."""
        return sample_to_units(self.heights[z * self.height_res + x])

    def set_height_units(self, x: int, z: int, units: float) -> None:
        self.heights[z * self.height_res + x] = units_to_sample(units)

    def weights(self, x: int, z: int) -> List[int]:
        n = self.layer_count
        i = (z * self.alpha_res + x) * n
        return list(self.splat[i:i + n])

    @classmethod
    def flat(cls, size_meters: float = 1024.0, layer_ids: Sequence[int] = (2, 4, 5, 9),
             height_res: int = 0, alpha_res: int = 0, ground_units: float = DEFAULT_GROUND_UNITS) -> "Terrain":
        size_meters = clamp_size(size_meters)
        h = height_res if height_res in HEIGHT_RES_OPTIONS else default_height_res(size_meters)
        a = alpha_res if alpha_res in ALPHA_RES_OPTIONS else default_alpha_res(size_meters)
        n = len(layer_ids)
        splat = bytearray(a * a * n)
        if n:
            splat[0::n] = b"\xff" * (a * a)
        return cls(size_meters, h, [units_to_sample(ground_units)] * (h * h), a, list(layer_ids), splat)


@dataclass
class MapObject:
    kind: int = PROP
    prop_id: int = 0                       # catalog id (props only), see data/map-props.json
    position: Vec3 = (0.0, 0.0, 0.0)       # world units, map center = (0, y, 0)
    rotation: Quat = (0.0, 0.0, 0.0, 1.0)  # x, y, z, w (Unity convention)
    scale: Vec3 = (1.0, 1.0, 1.0)          # capture point: x is the radius
    color: Optional[RGBA] = None           # props only; alpha < 255 only for transparent props
    floors: int = 0                        # procedural city building floors, 0 = as designed
    collision: int = COLLISION_DEFAULT
    glow: bool = False
    team: int = TEAM_DEATHMATCH            # spawns
    spawn_type: int = SPAWN_GROUND         # spawns
    reserve: bool = False                  # spawns
    letter: int = 0                        # capture points: 0 = A .. 3 = D

    @property
    def yaw(self) -> float:
        return _yaw_of(self.rotation)

    @yaw.setter
    def yaw(self, degrees: float) -> None:
        self.rotation = yaw_quaternion(degrees)


@dataclass
class Caps:
    """Header summary: spawn counts [team * 3 + type index], capture points, player spawns."""
    spawn_counts: List[int] = field(default_factory=lambda: [0] * 9)
    capture_points: int = 0
    player_spawns: int = 0

    def to_bytes(self) -> bytes:
        return bytes(self.spawn_counts) + bytes([self.capture_points, self.player_spawns])

    @classmethod
    def from_bytes(cls, b: bytes) -> "Caps":
        return cls(list(b[:9]), b[9], b[10])

    @classmethod
    def compute(cls, objects: Sequence[MapObject]) -> "Caps":
        c = cls()
        for o in objects:
            if o.kind == SPAWN:
                t = min(max(o.team, 0), 2)
                idx = t * 3 + (1 if o.spawn_type == SPAWN_WATER else 2 if o.spawn_type == SPAWN_AIRCRAFT else 0)
                c.spawn_counts[idx] = min(c.spawn_counts[idx] + 1, 255)
            elif o.kind == CAPTURE_POINT:
                c.capture_points = min(c.capture_points + 1, 255)
            elif o.kind == PLAYER_SPAWN:
                c.player_spawns = min(c.player_spawns + 1, 255)
        return c


@dataclass
class MapHeader:
    id: str
    name: str
    author: str
    modified_ticks: int
    size_meters: float
    caps: Caps
    preview_jpeg: bytes
    version: int


@dataclass
class SwMap:
    id: str = field(default_factory=lambda: uuid.uuid4().hex)   # 32 lowercase hex chars
    name: str = ""
    author: str = ""
    modified_ticks: int = 0              # .NET ticks (100 ns since 0001-01-01), UTC
    preview_jpeg: Optional[bytes] = None
    env: Environment = field(default_factory=Environment)
    terrain: Terrain = field(default_factory=Terrain.flat)
    objects: List[MapObject] = field(default_factory=list)

    @classmethod
    def create(cls, name: str, size_meters: float = 1024.0, layer_ids: Sequence[int] = (2, 4, 5, 9),
               height_res: int = 0, alpha_res: int = 0) -> "SwMap":
        m = cls(name=name, terrain=Terrain.flat(size_meters, layer_ids, height_res, alpha_res))
        m.touch()
        return m

    @property
    def modified(self) -> _dt.datetime:
        return ticks_to_datetime(self.modified_ticks)

    def touch(self) -> None:
        """Set the modification time to now."""
        self.modified_ticks = datetime_to_ticks(_dt.datetime.now(_dt.timezone.utc))

    @property
    def caps(self) -> Caps:
        return Caps.compute(self.objects)

    @property
    def version(self) -> int:
        return version_for(self)

    @classmethod
    def load(cls, path, max_bytes: int = MAX_LOCAL_FILE_BYTES) -> "SwMap":
        with open(path, "rb") as f:
            return read(f.read(), max_bytes)

    def save(self, path) -> None:
        with open(path, "wb") as f:
            f.write(write(self))

    def to_bytes(self) -> bytes:
        return write(self)


# --------------------------------------------------------------------------- helpers

_EPOCH = _dt.datetime(1, 1, 1, tzinfo=_dt.timezone.utc)


def ticks_to_datetime(ticks: int) -> _dt.datetime:
    return _EPOCH + _dt.timedelta(microseconds=ticks // 10)


def datetime_to_ticks(d: _dt.datetime) -> int:
    if d.tzinfo is None:
        d = d.replace(tzinfo=_dt.timezone.utc)
    delta = d - _EPOCH
    return (delta.days * 86400 + delta.seconds) * 10_000_000 + delta.microseconds * 10


def units_to_sample(units: float) -> int:
    return min(max(_round_half_even(f32(f32(f32(units - MIN_HEIGHT_UNITS) / HEIGHT_RANGE_UNITS) * 65535)), 0), 65535)


def sample_to_units(sample: int) -> float:
    return MIN_HEIGHT_UNITS + sample / 65535 * HEIGHT_RANGE_UNITS


def clamp_size(meters: float) -> float:
    return min(max(_round_half_even(f32(meters / 16)) * 16.0, MIN_SIZE_METERS), MAX_SIZE_METERS)


def _next_pow2(v: int) -> int:
    return 1 << max(v - 1, 0).bit_length()


def default_height_res(size_meters: float) -> int:
    return min(max(_next_pow2(math.ceil(size_meters / 2)), 128), 512) + 1


def default_alpha_res(size_meters: float) -> int:
    return min(max(_next_pow2(math.ceil(size_meters / 2)), 128), 512)


def file_hash(data: bytes) -> str:
    """The lowercase SHA-256 hex digest the game uses to identify a map online."""
    return hashlib.sha256(data).hexdigest()


def yaw_quaternion(degrees: float) -> Quat:
    h = math.radians(degrees) / 2
    return (0.0, math.sin(h), 0.0, math.cos(h))


def _yaw_of(q: Quat) -> float:
    x, y, z, w = q
    # forward vector rotated by q, projected on the ground plane
    fx = 2 * (x * z + w * y)
    fz = 1 - 2 * (x * x + y * y)
    if fx * fx + fz * fz < 1e-6:
        return 0.0
    return math.degrees(math.atan2(fx, fz))


def _round_half_even(v: float) -> int:
    return int(round(v))


def version_for(m: SwMap) -> int:
    for o in m.objects:
        if o.kind == PROP and o.color is not None and o.color[3] < 255:
            return VERSION_ALPHA
    return VERSION


_FORBIDDEN_RANGES = ((0x0000, 0x001F), (0x007F, 0x009F), (0x200B, 0x200F), (0x2028, 0x202E), (0x2060, 0x206F))


def _forbidden(cu: int) -> bool:
    if cu in (0xFEFF, 0xFFFD):
        return True
    return any(lo <= cu <= hi for lo, hi in _FORBIDDEN_RANGES)


def _is_ws(cu: int) -> bool:
    if cu in (0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x85, 0xA0):
        return True
    if 0xD800 <= cu <= 0xDFFF:
        return False
    return unicodedata.category(chr(cu)) in ("Zs", "Zl", "Zp")


def clean_text(s: str, max_chars: int) -> str:
    """The game's text sanitizer for map names and authors (lengths in UTF-16 units)."""
    if not s:
        return ""
    raw = s.encode("utf-16-le", "surrogatepass")
    units = list(struct.unpack("<%dH" % (len(raw) // 2), raw))
    out = []
    for cu in units:
        if _forbidden(cu):
            continue
        out.append(0x2039 if cu == 0x3C else 0x203A if cu == 0x3E else cu)
    while out and _is_ws(out[0]):
        out.pop(0)
    while out and _is_ws(out[-1]):
        out.pop()
    if len(out) > max_chars:
        out = out[:max_chars]
        while out and _is_ws(out[-1]):
            out.pop()
    if out and 0xD800 <= out[-1] <= 0xDBFF:
        out.pop()
    return struct.pack("<%dH" % len(out), *out).decode("utf-16-le", "surrogatepass")


def is_valid_preview(jpeg: bytes) -> bool:
    """Baseline JPEG as Unity's Texture2D.EncodeToJPG writes it, at most 1024x1024 and 256 KB."""
    return preview_size(jpeg) is not None


def preview_size(b: bytes) -> Optional[Tuple[int, int]]:
    if b is None or len(b) < 4 or len(b) > MAX_PREVIEW_BYTES or b[0] != 0xFF or b[1] != 0xD8:
        return None
    i, size = 2, None
    while True:
        if i + 4 > len(b) or b[i] != 0xFF:
            return None
        marker = b[i + 1]
        ln = (b[i + 2] << 8) | b[i + 3]
        if ln < 2 or i + 2 + ln > len(b):
            return None
        if marker in (0xE0, 0xDB, 0xC4, 0xDD):
            pass
        elif marker == 0xC0:
            if size is not None or ln < 8:
                return None
            h = (b[i + 5] << 8) | b[i + 6]
            w = (b[i + 7] << 8) | b[i + 8]
            if not (1 <= w <= MAX_PREVIEW_SIDE and 1 <= h <= MAX_PREVIEW_SIDE):
                return None
            size = (w, h)
        elif marker == 0xDA:
            if size is None:
                return None
            j = i + 2 + ln
            while j < len(b) - 1:
                if b[j] == 0xFF:
                    nxt = b[j + 1]
                    if nxt == 0x00 or 0xD0 <= nxt <= 0xD7:
                        j += 2
                        continue
                    return size if (nxt == 0xD9 and j + 2 == len(b)) else None
                j += 1
            return None
        else:
            return None
        i += 2 + ln


# --------------------------------------------------------------------------- reading

def _read_clean_string(r: Reader, max_chars: int) -> str:
    n = r.leb128()
    if n > max_chars * 4:
        raise FormatError("string too long")
    try:
        s = r.bytes(n).decode("utf-8", errors="strict")
    except UnicodeDecodeError:
        raise FormatError("bad text") from None
    if s != clean_text(s, max_chars):
        raise FormatError("bad text")
    return s


def _read_header(r: Reader, legacy: bool = False) -> MapHeader:
    if r.u32() != MAGIC:
        raise FormatError("not a custom map file")
    version = r.u16()
    if version not in (VERSION, VERSION_ALPHA):
        raise FormatError("unsupported custom map format")
    if legacy:
        if version != VERSION or r.u8() != 32:
            raise FormatError("expected a legacy v1 map with a text id")
        raw_id = r.bytes(32)
        if any(c not in b"0123456789abcdefABCDEF" for c in raw_id):
            raise FormatError("bad map id")
        gid = uuid.UUID(hex=raw_id.decode("ascii"))
    else:
        gid = uuid.UUID(bytes_le=r.bytes(16))
    if not gid.int:
        raise FormatError("bad map id")
    map_id = gid.hex
    name = _read_clean_string(r, MAX_NAME_LENGTH)
    author = _read_clean_string(r, 64 if legacy else MAX_AUTHOR_LENGTH)
    if legacy:
        _read_clean_string(r, 128)  # author UID, absent in the current layout
        r.i64()  # creation time
    ticks = r.i64()
    if ticks < 0 or ticks > 3155378975999999999:
        raise FormatError("bad date")
    size = r.f32()
    if not math.isfinite(size) or size != clamp_size(size):
        raise FormatError("bad map size")
    caps = Caps.from_bytes(r.bytes(11))
    plen = r.i32()
    if plen < 0 or plen > MAX_PREVIEW_BYTES:
        raise FormatError("bad preview")
    preview = r.bytes(plen)
    if plen and not is_valid_preview(preview):
        raise FormatError("bad preview")
    return MapHeader(map_id, name, author, ticks, size, caps, preview, version)


def read_header(data: bytes) -> MapHeader:
    """Read only the uncompressed header (cheap; what map lists use)."""
    if len(data) > MAX_LOCAL_FILE_BYTES:
        raise FormatError("map file too large")
    return _read_header(Reader(data))


def read(data: bytes, max_bytes: int = MAX_LOCAL_FILE_BYTES) -> SwMap:
    """Parse and fully validate a map. Use ``max_bytes=MAX_ONLINE_FILE_BYTES`` for downloads."""
    return _read_map(data, max_bytes, legacy=False)


def read_legacy(data: bytes, max_bytes: int = MAX_LOCAL_FILE_BYTES) -> SwMap:
    """Import an early v1 map with a text GUID. Saving it writes the current layout."""
    return _read_map(data, max_bytes, legacy=True)


def _read_map(data: bytes, max_bytes: int, legacy: bool) -> SwMap:
    if len(data) > max_bytes:
        raise FormatError("map file too large")
    r = Reader(data)
    h = _read_header(r, legacy)
    blen = r.i32()
    if blen <= 0 or blen != r.remaining:
        raise FormatError("bad body length")
    body = _inflate(r.bytes(blen))
    m = SwMap(id=h.id, name=h.name, author=h.author, modified_ticks=h.modified_ticks,
              preview_jpeg=h.preview_jpeg or None)
    _read_body(Reader(body), m, h.size_meters, h.version, legacy)
    if Caps.compute(m.objects) != h.caps:
        raise FormatError("header does not match the map")
    return m


def _inflate(data: bytes) -> bytes:
    d = zlib.decompressobj(-15)
    try:
        out = d.decompress(data, _MAX_BODY + 1)
    except zlib.error as e:
        raise FormatError("bad map body: %s" % e) from None
    if len(out) > _MAX_BODY or d.unconsumed_tail:
        raise FormatError("map body too large")
    return out


def _read_body(r: Reader, m: SwMap, size_meters: float, version: int, legacy: bool) -> None:
    flags = r.u8()
    if flags & ~(7 if legacy else 15):
        raise FormatError("bad environment")
    e = Environment(water=bool(flags & 1), ice=bool(flags & 2), edge_walls=bool(flags & 4), fog=bool(flags & 8))
    e.time = r.f32()
    e.weather = r.u8()
    if legacy:
        if r.f32() != size_meters:
            raise FormatError("header does not match the map size")
    else:
        e.shadow_distance = r.u16()
        e.fog_mode = r.u8()
        e.fog_color = (r.u8(), r.u8(), r.u8())
        e.fog_distance = r.u16()
    if not FOG_LINEAR <= e.fog_mode <= FOG_EXPONENTIAL_SQUARED or not MIN_FOG <= e.fog_distance <= MAX_FOG:
        raise FormatError("bad fog")
    if not MIN_SHADOW <= e.shadow_distance <= MAX_SHADOW:
        raise FormatError("bad shadow distance")
    if not math.isfinite(e.time) or not 0.0 <= e.time <= 2.0 or e.weather >= WEATHER_COUNT:
        raise FormatError("bad environment")
    m.env = e

    t = Terrain(size_meters=size_meters)
    t.height_res = r.i32() if legacy else r.u16()
    if t.height_res not in HEIGHT_RES_OPTIONS:
        raise FormatError("bad heightmap resolution")
    t.heights = _read_predicted16(r, t.height_res)
    t.alpha_res = r.i32() if legacy else r.u16()
    if t.alpha_res not in ALPHA_RES_OPTIONS:
        raise FormatError("bad alphamap resolution")
    layers = r.u8()
    if not 1 <= layers <= MAX_LAYERS:
        raise FormatError("bad layer count")
    t.layer_ids = [r.u16() for _ in range(layers)]
    t.splat = _read_splat(r, t.alpha_res, layers)
    m.terrain = t

    count = r.leb128()
    if count > MAX_OBJECTS:
        raise FormatError("too many objects")
    half = t.world_size / 2 + 1
    letters = set()
    m.objects = []
    for _ in range(count):
        o = _read_object(r, half, version)
        if legacy:
            # Every marker used to end in two bytes, even for unused fields.
            if o.kind == CAPTURE_POINT:
                r.u8()
            elif o.kind == PLAYER_SPAWN:
                r.bytes(2)
            if o.glow:
                raise FormatError("bad object flags")
        if o.kind == CAPTURE_POINT:
            if o.letter in letters:
                raise FormatError("duplicate capture point")
            letters.add(o.letter)
        m.objects.append(o)
    if legacy and r.leb128() != 0:
        raise FormatError("unsupported embedded models")
    if r.remaining:
        raise FormatError("unexpected data after the map")
    if version != version_for(m):
        raise FormatError("bad format version")


def _read_predicted16(r: Reader, res: int) -> List[int]:
    n = res * res
    lo = r.bytes(n)
    hi = r.bytes(n)
    d = [0] * n
    for i in range(n):
        x = i % res
        if x and i >= res:
            p = d[i - 1] + d[i - res] - d[i - res - 1]
            p = 0 if p < 0 else 65535 if p > 65535 else p
        elif x:
            p = d[i - 1]
        elif i >= res:
            p = d[i - res]
        else:
            p = 0
        zz = lo[i] | (hi[i] << 8)
        s = (zz >> 1) ^ -(zz & 1)
        d[i] = (p + s) & 0xFFFF
    return d


def _read_splat(r: Reader, res: int, layers: int) -> bytearray:
    n = res * res
    splat = bytearray(n * layers)
    total = [0] * n
    cur = bytearray(n)
    for layer in range(layers - 1):
        plane = r.bytes(n)
        for i in range(n):
            x = i % res
            if x and i >= res:
                p = cur[i - 1] + cur[i - res] - cur[i - res - 1]
                p = 0 if p < 0 else 255 if p > 255 else p
            elif x:
                p = cur[i - 1]
            elif i >= res:
                p = cur[i - res]
            else:
                p = 0
            cur[i] = (plane[i] + p) & 0xFF
        for i in range(n):
            total[i] += cur[i]
            if total[i] > 255:
                raise FormatError("bad texture weights")
            splat[i * layers + layer] = cur[i]
    for i in range(n):
        splat[i * layers + layers - 1] = 255 - total[i]
    return splat


def _read_scale(r: Reader) -> float:
    s = r.f32()
    if not math.isfinite(s) or s < MIN_SCALE or s > MAX_SCALE:
        raise FormatError("bad scale")
    return s


def _read_object(r: Reader, half: float, version: int) -> MapObject:
    kind = r.u8()
    if kind > PLAYER_SPAWN:
        raise FormatError("bad object kind")
    flags = r.u8()
    prop = kind == PROP
    if (flags & ~(_PROP_FLAGS if prop else _MARKER_FLAGS)
            or (not prop and not flags & _OBJ_YAW_ONLY)
            or (flags & (_OBJ_UNIFORM | _OBJ_FREE)) == (_OBJ_UNIFORM | _OBJ_FREE)
            or (flags & (_OBJ_COLL_ON | _OBJ_COLL_OFF)) == (_OBJ_COLL_ON | _OBJ_COLL_OFF)
            or (kind == CAPTURE_POINT and flags & _OBJ_FREE)):
        raise FormatError("bad object flags")
    o = MapObject(kind=kind)
    if prop:
        pid = r.leb128()
        if pid > 0xFFFF:
            raise FormatError("bad prop id")
        o.prop_id = pid
    o.position = (r.zigzag() / _POS_QUANT, r.zigzag() / _POS_QUANT, r.zigzag() / _POS_QUANT)
    if (abs(o.position[0]) > half or abs(o.position[2]) > half
            or not MIN_OBJECT_Y <= o.position[1] <= MAX_OBJECT_Y):
        raise FormatError("object outside the map")
    if flags & _OBJ_YAW_ONLY:
        yaw = r.u16()
        if kind == CAPTURE_POINT and yaw:
            raise FormatError("bad capture point")
        o.rotation = tuple(f32(c) for c in yaw_quaternion(yaw / 65536 * 360))
    else:
        q = [f32(r.i16() / 32767) for _ in range(4)]
        acc = 0.0
        for c in q:
            acc = f32(acc + f32(c * c))
        mag = f32(math.sqrt(acc))
        if mag < 0.9 or mag > 1.1:
            raise FormatError("bad rotation")
        o.rotation = tuple(f32(c / mag) for c in q)
    if flags & _OBJ_UNIFORM:
        s = _read_scale(r)
        o.scale = (s, s, s)
    elif flags & _OBJ_FREE:
        o.scale = (_read_scale(r), _read_scale(r), _read_scale(r))
    if flags & _OBJ_COLOR:
        rgb = (r.u8(), r.u8(), r.u8())
        o.color = rgb + ((r.u8(),) if version >= VERSION_ALPHA else (255,))
    if flags & _OBJ_FLOORS:
        o.floors = r.u8()
        if not 1 <= o.floors <= MAX_FLOORS:
            raise FormatError("bad floor count")
    if prop:
        o.collision = COLLISION_ON if flags & _OBJ_COLL_ON else COLLISION_OFF if flags & _OBJ_COLL_OFF else COLLISION_DEFAULT
        o.glow = bool(flags & _OBJ_GLOW)
    if kind == SPAWN:
        team, b = r.u8(), r.u8()
        stype = b & 0x7F
        if team > 2 or stype not in (SPAWN_GROUND, SPAWN_WATER, SPAWN_AIRCRAFT):
            raise FormatError("bad spawn")
        o.team, o.spawn_type, o.reserve = team, stype, bool(b & 0x80)
    elif kind == CAPTURE_POINT:
        o.letter = r.u8()
        if o.letter >= MAX_CAPTURE_POINTS:
            raise FormatError("bad capture point")
    return o


# --------------------------------------------------------------------------- writing

def write(m: SwMap, level: int = 9) -> bytes:
    """Serialize a map, clamping values into range exactly like the game does."""
    _check_terrain(m.terrain)
    version = version_for(m)
    comp = zlib.compressobj(level, zlib.DEFLATED, -15)
    body = comp.compress(_write_body(m, version)) + comp.flush()

    w = Writer()
    w.u32(MAGIC)
    w.u16(version)
    try:
        gid = uuid.UUID(hex=m.id)
    except (ValueError, TypeError):
        gid = None
    if gid is None or len(m.id) != 32 or gid.int == 0:
        gid = uuid.uuid4()
    w.bytes(gid.bytes_le)
    for text, limit in ((m.name, MAX_NAME_LENGTH), (m.author, MAX_AUTHOR_LENGTH)):
        b = clean_text(text, limit).encode("utf-8")
        w.leb128(len(b))
        w.bytes(b)
    w.i64(max(0, m.modified_ticks))
    w.f32(m.terrain.size_meters)
    w.bytes(Caps.compute(m.objects).to_bytes())
    preview = m.preview_jpeg if m.preview_jpeg and is_valid_preview(m.preview_jpeg) else b""
    w.i32(len(preview))
    w.bytes(preview)
    w.i32(len(body))
    w.bytes(body)
    return w.getvalue()


def _check_terrain(t: Terrain) -> None:
    if t.size_meters != clamp_size(t.size_meters):
        raise ValueError("terrain size must be a multiple of 16 m within 128..8000")
    if t.height_res not in HEIGHT_RES_OPTIONS or len(t.heights) != t.height_res ** 2:
        raise ValueError("heights must be height_res^2 samples, height_res one of %s" % (HEIGHT_RES_OPTIONS,))
    if t.alpha_res not in ALPHA_RES_OPTIONS:
        raise ValueError("alpha_res must be one of %s" % (ALPHA_RES_OPTIONS,))
    if not 1 <= len(t.layer_ids) <= MAX_LAYERS:
        raise ValueError("a terrain has 1..4 layers")
    if len(t.splat) != t.alpha_res ** 2 * len(t.layer_ids):
        raise ValueError("splat must be alpha_res^2 * layers bytes")


def _clamp(v, lo, hi):
    return lo if v < lo else hi if v > hi else v


def _write_body(m: SwMap, version: int) -> bytes:
    w = Writer()
    e = m.env
    w.u8((1 if e.water else 0) | (2 if e.ice else 0) | (4 if e.edge_walls else 0) | (8 if e.fog else 0))
    w.f32(_clamp(e.time, 0.0, 2.0) if math.isfinite(e.time) else 0.85)
    w.u8(_clamp(e.weather, 0, WEATHER_COUNT - 1))
    w.u16(_round_half_even(_clamp(e.shadow_distance if math.isfinite(e.shadow_distance) else DEFAULT_SHADOW,
                                  MIN_SHADOW, MAX_SHADOW)))
    w.u8(e.fog_mode if FOG_LINEAR <= e.fog_mode <= FOG_EXPONENTIAL_SQUARED else FOG_LINEAR)
    for c in e.fog_color[:3]:
        w.u8(c)
    w.u16(_round_half_even(_clamp(e.fog_distance if math.isfinite(e.fog_distance) else DEFAULT_FOG,
                                  MIN_FOG, MAX_FOG)))

    t = m.terrain
    w.u16(t.height_res)
    _write_predicted16(w, t.heights, t.height_res)
    w.u16(t.alpha_res)
    w.u8(len(t.layer_ids))
    for lid in t.layer_ids:
        w.u16(lid)
    _write_splat(w, t)

    w.leb128(len(m.objects))
    half = t.world_size / 2
    for o in m.objects:
        _write_object(w, o, half, version)
    return w.getvalue()


def _write_predicted16(w: Writer, d: Sequence[int], res: int) -> None:
    n = res * res
    lo = bytearray(n)
    hi = bytearray(n)
    for i in range(n):
        x = i % res
        if x and i >= res:
            p = d[i - 1] + d[i - res] - d[i - res - 1]
            p = 0 if p < 0 else 65535 if p > 65535 else p
        elif x:
            p = d[i - 1]
        elif i >= res:
            p = d[i - res]
        else:
            p = 0
        s = ((d[i] - p + 32768) & 0xFFFF) - 32768
        zz = ((s << 1) ^ (s >> 15)) & 0xFFFF
        lo[i] = zz & 0xFF
        hi[i] = zz >> 8
    w.bytes(bytes(lo))
    w.bytes(bytes(hi))


def _write_splat(w: Writer, t: Terrain) -> None:
    res, layers = t.alpha_res, len(t.layer_ids)
    n = res * res
    total = [0] * n
    cur = bytearray(n)
    for layer in range(layers - 1):
        for i in range(n):
            v = min(t.splat[i * layers + layer], 255 - total[i])
            cur[i] = v
            total[i] += v
        plane = bytearray(n)
        for i in range(n):
            x = i % res
            if x and i >= res:
                p = cur[i - 1] + cur[i - res] - cur[i - res - 1]
                p = 0 if p < 0 else 255 if p > 255 else p
            elif x:
                p = cur[i - 1]
            elif i >= res:
                p = cur[i - res]
            else:
                p = 0
            plane[i] = (cur[i] - p) & 0xFF
        w.bytes(bytes(plane))


def _approx(a: float, b: float) -> bool:
    return abs(a - b) < 0.0005


def _clamp_scale(s: float) -> float:
    return _clamp(s, MIN_SCALE, MAX_SCALE) if math.isfinite(s) else 1.0


def _write_object(w: Writer, o: MapObject, half: float, version: int) -> None:
    prop = o.kind == PROP
    qx, qy, qz, qw = o.rotation
    # the game: yaw-only when the Euler x and z angles are within 0.01 degrees of 0
    yaw_only = not prop or (abs(qx) < 1e-4 and abs(qz) < 1e-4)
    flags = _OBJ_YAW_ONLY if yaw_only else 0
    s = tuple(f32(_clamp_scale(v)) for v in o.scale)
    if o.kind == CAPTURE_POINT:
        s = (s[0], s[0], s[0])
    unit = all(_approx(v, 1) for v in s)
    uniform = _approx(s[0], s[1]) and _approx(s[0], s[2])
    if not unit:
        flags |= _OBJ_UNIFORM if uniform else _OBJ_FREE
    if prop:
        if o.color is not None:
            flags |= _OBJ_COLOR
        if o.floors > 0:
            flags |= _OBJ_FLOORS
        if o.collision == COLLISION_ON:
            flags |= _OBJ_COLL_ON
        elif o.collision == COLLISION_OFF:
            flags |= _OBJ_COLL_OFF
        if o.glow:
            flags |= _OBJ_GLOW
    w.u8(o.kind)
    w.u8(flags)
    if prop:
        w.leb128(o.prop_id)
    px, py, pz = o.position
    w.zigzag(_round_half_even(f32(_clamp(px, -half, half)) * _POS_QUANT))
    w.zigzag(_round_half_even(f32(_clamp(py, MIN_OBJECT_Y, MAX_OBJECT_Y)) * _POS_QUANT))
    w.zigzag(_round_half_even(f32(_clamp(pz, -half, half)) * _POS_QUANT))
    if yaw_only:
        yaw = 0.0 if o.kind == CAPTURE_POINT else _yaw_of(o.rotation)
        w.u16(_round_half_even((yaw % 360.0) / 360.0 * 65536) & 0xFFFF)
    else:
        mag = math.sqrt(qx * qx + qy * qy + qz * qz + qw * qw) or 1.0
        for c in (qx, qy, qz, qw):
            w.i16(_round_half_even(c / mag * 32767))
    if flags & _OBJ_UNIFORM:
        w.f32(s[0])
    elif flags & _OBJ_FREE:
        for v in s:
            w.f32(v)
    if flags & _OBJ_COLOR:
        w.u8(o.color[0])
        w.u8(o.color[1])
        w.u8(o.color[2])
        if version >= VERSION_ALPHA:
            w.u8(o.color[3])
    if flags & _OBJ_FLOORS:
        w.u8(_clamp(o.floors, 1, MAX_FLOORS))
    if o.kind == SPAWN:
        w.u8(_clamp(o.team, 0, 2))
        stype = o.spawn_type if o.spawn_type in (SPAWN_WATER, SPAWN_AIRCRAFT) else SPAWN_GROUND
        w.u8(stype | (0x80 if o.reserve else 0))
    elif o.kind == CAPTURE_POINT:
        w.u8(_clamp(o.letter, 0, MAX_CAPTURE_POINTS - 1))
