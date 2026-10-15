"""Static game data the formats depend on (block IDs, map props, terrain layers).

The ``.structure`` format cannot be parsed without knowing three things about
every block ID (see ``docs/structure.md``). Those facts ship with this package
in ``swformats/data/blocks.json``; pass your own :class:`BlockCatalog` if you
target a different game version.
"""

from __future__ import annotations

import json
from dataclasses import dataclass, field
from typing import Dict, List, Optional, Sequence, Tuple

try:
    from importlib.resources import files as _files
except ImportError:  # Python < 3.9
    _files = None

CUSTOM_DATA_NONE = "none"
CUSTOM_DATA_MATH = "math"
CUSTOM_DATA_MICROCONTROLLER = "microcontroller"


def _load_json(name: str):
    if _files is not None:
        return json.loads(_files("swformats").joinpath("data", name).read_text(encoding="utf-8"))
    import os
    with open(os.path.join(os.path.dirname(__file__), "data", name), encoding="utf-8") as f:
        return json.load(f)


@dataclass(frozen=True)
class BlockInfo:
    id: int
    name: str
    internal_name: str = ""
    kind: str = "block"                 # "block", "part" or "tool"
    stateless: bool = False             # never stores name/state/joint/wires/settings
    custom_shape: bool = False          # settings vectors use the compact custom-shape encoding
    custom_data: str = CUSTOM_DATA_NONE  # trailer after the settings: "none", "math", "microcontroller"
    pivot_offset: Tuple[float, float, float] = (0.0, 0.0, 0.0)


class BlockCatalog:
    """Per-block-ID facts. ``catalog[id]`` returns a :class:`BlockInfo`."""

    def __init__(self, blocks: Sequence[BlockInfo]):
        self._by_id: Dict[int, BlockInfo] = {b.id: b for b in blocks}

    @classmethod
    def default(cls) -> "BlockCatalog":
        global _DEFAULT
        if _DEFAULT is None:
            _DEFAULT = cls.from_json(_load_json("blocks.json"))
        return _DEFAULT

    @classmethod
    def from_json(cls, entries: List[dict]) -> "BlockCatalog":
        return cls([
            BlockInfo(
                id=e["id"],
                name=e.get("name", ""),
                internal_name=e.get("internalName", ""),
                kind=e.get("kind", "block"),
                stateless=e.get("stateless", False),
                custom_shape=e.get("customShape", False),
                custom_data=e.get("customData", CUSTOM_DATA_NONE),
                pivot_offset=tuple(e.get("pivotOffset", (0.0, 0.0, 0.0))),
            )
            for e in entries
        ])

    def __contains__(self, block_id: int) -> bool:
        return block_id in self._by_id

    def __getitem__(self, block_id: int) -> BlockInfo:
        try:
            return self._by_id[block_id]
        except KeyError:
            raise KeyError("unknown block id %d (is the catalog older than the file?)" % block_id) from None

    def get(self, block_id: int) -> Optional[BlockInfo]:
        return self._by_id.get(block_id)

    def __iter__(self):
        return iter(sorted(self._by_id.values(), key=lambda b: b.id))

    def __len__(self):
        return len(self._by_id)


_DEFAULT: Optional[BlockCatalog] = None


@dataclass(frozen=True)
class PropInfo:
    id: int
    name: str
    category: str
    hidden: bool = False
    allow_free_scale: bool = False
    has_floors: bool = False
    default_floors: int = 0
    colorable: bool = True
    glowable: bool = False
    transparent: bool = False
    hidden_in_game: bool = False
    destroyable: bool = False
    bounds_center: Tuple[float, float, float] = (0.0, 0.0, 0.0)
    bounds_size: Tuple[float, float, float] = (0.0, 0.0, 0.0)


@dataclass(frozen=True)
class LayerInfo:
    id: int
    name: str
    grass: bool = False
    hidden: bool = False


@dataclass
class MapCatalog:
    props: Dict[int, PropInfo] = field(default_factory=dict)
    layers: Dict[int, LayerInfo] = field(default_factory=dict)
    default_layers: Tuple[int, ...] = ()
    edge_wall_prop_id: int = 0

    @classmethod
    def default(cls) -> "MapCatalog":
        global _DEFAULT_MAP
        if _DEFAULT_MAP is None:
            props = {}
            for e in _load_json("map-props.json"):
                props[e["id"]] = PropInfo(
                    id=e["id"], name=e["name"], category=e["category"],
                    hidden=e.get("hidden", False), allow_free_scale=e.get("allowFreeScale", False),
                    has_floors=e.get("hasFloors", False), default_floors=e.get("defaultFloors", 0),
                    colorable=e.get("colorable", True), glowable=e.get("glowable", False),
                    transparent=e.get("transparent", False), hidden_in_game=e.get("hiddenInGame", False),
                    destroyable=e.get("destroyable", False),
                    bounds_center=tuple(e.get("boundsCenter", (0, 0, 0))),
                    bounds_size=tuple(e.get("boundsSize", (0, 0, 0))),
                )
            lj = _load_json("map-layers.json")
            layers = {e["id"]: LayerInfo(e["id"], e["name"], e.get("grass", False), e.get("hidden", False))
                      for e in lj["layers"]}
            _DEFAULT_MAP = cls(props, layers, tuple(lj["defaultLayers"]), lj["edgeWallPropId"])
        return _DEFAULT_MAP


_DEFAULT_MAP: Optional[MapCatalog] = None
