# Game data

Static facts about the game that the file formats refer to by id. Human-readable versions: [docs/block-ids.md](../docs/block-ids.md) and [docs/map-catalog.md](../docs/map-catalog.md).

## blocks.json

One entry per block ID (the `id` byte in `.structure` files and the hotbar of `.save` files):

| Key | Type | Meaning |
|---|---|---|
| `id` | int | block ID, 0–255 |
| `name` | string | English name |
| `internalName` | string | the game's internal (prefab) name |
| `kind` | string | `block` (building material), `part` (functional part), `tool` (hand-held tool) |
| `stateless` | bool, default false | the block never stores name, state, joint, wires or settings ([details](../docs/structure.md#block-catalog)) |
| `customShape` | bool, default false | settings vectors use the custom-shape encoding |
| `customData` | string, default `none` | trailer after the settings: `math` or `microcontroller` |
| `pivotOffset` | [x, y, z], default 0 | offset the game adds to the position on save, in the block's own axes |

`stateless`, `customShape` and `customData` are **required to parse** `.structure` files.

## map-props.json

One entry per placeable map prop (`propId` in `.swmap` files): `id`, `name`, `category`, the editor flags (`hidden`, `allowFreeScale`, `hasFloors` + `defaultFloors`, `colorable`, `glowable`, `transparent`, `hiddenInGame`, `destroyable`), and the prop's local bounding box at scale 1 (`boundsCenter`, `boundsSize`, world units).

## map-layers.json

Terrain layers (`layerIds` in `.swmap` files) with `id`, `name` and `grass` (grass grows on it), plus `defaultLayers` (the layers of a new map) and `edgeWallPropId` (the prop edge walls are built from).

After editing any of these files run `python tools/sync_data.py`.
