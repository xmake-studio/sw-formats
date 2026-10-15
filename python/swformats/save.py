"""Read and write Sandbox World ``.save`` files (singleplayer worlds).

A ``.save`` file is a .NET BinaryFormatter (MS-NRBF) stream of the game's
``LevelSavingManager+SaveData`` class. Its ``building`` field holds every root
and block of the world in the ``.structure`` encoding. See ``docs/save.md``.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from typing import Any, List, Optional

from . import nrbf, structure
from ._binary import FormatError
from .catalog import BlockCatalog
from .structure import Structure, Vec3

#: Assembly that defines the game's classes; current builds write this exact string.
ASSEMBLY = "Assembly-CSharp, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null"
EXTENSION = ".save"
HOTBAR_SLOTS = 25

_P = "LevelSavingManager+"


@dataclass
class Player:
    position: Vec3 = (0.0, 5.0, 0.0)
    rotation: Vec3 = (0.0, 0.0, 0.0)          # body Euler angles (only y is used)
    camera_rotation: Vec3 = (0.0, 0.0, 0.0)   # camera pitch in x
    hotbar: Optional[List[int]] = None        # block id per slot (game: Inventory)
    selected_slot: int = 0
    extra_ints: Optional[List[int]] = None    # game: AdditionalInts (unused, kept for round-trips)
    extra_strings: Optional[List[Optional[str]]] = None


@dataclass
class WorldSettings:
    """The world's map and rules (game: ``LevelSettings``)."""
    color_map_id: int = 0                     # game: TextureMapID, terrain coloring of a heightmap world
    height_map_id: int = 0                    # game: _heightMapID; < 0: multiplayer map -(id + 1)
    height_map_name: Optional[str] = None     # game: TextureName; resolves height_map_id by name
    disable_destruction: bool = True
    day_night_cycle: bool = False             # game: ChangeTime
    time: float = -1.15                       # game: TimeF2; sun position minus 2 (0 = default)
    min_height: float = -4.9                  # heightmap range, multiplied by part_scale
    max_height: float = 30.1
    part_scale: float = 10.0                  # world units per heightmap pixel
    height_map_hash: Optional[str] = None     # game: TextureMapHashCode
    vegetation: bool = True
    damage_display: bool = True
    weather: int = 1                          # 0 clear, 1 sunny, 2 cloudy, 3 rain, 4 snow, 5 storm
    custom_map_id: Optional[str] = None       # 32-hex id of the .swmap the world is played on

    @property
    def sun_time(self) -> float:
        """Sun position on the 0..2 scale (1 = noon), as ``.swmap`` files store it."""
        return self.time + 2


@dataclass
class SaveFile:
    player: Player = field(default_factory=Player)
    world: Optional[Structure] = field(default_factory=Structure)
    settings: Optional[WorldSettings] = field(default_factory=WorldSettings)
    #: Pre-"building" saves stored roots/blocks as BinaryFormatter objects; kept raw.
    legacy_roots: Any = None
    legacy_blocks: Any = None
    #: Fields the file had beyond the ones this library knows about (raw NRBF values).
    unknown_fields: dict = field(default_factory=dict)

    @classmethod
    def load(cls, path, catalog: Optional[BlockCatalog] = None) -> "SaveFile":
        with open(path, "rb") as f:
            return read(f.read(), catalog)

    def save(self, path, **kwargs) -> None:
        with open(path, "wb") as f:
            f.write(write(self, **kwargs))

    def to_bytes(self, **kwargs) -> bytes:
        return write(self, **kwargs)


# --------------------------------------------------------------------------- reading

def _vec(o) -> Vec3:
    if o is None:
        return (0.0, 0.0, 0.0)
    return (o.get("x", 0.0), o.get("y", 0.0), o.get("z", 0.0))


def _items(a):
    if a is None:
        return None
    if isinstance(a, nrbf.PrimitiveArray):
        return list(a.items)
    return list(a)


_KNOWN = {"_Player", "building", "Roots", "Blocks", "freezedRoots", "Settings"}


def read(data: bytes, catalog: Optional[BlockCatalog] = None) -> SaveFile:
    root = nrbf.read(data)
    if not isinstance(root, nrbf.NrbfObject) or root.class_name != _P + "SaveData":
        raise FormatError("not a Sandbox World save (root object is %r)" % getattr(root, "class_name", root))

    s = SaveFile(world=None, settings=None)
    p = root.get("_Player")
    if p is not None:
        s.player = Player(
            position=_vec(p.get("Position")),
            rotation=_vec(p.get("GlobalRotation")),
            camera_rotation=_vec(p.get("GlobalRotationCamera")),
            hotbar=_items(p.get("Inventory")),
            selected_slot=p.get("SelectedSlot", 0),
            extra_ints=_items(p.get("AdditionalInts")),
            extra_strings=_items(p.get("AdditionalStrings")),
        )

    b = root.get("building")
    if b is not None and len(b.items):
        s.world = _read_building(bytes(b.items), catalog)
        frozen = _items(root.get("freezedRoots"))
        if frozen is not None and len(frozen) == len(s.world.roots):
            for r, f in zip(s.world.roots, frozen):
                r.frozen = bool(f)

    st = root.get("Settings")
    if st is not None:
        d = WorldSettings()
        s.settings = WorldSettings(
            color_map_id=st.get("TextureMapID", d.color_map_id),
            height_map_id=st.get("_heightMapID", d.height_map_id),
            height_map_name=st.get("TextureName"),
            disable_destruction=st.get("DisableDestruction", d.disable_destruction),
            day_night_cycle=st.get("ChangeTime", d.day_night_cycle),
            time=st.get("TimeF2", d.time),
            min_height=st.get("MinHeight", d.min_height),
            max_height=st.get("MaxHeight", d.max_height),
            part_scale=st.get("PartScale", d.part_scale),
            height_map_hash=st.get("TextureMapHashCode"),
            vegetation=st.get("EnableVegetation", d.vegetation),
            # fields added in later game versions: absent in older files
            damage_display=st.get("EnableDamageDisplay", False),
            weather=st.get("WeatherType", d.weather),
            custom_map_id=st.get("CustomMapId"),
        )

    s.legacy_roots = root.get("Roots")
    s.legacy_blocks = root.get("Blocks")
    s.unknown_fields = {k: v for k, v in root.fields.items() if k not in _KNOWN}
    return s


def _read_building(data: bytes, catalog: Optional[BlockCatalog]) -> Structure:
    try:
        return structure.read(data, catalog)
    except FormatError:
        # A development build in mid-2025 wrote high-precision buildings without
        # the 0x80 flag on the version byte (always version 8). Retry that way.
        if data[:1] == b"\x08":
            return structure.read(b"\x88" + data[1:], catalog)
        raise


# --------------------------------------------------------------------------- writing

def _classes(assembly: str):
    vec = nrbf.Class(_P + "SerializableVector3", assembly, [
        ("x", nrbf.prim(nrbf.PT_SINGLE)), ("y", nrbf.prim(nrbf.PT_SINGLE)), ("z", nrbf.prim(nrbf.PT_SINGLE))])
    player = nrbf.Class(_P + "Player", assembly, [
        ("Position", nrbf.class_type(vec.name)),
        ("GlobalRotation", nrbf.class_type(vec.name)),
        ("GlobalRotationCamera", nrbf.class_type(vec.name)),
        ("Inventory", nrbf.prim_array(nrbf.PT_INT32)),
        ("SelectedSlot", nrbf.prim(nrbf.PT_INT32)),
        ("AdditionalInts", nrbf.prim_array(nrbf.PT_INT32)),
        ("AdditionalStrings", nrbf.string_array()),
    ])
    settings = nrbf.Class(_P + "LevelSettings", assembly, [
        ("TextureMapID", nrbf.prim(nrbf.PT_INT32)),
        ("_heightMapID", nrbf.prim(nrbf.PT_INT32)),
        ("TextureName", nrbf.string_type()),
        ("DisableDestruction", nrbf.prim(nrbf.PT_BOOLEAN)),
        ("ChangeTime", nrbf.prim(nrbf.PT_BOOLEAN)),
        ("TimeF2", nrbf.prim(nrbf.PT_SINGLE)),
        ("MinHeight", nrbf.prim(nrbf.PT_SINGLE)),
        ("MaxHeight", nrbf.prim(nrbf.PT_SINGLE)),
        ("PartScale", nrbf.prim(nrbf.PT_SINGLE)),
        ("TextureMapHashCode", nrbf.string_type()),
        ("EnableVegetation", nrbf.prim(nrbf.PT_BOOLEAN)),
        ("EnableDamageDisplay", nrbf.prim(nrbf.PT_BOOLEAN)),
        ("WeatherType", nrbf.prim(nrbf.PT_BYTE)),
        ("CustomMapId", nrbf.string_type()),
    ])
    save = nrbf.Class(_P + "SaveData", assembly, [
        ("_Player", nrbf.class_type(player.name)),
        ("building", nrbf.prim_array(nrbf.PT_BYTE)),
        ("Roots", nrbf.class_array_type(_P + "Root")),
        ("Blocks", nrbf.class_array_type(_P + "Block")),
        ("freezedRoots", nrbf.prim_array(nrbf.PT_BOOLEAN)),
        ("Settings", nrbf.class_type(settings.name)),
    ])
    return vec, player, settings, save


def write(s: SaveFile, assembly: str = ASSEMBLY, catalog: Optional[BlockCatalog] = None,
          building_version: int = structure.LATEST_VERSION) -> bytes:
    """Serialize a world like the current game: the building in high precision,
    ``Roots``/``Blocks`` null, one ``freezedRoots`` flag per root."""
    if s.legacy_roots is not None or s.legacy_blocks is not None:
        raise ValueError("legacy saves (roots/blocks as objects) cannot be re-written; "
                         "set legacy_roots/legacy_blocks to None to drop them")
    vec, player_cls, settings_cls, save_cls = _classes(assembly)

    def v3(v):
        return nrbf.Instance(vec, {"x": v[0], "y": v[1], "z": v[2]})

    def ints(a):
        return None if a is None else nrbf.PrimitiveArray(nrbf.PT_INT32, list(a))

    p = s.player or Player()
    player = nrbf.Instance(player_cls, {
        "Position": v3(p.position),
        "GlobalRotation": v3(p.rotation),
        "GlobalRotationCamera": v3(p.camera_rotation),
        "Inventory": ints(p.hotbar if p.hotbar is not None else [0] * HOTBAR_SLOTS),
        "SelectedSlot": p.selected_slot,
        "AdditionalInts": ints(p.extra_ints),
        "AdditionalStrings": None if p.extra_strings is None else nrbf.StringArray(list(p.extra_strings)),
    })

    world = s.world if s.world is not None else Structure()
    building = structure.write(world, version=building_version, high_precision=building_version >= 8,
                               catalog=catalog)

    settings = None
    if s.settings is not None:
        st = s.settings
        settings = nrbf.Instance(settings_cls, {
            "TextureMapID": st.color_map_id, "_heightMapID": st.height_map_id,
            "TextureName": st.height_map_name, "DisableDestruction": st.disable_destruction,
            "ChangeTime": st.day_night_cycle, "TimeF2": st.time, "MinHeight": st.min_height,
            "MaxHeight": st.max_height, "PartScale": st.part_scale,
            "TextureMapHashCode": st.height_map_hash, "EnableVegetation": st.vegetation,
            "EnableDamageDisplay": st.damage_display, "WeatherType": st.weather,
            "CustomMapId": st.custom_map_id,
        })

    root = nrbf.Instance(save_cls, {
        "_Player": player,
        "building": nrbf.PrimitiveArray(nrbf.PT_BYTE, building),
        "Roots": None,
        "Blocks": None,
        "freezedRoots": nrbf.PrimitiveArray(nrbf.PT_BOOLEAN, [r.frozen for r in world.roots]),
        "Settings": settings,
    })
    return nrbf.write(root)
