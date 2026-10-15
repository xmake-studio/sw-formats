# Sandbox World file formats

Specifications of the files Sandbox World reads and writes:

| Extension | What it is | Spec |
|---|---|---|
| `.structure` | A saved building (vehicle, base, contraption) | [structure.md](structure.md) |
| `.save` | A singleplayer world: every building in it, the player, the map and rules | [save.md](save.md) |
| `.swmap` | A custom map made in the map editor: terrain, props, spawns | [swmap.md](swmap.md) |

Reference tables:

- [block-ids.md](block-ids.md): every block ID, with the per-ID facts `.structure` parsing depends on
- [map-catalog.md](map-catalog.md): map props and terrain layers referenced from `.swmap` files

These documents describe game format versions **`.structure` 0–10**, **`.swmap` 1–2** and the current `.save` layout. They were written from the game's source code and checked against more than 1,600 real files.

## Where the game keeps the files

On Windows the data folder is `%USERPROFILE%\AppData\LocalLow\XMAKE\Sandbox World\`:

- `*.structure`: buildings you saved (file name = building name)
- `*.save`: singleplayer worlds (file name = world name)
- `CustomMaps\{id}.swmap`: your custom maps, named after the map's id
- `CustomMaps\Cache\{sha256}.swmap`: maps downloaded from other players, named after the SHA-256 of the file

Other platforms use the same layout inside the game's persistent data folder.

## Conventions used in all specs

### Byte order and primitive types

Everything is **little-endian**. The type names used in the field tables:

| Name | Size | Meaning |
|---|---|---|
| `u8`, `i8` | 1 | unsigned / signed byte |
| `bool` | 1 | `0` = false, anything else = true (writers use `1`) |
| `u16`, `i16` | 2 | unsigned / signed 16-bit integer |
| `u32`, `i32` | 4 | unsigned / signed 32-bit integer |
| `i64` | 8 | signed 64-bit integer |
| `f32` | 4 | IEEE-754 single-precision float |
| `vec3` | 12 | three `f32`: x, y, z |
| `quat` | 16 | four `f32`: x, y, z, w |
| `leb128` | 1–5 | unsigned LEB128, also called a "7-bit encoded int": 7 bits per byte, least significant group first, high bit set on every byte except the last. At most 5 bytes (32 bits). |
| `zigzag` | 1–5 | signed integer as `leb128((v << 1) ^ (v >> 31))`; decode with `(u >> 1) ^ -(u & 1)` |
| `string` | 1+ | .NET `BinaryWriter.Write(string)`: a `leb128` **byte** length, then that many bytes of UTF-8 |
| `T[n]` | | `n` consecutive `T`s |

A field written "`x` → value" means the stored number is converted with that formula when read.

### Float precision

The game does all its arithmetic in 32-bit floats. When a spec gives a conversion formula such as
`i16 / mult + center`, evaluating it in single precision gives the exact value the game sees.
Doubles give a result that differs in the last bits. That only matters if you need bit-exact output; both libraries in this repository emulate single precision where it matters.

### Coordinates

Sandbox World is a Unity game, so it uses Unity's conventions:

- **Left-handed, Y up.** X is right, Y is up, Z is forward.
- **1 world unit = 0.5 m.** A standard block (metal, wood, glass) is a 1 × 1 × 1 unit cube. `.swmap` files state some sizes in meters; the field tables say which.
- **Euler angles** are in degrees, in Unity's order: a rotation `(x, y, z)` is applied as Z first, then X, then Y. As a quaternion, `q = Ry · Rx · Rz`. The game produces angles in `[0, 360)`.
- **Quaternions** are stored `x, y, z, w`.
- The water surface is at height `y = 0`.

### Block catalog

A `.structure` cannot be parsed from its bytes alone: how much data a block has depends on its block ID (see [structure.md § Block catalog](structure.md#block-catalog)). [`data/blocks.json`](../data/blocks.json) lists the needed facts for every ID in the current game. New IDs are only ever appended, and old IDs keep their meaning.

## Libraries in this repository

- [`python/`](../python): package `swformats`, pure Python, no dependencies
- [`csharp/`](../csharp): library `SWFormats`, `netstandard2.1`, no dependencies, works in Unity

Both read and write all three formats. They decode every test file to bit-identical values, and given the same input they write byte-identical `.structure` and `.save` files.
