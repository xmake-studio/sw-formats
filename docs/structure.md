# `.structure`: buildings

A `.structure` file holds one building: a set of **roots** (rigid bodies) and the **blocks** attached to them. The same encoding, called a *building record* here, is also embedded in [`.save`](save.md) files, where it holds every building of a world.

Read [the conventions](README.md#conventions-used-in-all-specs) first; types like `u16`, `vec3` and `string` are defined there.

- [File layout](#file-layout)
- [Building record](#building-record)
- [Root](#root)
- [Block](#block)
- [Paint overrides](#paint-overrides)
- [Settings](#settings)
- [Custom data trailers](#custom-data-trailers)
- [Block catalog](#block-catalog)
- [Meaning of the data](#meaning-of-the-data)
- [Version history](#version-history)
- [Lossy fields](#lossy-fields)
- [Writing files the game accepts](#writing-files-the-game-accepts)

## File layout

A `.structure` file is a single building record and nothing else: no magic number, no header, no trailing data.

Buildings that travel through the game's online services may be **gzip-compressed** (RFC 1952). Readers should check for the gzip signature `1F 8B 08` (and a length of at least 18 bytes) and decompress first. Version byte 31 (`0x1F`) is never used for this reason, so the check is unambiguous. Files the game writes to disk are not compressed.

## Building record

| Field | Type | Present when | Notes |
|---|---|---|---|
| `version` | `u8` | always | Bits 0–5 hold the version (0–10). Bit 6 (`0x40`) enables [paint overrides](#paint-overrides) for v ≥ 1. Bit 7 (`0x80`) enables high precision for v ≥ 8. |
| `colorCount` | `u8` | version > 5 and not high precision | `255` = no color table |
| `rotationCount` | `u16` | version > 5 and not high precision | `65535` = no rotation table |
| `colors` | `u16[colorCount]` | color table present | packed colors, see [Color](#color) |
| `rotations` | `u16[3 × rotationCount]` | rotation table present | quantized Euler angles (x, y, z) |
| `rootCount` | `u16` | always | |
| `roots` | `Root[rootCount]` | always | |
| `blockCount` | `u16` | always | |
| `blocks` | `Block[blockCount]` | always | |

The record must end exactly after the last block.

In the rest of this document, `v = version & 0x3F` and `hp` means the high-precision flag is set.

## Root

| Field | Type | Present when | Notes |
|---|---|---|---|
| `position` | `vec3` | always | world position of the rigid body |
| `rotation` | `vec3` | always | Euler angles, degrees |
| `boundsCenter` | `vec3` | v ≥ 1 | quantization box of this root's blocks |
| `boundsSize` | `vec3` | v ≥ 1 | |
| `lastBlockIndex` | `u16` | v ≥ 2 | index in `blocks` of this root's last block |

### Which root a block belongs to

- **v < 2**: every block stores its root index.
- **v ≥ 2**: blocks are stored grouped by root, in root order, and the reader assigns them with exactly this loop:

```
rootIndex = 0
for i in 0 .. blockCount-1:
    if rootIndex + 1 < rootCount and i > roots[rootIndex].lastBlockIndex:
        rootIndex += 1
    blocks[i].root = rootIndex
```

The index advances by at most one per block, and the last root's `lastBlockIndex` is never consulted. A root without blocks therefore only reads correctly when it comes after all non-empty roots. Writers must not put an empty root before a non-empty one.

### Quantized positions

When `v ≥ 1` and not `hp`, block positions are stored as `i16` offsets inside their root's bounds box. For each axis:

```
mult     = (1 / boundsSize) * 32767        // f32
position = stored_i16 / mult + boundsCenter
```

The resolution is `boundsSize / 32767` per axis; a root 100 units tall has a vertical step of 0.003 units.

## Block

`full` below means **`v == 0` or the block ID is not [stateless](#block-catalog)**. For stateless blocks (plain metal, wood and glass blocks and their half blocks) in `v ≥ 1`, most fields are never stored, *even when the flag byte says they exist*. Always gate on `full`, never on the flags alone.

| Field | Type | Present when | Notes |
|---|---|---|---|
| `position` | `vec3` | v == 0 or hp | world position |
| `position` | `i16[3]` | otherwise | [quantized](#quantized-positions), X may carry a [paint flag](#paint-overrides) |
| `rotation` | `vec3` | hp | Euler angles in degrees, X may carry a [paint flag](#paint-overrides) |
| `rotation` | `u8` / `u16` | rotation table present | index into `rotations`: `u8` when `rotationCount ≤ 256`, else `u16` |
| `rotation` | `u16[3]` | otherwise | quantized Euler angles |
| `id` | `u8` | always | block ID, see [block-ids.md](block-ids.md) |
| `root` | `u8` | v < 2 | root index |
| `flags` | `u8` | always | see below |
| `enableState` | `u8` | `full`, or v ≥ 3 and flag bit 7 | flag bit 6 set: the value is the byte itself (an integer state 2–255); clear: `byte / 255` |
| `name` | `string` | `full` and flag bit 0 | player-given name |
| `state` | `u8` | `full` | `min(byte / 254, 1)`: switch/slider position 0–1 |
| `joint` | `u16` | `full` and flag bit 4 clear | v ≥ 9: bits 0–14 = target block index, bit 15 = external grip. v < 9: the whole value is the target index. |
| `hasRestPose` | `bool` | `full`, flag bit 4 clear, v ≥ 10 | |
| `restPosition` | `vec3` | `hasRestPose` | |
| `restRotation` | `quat` | `hasRestPose` | |
| `wireCount` | `u16` if v == 0, else `u8` | `full` and flag bit 1 | |
| `wires` | `u16[wireCount]` | same | block indices; `65535` = a wire to a block that was not saved |
| `extraIntCount` | `u16` if v == 0, else `u8` | `full` and flag bit 5 clear | |
| `extraInts` | `i32[extraIntCount]` | same | |
| `settings` | [Settings](#settings) | `full` and flag bit 2 clear | |
| `color` | `u8[4]` | flag bit 3 clear, v == 0 | RGBA |
| `color` | `u8` | flag bit 3 clear, color table present | index into `colors` |
| `color` | `u16` | flag bit 3 clear, otherwise | packed, see [Color](#color) |
| `material` | `u8` | color present and this block has a [paint override](#paint-overrides) | metallic in bits 4–7, smoothness in bits 0–3 |

### Flags

| Bit | Meaning when set |
|---|---|
| 0 | has a name |
| 1 | has wires |
| 2 | **no** settings |
| 3 | **no** color (unpainted) |
| 4 | **no** joint |
| 5 | **no** extra ints |
| 6 | `enableState` is an integer (its value is > 1) |
| 7 | `enableState` is not zero (only written as 1 with v ≥ 3) |

### Rotation

Quantized angles convert as `angle = value / (65535 / 360)`, in degrees, with the divisor computed in `f32` (`182.041672`). Writers compute `value = trunc(angle * 182.041672)` with the angle in `[0, 360)`. The resolution is about 0.0055°.

### Color

Painted colors are stored in 16 bits with **blue in the high bits**: bits 11–15 hold blue (5 bits), 5–10 green (6 bits), 0–4 red (5 bits). This is not the usual RGB565 order, which puts red in the high bits.

Expansion to 8 bits fills each channel's missing low bits with *that channel's own low bits*:

```
r5 = c & 0x1F;  g6 = (c >> 5) & 0x3F;  b5 = c >> 11
r = (r5 << 3) | (r5 & 7)
g = (g6 << 2) | (g6 & 3)
b = (b5 << 3) | (b5 & 7)
a = 255
```

Packing: `c = ((b & 0xF8) << 8) | ((g & 0xFC) << 3) | (r >> 3)`. Version 0 stored full RGBA bytes instead.

## Paint overrides

A painted block can override either or both of its material's metallic and smoothness values. When any block does, set `0x40` in the building's version byte. With this bit clear, read positions and rotations normally and skip all material handling.

With `0x40` set, each block carries a marker in an existing field. Extract it **before** converting the transform.

| Mode | How to read the marker | How to write it |
|---|---|---|
| Quantized | Bits 15 and 14 of the signed X position offset differ. If they differ, XOR the offset with `0x4000` before dequantizing. | Clamp the quantized X offset to −16384…16383. XOR it with `0x4000` for a block with an override. |
| High precision | The sign bit of the X Euler angle is set. Clear the sign bit before using the angle. Test the raw bit because `-0.0 < 0` is false. | Wrap negative X angles into [0, 360), normalize negative zero to zero and negate X for a block with an override. A marked zero is `0x80000000`. |

For each marked, painted block, read **one extra byte** immediately after the color or its table index. Its high nibble is metallic and its low nibble is smoothness. Levels 0–14 represent `level / 14`. Level 15 keeps that channel's original material value. For example, `0x7F` sets metallic to 0.5 and keeps the original smoothness. `0x00` overrides both channels to zero.

When both channels use the material defaults, leave the block unmarked and omit the extra byte. Unpainted blocks never have a material byte. The color table still contains only RGB565 colors, so blocks with different materials can share a color index.

## Settings

The settings panel of a block. Seven lists whose meaning depends on the block type; the game matches them to the block's panel by position:

| List | Element | Game name |
|---|---|---|
| toggles | `bool` | `Ticks` (checkboxes) |
| values | `f32` | `Values` (sliders, number fields) |
| vectors | `vec3` | `Vectors` |
| block refs | list of block indices (`-1` = none) | `Fields` (block pickers) |
| dropdowns | integer | `DropFields` |
| colors | RGBA, 4 × `u8` → `byte / 255` | `Colors` |
| gradients | [Gradient](#gradient) | `Gradients` |

### Version 1 and later

| Field | Type | Present when | Notes |
|---|---|---|---|
| `toggleCount` | `u8` | always | |
| `toggles` | `bool[toggleCount]` | v < 5 | |
| `toggles` | `u8[ceil(toggleCount / 8)]` | v ≥ 5 | packed, **most significant bit first**: toggle `i` is bit `7 - i % 8` of byte `i / 8` |
| `valueCount` | `u8` | always | |
| `values` | `f32[valueCount]` | always | |
| `fieldsByte` | `u8` | always | see below |
| *vectors and block refs* | | | see below |
| `dropdownCount` | `u8` | v < 5 | |
| `dropdowns` | `i32[dropdownCount]` | v < 5 | |
| `colorCount` | `u8` | v < 5 | |
| `colors` | `u8[4 × colorCount]` | v < 5 | |
| `gradientCount` | `u8` | v < 5 | |
| `gradients` | `Gradient[gradientCount]` | v < 5 | |
| `presence` | `u8` | v ≥ 5 | bits 0–5: dropdown count; bit 6: colors follow; bit 7: gradients follow |
| `dropdowns` | `u8[presence & 0x3F]` | v ≥ 5 | |
| `colorCount`, `colors` | `u8`, `u8[4 × n]` | v ≥ 5 and bit 6 | |
| `gradientCount`, `gradients` | `u8`, `Gradient[n]` | v ≥ 5 and bit 7 | |
| *custom data trailer* | | block has one | see [Custom data trailers](#custom-data-trailers) |

**Vectors and block refs.** How `fieldsByte` is used depends on whether the block is a [custom-shape block](#block-catalog):

- **Custom-shape block.** `fieldsByte` is the vector count `n`. Then come `lo: i8` and `hi: i8`, *always*, even when `n` is 0. Then `n` vectors, each stored as `x: u16`, `y: u16`, `z: u16`, except that in v ≥ 7 the `y` of odd-indexed vectors is not stored (it is 0). Each component is `u16 / 65535 * (hi - lo) + lo`. These blocks have no block refs.
- **Any other block.** If `fieldsByte ≥ 127`, vectors are present: `refCount = fieldsByte - 127`, then `vectorCount: u8` and `vec3[vectorCount]`. Otherwise `refCount = fieldsByte` and there are no vectors. Then `refCount` block-ref lists follow, each `count: u8` and then `i32[count]` (v < 5) or `u16[count]` (v ≥ 5, where `65535` means `-1`).

**Custom-shape vectors** come in (center, size) pairs describing horizontal cross sections: vector 0 is the top center, 1 the top size (x, z), 2 the bottom center and 3 the bottom size. When it writes, the game first *folds* the y of each size into its center:

```
v[0].y += v[1].y * 0.5
v[2].y -= v[3].y * 0.5
v[1].y = v[3].y = 0
```

From version 4 on, the stored values are already folded. A reader of v0–v3 files must apply the fold after reading. A writer must apply it before quantizing, so that writer output matches the game's.

### Version 0

All counts are `u16` and every list is always present:

`toggleCount: u16`, `bool[]`, `valueCount: u16`, `f32[]`, `fieldsWord: u16` (≥ 32767 means vectors are present, followed by `u16` count and `vec3[]`; `refCount = fieldsWord - 32767`), then `refCount` lists of `u16` count + `i32[]`, `dropdownCount: u16` + `i32[]`, `colorCount: u16` + `u8[4 × n]`, `gradientCount: u16` + `Gradient[]`. Custom-shape vectors are plain `vec3` here and still need the fold.

### Gradient

| Field | Type |
|---|---|
| `colorKeyCount` | `u16` |
| `colorKeys` | `u8[4 × colorKeyCount]` (RGBA, `byte / 255`) |
| `colorTimeCount` | `u16` |
| `colorTimes` | `f32[colorTimeCount]` |
| `alphaKeyCount` | `u16` |
| `alphaKeys` | `f32[alphaKeyCount]` |
| `alphaTimeCount` | `u16` |
| `alphaTimes` | `f32[alphaTimeCount]` |

## Custom data trailers

Two block types append extra data right after their settings (in every version). The [catalog](#block-catalog) says which.

### Math block (`customData: "math"`)

| Field | Type | Notes |
|---|---|---|
| `header` | `u16` | bits 0–14: expression length `L`; bit 15: *don't clamp output* |
| `expression` | `u8[L]` | ASCII |
| `slotBlockCount`, `slotBlocks` | `u8`, `u8[n]` | see [Slot tables](#slot-tables) |
| `slotIdCount`, `slotIds` | `u8`, `u8[n]` | |

### Microcontroller (`customData: "microcontroller"`)

| Field | Type | Notes |
|---|---|---|
| `header` | `u16` | bits 0–14: source length `L`; bit 15: **not** *run every cycle* |
| `strippedSource` | `u8[L]` | UTF-8 |
| `slotBlockCount`, `slotBlocks` | `u8`, `u8[n]` | |
| `slotIdCount`, `slotIds` | `u8`, `u8[n]` | |
| `blobCount` | `u16` | |
| `blobs` | `blobCount` × (`i32` length, `u8[length]`) | |

To save space, the program's byte-array literals are stored as blobs. Every match of the regular expression `(data\s+\w+\s*=\s*)\[([^\]]*)\]` in the source is replaced by `<group 1>[@k]`, where `k` counts the literals from 0. The literal's comma-separated values (decimal, or hexadecimal with `0x`; anything that doesn't parse is skipped; each value masked to `& 0xFF`) become blob `k`. To get the program back, replace each `[@k]` with `[b0, b1, ...]`, the values in decimal joined by `", "`.

### Slot tables

These map the block's wires to its input/output slots. `slotBlocks` lists the input-wire indices, then a `255` separator, then the output-wire indices; `slotIds` holds the matching slot numbers (one per non-separator entry). An entry is only stored when a wire's index differs from its slot.

- **Inputs**: blocks wired *to* this block, numbered in the order they appear in the file.
- **Outputs**: this block's own `wires`, numbered in order.

An empty layout uses two empty arrays. Older input-only layouts have equal array lengths and no separator. When `slotBlocks` is one byte longer than `slotIds`, the extra byte is the `255` separator. A wire without an explicit entry takes its index as the slot if that slot is free.

## Block catalog

Three facts per block ID decide how a block is parsed. [`data/blocks.json`](../data/blocks.json) has them for every ID, and [block-ids.md](block-ids.md) shows them as a table.

| Fact | JSON key | Effect |
|---|---|---|
| **stateless** | `"stateless": true` | In v ≥ 1 the block never stores `name`, `state`, `joint`, `wires`, `extraInts` or `settings`; `enableState` only when flag bit 7 is set (v ≥ 3). |
| **custom shape** | `"customShape": true` | Settings vectors use the compact custom-shape encoding. |
| **custom data** | `"customData": "math"` / `"microcontroller"` | A trailer follows the settings. |

A reader that meets an ID missing from its catalog cannot continue, because it cannot know the block's length. Stop with an error rather than guess.

The catalog also lists `pivotOffset` for some IDs: the offset, in the block's own axes, that the game adds to the stored position on save and subtracts on load. Positions in the file are *not* the model's pivot for those blocks. This only matters if you render buildings or place blocks precisely: `stored = pivot + right * x + up * y + forward * z`.

## Meaning of the data

- **Roots** are rigid bodies. A car is typically one root for the chassis plus one per wheel or turret. A root's `position` and `rotation` are its world transform.
- **Block positions and rotations are world-space**, not relative to the root. In `.structure` files the whole building is centered first: the game subtracts the average of the root positions before saving. In `.save` files, coordinates are true world coordinates.
- A **joint** block (bearing, absorber, ...) `joint.target` is the index of the block it holds. Normally that block sits on the joint's own rotor root. With the *external grip* bit (v ≥ 9) the joint holds a block of some other, existing root, and the rest pose (v ≥ 10) is that block's pose in the joint block's local space when the joint was attached, which the game uses to rebuild the joint without drift.
- **Wires** are logic connections from this block's output to the listed blocks.
- **Block refs** in settings point at blocks by index too.
- **state** is the player-facing position of switches, buttons and sliders (0–1). **enableState** is the block's current enable state as logic sees it; it can be an integer for blocks with more than two states.
- **extraInts** are empty in files. In multiplayer snapshots they carry network block ids.
- **color** is absent on unpainted blocks.

Block indices (in `joint`, `wires`, block refs and slot tables) are positions in the `blocks` array of the same record.

## Version history

The game reads every version. New buildings use version 10. The first byte of a `.structure` is `0x0A` or `0x4A` with paint overrides. Inside a `.save` the corresponding high-precision bytes are `0x8A` and `0xCA`.

| Version | Change |
|---|---|
| 0 | Raw `f32` positions, `u8` root index per block, `u16` list lengths, RGBA colors |
| 1 | Positions quantized to `i16` inside per-root bounds; `u8` list lengths; packed 16-bit colors |
| 2 | Root index no longer stored per block; roots carry `lastBlockIndex` |
| 3 | Flag bit 7: `enableState` stored for stateless blocks when non-zero |
| 4 | Custom-shape vectors stored already folded |
| 5 | Toggles packed into bits; block refs as `u16`; dropdown/color/gradient presence byte |
| 6 | Color and rotation lookup tables |
| 7 | Custom-shape vectors at odd indices drop their `y` |
| 8 | High-precision mode (`0x80` flag): raw `f32` positions and rotations, no tables |
| 9 | Joint target bit 15: external grip |
| 10 | Joint rest pose |

Known quirk: some `.save` files written by a development build in mid-2025 contain a high-precision building whose version byte is `8` without the `0x80` flag. Parsed as low precision they fail. Both libraries retry them as high precision when they come from a `.save`.

## Lossy fields

Several fields are quantized, so values read from a file and written back can move by one step. The game behaves the same way when it re-saves a building.

| Field | Step |
|---|---|
| positions (v ≥ 1, not hp) | `boundsSize / 32767` per axis, truncated |
| rotations (not hp) | 360 / 65535 ≈ 0.0055°, truncated |
| custom-shape vectors | `(hi - lo) / 65535`, truncated |
| paint colors (v ≥ 1) | 5/6/5 bits per channel |
| `state`, `enableState`, settings colors | 1/254, 1/255, 1/255 |

High-precision buildings (inside `.save` files) store positions and rotations exactly.

## Writing files the game accepts

- Use version 10 unless you need older game builds to read the file. Paint overrides require at least v1, external grips v9 and joint rest poses v10. Builds predating material overrides cannot read the `0x40` flag. Clear both channels on every block to target those builds.
- Group blocks by root in ascending root order and set each `lastBlockIndex` to its root's last block. Don't leave an empty root before a non-empty one.
- **Bounds**: start from a box centered on the root's `position` with size `(1, 1, 1)` and grow it to include every block position of that root, the way Unity's `Bounds.Encapsulate` does: `min/max` per axis, then `extents = (max - min) * 0.5` and `center = min + extents`. Then quantize with `trunc((p - center) * mult)`. Any box containing all the root's blocks reads back correctly; this procedure just matches the game byte for byte.
- **Lookup tables** are optional (`255` / `65535` = none); the reader accepts either. The game uses a color table when `paintedBlocks / distinctColors > 2` and there are fewer than 255 distinct colors. It uses a rotation table when `blocks / distinctRotations` exceeds 1.2 (if there are at most 256 distinct rotations) or 1.5 (otherwise), and there are fewer than 65535 distinct rotations. Table entries are in order of first use.
- At most 65535 roots and 65535 blocks. Per block: at most 255 wires and 255 extra ints. Per settings list: at most 255 entries, at most 126 block-ref lists and 63 dropdowns (v ≥ 5). Custom-shape vectors must lie within −128…127.
- Don't write empty names; the game never does (it writes a name only when it is non-empty).
- Names, settings and wires of stateless blocks are silently dropped.

Both libraries implement all of the above.
