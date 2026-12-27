# `.swmap`: custom maps

A `.swmap` file is a custom map from the in-game map editor: terrain heights and paint, environment settings, placed props, vehicle spawns, capture points and player spawns. The file is self-contained and is the unit of sharing: online, a map is identified by the **SHA-256 of its bytes**.

The game reads `.swmap` files **strictly**. A file must be exactly what the game would write for some valid map. Unknown flags, out-of-range values, a header that disagrees with the body, a preview that isn't a plain baseline JPEG and trailing bytes are all rejected. Every rule is listed in this document.

Read [the conventions](README.md#conventions-used-in-all-specs) first.

- [File layout](#file-layout)
- [Header](#header)
- [Early v1 maps](#early-v1-maps)
- [Body](#body)
- [Terrain encoding](#terrain-encoding)
- [Objects](#objects)
- [Validation rules](#validation-rules)
- [Limits and defaults](#limits-and-defaults)

## File layout

```
header        uncompressed: magic, version, id, name, author, date, size, caps, preview
bodyLength    i32
body          raw Deflate (RFC 1951, no zlib or gzip header), exactly bodyLength bytes, then end of file
```

The header is uncompressed so map lists can show the name, preview and supported game modes without decompressing anything.

## Header

| Field | Type | Notes |
|---|---|---|
| `magic` | `u32` | `0x504D5753`: the bytes `53 57 4D 50`, ASCII `SWMP` |
| `version` | `u16` | `1`, or `2` if and only if some prop has a color with alpha < 255 (see [Versions](#versions)) |
| `id` | `u8[16]` | a GUID, not all zeros. Stored in .NET `Guid.ToByteArray()` order (see below). |
| `name` | `leb128` length + UTF-8 | at most 48 UTF-16 code units, [clean](#text) |
| `author` | `leb128` length + UTF-8 | at most 32 UTF-16 code units, [clean](#text) |
| `modified` | `i64` | .NET ticks: 100 ns intervals since 0001-01-01 00:00 UTC; `0` ≤ value ≤ `3155378975999999999` |
| `sizeMeters` | `f32` | terrain side length in **meters**: a multiple of 16 in 128–8000 |
| `caps` | `u8[11]` | game-mode summary, see below |
| `previewLength` | `i32` | `0` (no preview) to 262144 |
| `preview` | `u8[previewLength]` | baseline JPEG, see [Preview](#preview) |
| `bodyLength` | `i32` | > 0, and exactly the number of bytes left in the file |

### Id

The id is usually shown as 32 lowercase hex characters (.NET format `"N"`). The 16 stored bytes are the GUID's fields with the first three in little-endian order:

```
text  00112233-4455-6677-8899-aabbccddeeff
bytes 33 22 11 00  55 44  77 66  88 99 aa bb cc dd ee ff
```

Python: `uuid.UUID(bytes_le=raw).hex`. C#: `new Guid(raw).ToString("N")`. Your own maps are stored as `CustomMaps/{id}.swmap`.

### Caps

A summary computed from the objects. The reader recomputes it from the body and rejects the file on any mismatch.

| Byte | Meaning |
|---|---|
| 0–8 | vehicle spawn counts, index `team * 3 + type`: team 0 deathmatch, 1 red, 2 blue; type 0 ground, 1 water, 2 aircraft |
| 9 | capture point count |
| 10 | player (on-foot) spawn count |

Each count saturates at 255.

### Text

Names and authors must already be *clean*, meaning that cleaning them again doesn't change them. Writers clean before writing. Cleaning works on UTF-16 code units:

1. Remove `U+0000`–`U+001F`, `U+007F`–`U+009F`, `U+200B`–`U+200F`, `U+2028`–`U+202E`, `U+2060`–`U+206F`, `U+FEFF` and `U+FFFD`.
2. Replace `<` with `‹` (`U+2039`) and `>` with `›` (`U+203A`).
3. Trim white space at both ends (.NET `String.Trim`: Unicode categories Zs, Zl, Zp plus `\t \n \v \f \r U+0085 U+00A0`).
4. If longer than the limit, cut to the limit and trim the end again.
5. If the last code unit is a high surrogate, drop it.

The stored byte length may not exceed 4 × the limit. The bytes must be valid UTF-8.

### Preview

Either absent, or a baseline JPEG of at most 1024 × 1024 pixels in exactly the shape Unity's `Texture2D.EncodeToJPG` writes:

- starts with `FF D8`;
- then only these segments, each `FF xx` + big-endian `u16` length (≥ 2, within the file): `E0` (APP0), `DB` (DQT), `C4` (DHT), `DD` (DRI), and exactly one `C0` (SOF0, length ≥ 8, width and height 1–1024) before the scan;
- then `DA` (SOS), whose entropy-coded data may only contain `FF 00` and restart markers `FF D0`–`FF D7`;
- and `FF D9` (EOI) as the **last two bytes** of the preview.

Progressive JPEGs, EXIF or comment segments, PNG and anything appended are rejected.

## Early v1 maps

An early editor build also used version 1, with a different layout. Its header starts with `SWMP`, `01 00`, then `20` and 32 ASCII hex digits for the map ID. The current game expects a 16-byte GUID. To convert an early map, use `swmap.read_legacy(data)` in Python or `SwMap.ReadLegacy(data)` in C#, then save the returned map to a new file. The regular readers keep the current game's validation rules.

The importer handles these differences from current v1 files.

- After the text ID come the name, author (up to 64 UTF-16 units), author UID (up to 128), creation ticks and modification ticks. The current layout omits the UID and creation time and limits the author to 32 units on write.
- After weather, the body repeats the header's `sizeMeters` as an `f32`. Fog and shadow settings take their defaults. Both terrain resolutions are `i32`.
- Props have no glow flag. Every marker ends with two bytes. Capture points use the first for the letter, and player spawns ignore both.
- A final `leb128` model count must be zero.

The importer checks the same bounds, preview, text cleanliness and game-mode counts as the current reader. See [legacy-flat.swmap](../samples/legacy-flat.swmap) for a minimal example.

## Body

After inflating, the body is:

| Field | Type | Notes |
|---|---|---|
| `envFlags` | `u8` | bit 0 water, bit 1 ice, bit 2 edge walls (invisible walls at the terrain edge; without them players get a "return to the battlefield" timer), bit 3 fog. Other bits must be 0. |
| `time` | `f32` | sun position 0–2, 1 = noon |
| `weather` | `u8` | 0 clear, 1 sunny, 2 cloudy, 3 rain |
| `shadowDistance` | `u16` | world units, 100–4000 |
| `fogMode` | `u8` | 1 linear, 2 exponential, 3 exponential squared (Unity `FogMode`) |
| `fogColor` | `u8[3]` | RGB |
| `fogDistance` | `u16` | world units, 50–20000: where linear fog becomes opaque / exponential fog reaches about 90 % |
| `heightRes` | `u16` | 129, 257, 513, 1025 or 2049 |
| `heights` | `u8[2 × heightRes²]` | [predicted planes](#heights) |
| `alphaRes` | `u16` | 128, 256, 512 or 1024 |
| `layerCount` | `u8` | 1–4 |
| `layerIds` | `u16[layerCount]` | terrain layers, see [map-catalog.md](map-catalog.md#terrain-layers) |
| `splat` | `u8[(layerCount - 1) × alphaRes²]` | [predicted planes](#paint-weights) |
| `objectCount` | `leb128` | at most 20000 |
| `objects` | `Object[objectCount]` | see [Objects](#objects) |

The body must end exactly after the last object, and the inflated body may not exceed 12,502,570 bytes (`16 + 2049² × 2 + 16 + 1024² × 3 + 8 + 20000 × 48`).

### Terrain geometry

The terrain is a square of `sizeMeters` (`2 × sizeMeters` world units) centered on the origin, spanning x and z from `-size/2` to `+size/2` world units. Heights are 16-bit samples over the fixed range **−200 to +800 world units**:

```
units  = -200 + sample / 65535 * 1000
sample = clamp(round((units + 200) / 1000 * 65535), 0, 65535)      // round half to even
```

Water is at 0. A new map starts flat at 4 units (2 m) above the water.

Samples are row-major: `index = z * heightRes + x`, with `x` growing towards +X and `z` towards +Z. Paint texels use the same layout with `alphaRes`.

## Terrain encoding

Both grids are stored as **prediction residuals**, which turns smooth terrain into long runs of small values that Deflate compresses well. Each value is predicted from its already-decoded neighbors:

```
predict(d, x, z):
    if x > 0 and z > 0:  return clamp(d[x-1, z] + d[x, z-1] - d[x-1, z-1], 0, MAX)
    if x > 0:            return d[x-1, z]
    if z > 0:            return d[x, z-1]
    return 0
```

`MAX` is 65535 for heights and 255 for paint. Values are processed in index order (`z` outer, `x` inner).

### Heights

The residual `d - predict` is taken modulo 2¹⁶ as a signed 16-bit number `s`, zigzag-encoded to `zz = (s << 1) ^ (s >> 15)` (16 bits), and split into two planes: all low bytes first (`heightRes²` bytes), then all high bytes.

```
decode:  zz = lo[i] | hi[i] << 8
         s  = (zz >> 1) ^ -(zz & 1)
         d[i] = (predict + s) mod 65536
```

### Paint weights

Every texel has one weight (0–255) per layer, and the weights of a texel **sum to 255**. Only the first `layerCount - 1` layers are stored, as one plane each; the last layer is `255 - sum(others)`.

Each plane stores `(w - predict) mod 256` per texel, predicted within that plane. The reader rejects a texel whose stored weights add up to more than 255. A writer therefore caps each stored weight at `255 - (sum of the texel's earlier layers)`.

In memory the libraries keep weights interleaved: `splat[(z * alphaRes + x) * layerCount + layer]`.

## Objects

Everything placed on the map is an object:

| Kind | Value | What |
|---|---|---|
| Prop | 0 | an item from the [prop catalog](map-catalog.md#props) |
| Spawn | 1 | a vehicle spawn point |
| CapturePoint | 2 | a capture point (A–D) |
| PlayerSpawn | 3 | an on-foot player spawn |

| Field | Type | Present when | Notes |
|---|---|---|---|
| `kind` | `u8` | always | 0–3 |
| `flags` | `u8` | always | see below |
| `propId` | `leb128` | prop | ≤ 65535 |
| `x`, `y`, `z` | `zigzag` × 3 | always | position × 64, rounded (1/64 unit steps). \|x\| and \|z\| at most half the terrain's world size plus 1; −1000 ≤ y ≤ 4000. |
| `yaw` | `u16` | flag bit 0 | heading: `degrees = value / 65536 * 360`; must be 0 for capture points |
| `rotation` | `i16[4]` | flag bit 0 clear | quaternion x, y, z, w, each × 32767. The reader divides by 32767, requires a length between 0.9 and 1.1, and normalizes. |
| `scale` | `f32` | flag bit 1 | uniform scale |
| `scale` | `f32[3]` | flag bit 2 | per-axis scale |
| `color` | `u8[3]` | flag bit 3, version 1 | RGB (alpha 255) |
| `color` | `u8[4]` | flag bit 3, version 2 | RGBA |
| `floors` | `u8` | flag bit 4 | 1–40 |
| `team` | `u8` | spawn | 0 deathmatch, 1 red, 2 blue |
| `spawnType` | `u8` | spawn | bits 0–6: 1 ground, 2 water, 4 aircraft (exactly one); bit 7: reserve spawn |
| `letter` | `u8` | capture point | 0–3 = A–D; each letter at most once per map |

Scales must be finite and within 0.05–5000. A capture point's scale is its radius (uniform only).

### Object flags

| Bit | Name | Allowed on | Meaning |
|---|---|---|---|
| 0 | yaw only | all; **required** on spawns, capture points, player spawns | rotation is a heading (`yaw` field) instead of a quaternion |
| 1 | uniform scale | all | one scale value follows |
| 2 | free scale | props, spawns, player spawns | three scale values follow |
| 3 | color | props | tinted (same tinting as painted blocks) |
| 4 | floors | props | floor count of a procedural city building |
| 5 | collision on | props | forced collision |
| 6 | collision off | props | no collision (neither bit: the prop's default) |
| 7 | glow | props | glows like a neon block (props marked glowable) |

Bits 1 and 2 are mutually exclusive, and so are 5 and 6. Markers (kinds 1–3) may only use bits 0–2. With neither scale bit the scale is 1.

When writing, the game uses *yaw only* for every non-prop and for props whose rotation has Euler x and z within 0.01° of zero. It stores the scale as uniform when all three components agree within 0.0005, and omits it when all are within 0.0005 of 1. Positions and scales are clamped into range first.

The alpha of a prop color is the opacity of transparent props (the glass shapes, `transparent` in the catalog); every other prop uses alpha 255. A transparent prop that was never recolored has opacity 102.

### Versions

| Version | Difference |
|---|---|
| 1 | colors are RGB |
| 2 | colors are RGBA |

The game writes version 2 **only** when at least one prop has a color with alpha below 255, so maps without translucent props stay readable by game builds that only know version 1. Readers reject a version-2 file without such a prop, and a version-1 file can't contain one.

## Validation rules

A reader matching the game rejects a file when any of these holds. (Tools that only *read* maps may be more lenient, but files you write must pass all of them.)

- longer than 32 MiB (1 MiB for anything received over the network: hosting, publishing or downloading a map);
- wrong magic, a version other than 1 or 2, or an all-zero id;
- name or author not valid UTF-8, too long or not clean;
- `modified` negative or past year 9999, `sizeMeters` not a multiple of 16 in 128–8000;
- preview longer than 256 KiB or not a [baseline JPEG](#preview) as described;
- `bodyLength` ≤ 0 or not equal to the remaining file length; body not valid Deflate or inflating past the size cap;
- unknown `envFlags` bits; fog mode not 1–3; fog distance outside 50–20000; shadow distance outside 100–4000; time not finite or outside 0–2; weather ≥ 4;
- a height or alpha resolution not in the allowed lists; layer count outside 1–4; paint weights of a texel summing to more than 255;
- more than 20000 objects, or any [object rule](#objects) broken: unknown kind, disallowed flag combination, prop id > 65535, position out of range, non-zero capture point yaw, quaternion length outside 0.9–1.1, scale out of range, floors outside 1–40, bad team or spawn type, capture letter > 3 or repeated;
- bytes left over after the body's last object;
- the version doesn't match the content ([Versions](#versions));
- the header caps differ from the caps computed from the objects.

Prop and layer ids are *not* checked against the catalog when reading. An unknown prop simply doesn't appear in game.

## Limits and defaults

| Item | Value |
|---|---|
| Terrain size | 128–8000 m, multiple of 16 (default 1024) |
| Default height resolution | `clamp(nextPow2(ceil(size / 2)), 128, 512) + 1`: a sample every 2 m, at most 513 |
| Default paint resolution | `clamp(nextPow2(ceil(size / 2)), 128, 512)` |
| Layers of a new map | 2 (Grass), 4 (Soil), 5 (Sand 1), 9 (Cliff) |
| Environment defaults | water on, ice off, edge walls on, time 0.85, weather 1, shadows 300, fog off/linear/(160,170,180)/1500 |
| Objects | at most 20000; at most 4 capture points |
| Online size limit | 1 MiB (hosting a server, publishing, downloading) |

A map sculpted all over at the default resolution fits the online limit. Raising the resolution trades file size for detail.
