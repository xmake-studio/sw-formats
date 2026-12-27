# `.save`: singleplayer worlds

A `.save` file is one singleplayer world: every root and block in it, the player's position and hotbar, and the world's map and rules.

The container is **.NET BinaryFormatter** output, a format Microsoft documents as [MS-NRBF](https://learn.microsoft.com/openspecs/windows_protocols/ms-nrbf/75b9fe09-be15-475f-85b8-ae7b7558cfe5) (.NET Remoting Binary Format). Inside it, the buildings are a byte array in the [`.structure` encoding](structure.md).

- [Security warning](#security-warning)
- [Object graph](#object-graph)
- [Field reference](#field-reference)
- [Reading](#reading)
- [Writing byte-identical files](#writing-byte-identical-files)
- [NRBF record cheat sheet](#nrbf-record-cheat-sheet)

## Security warning

**Never load a `.save` you did not make with `BinaryFormatter.Deserialize`** (or any other deserializer that creates the types named in the stream). BinaryFormatter instantiates whatever types the file names, so a crafted file can run code on your machine. For this reason Microsoft disabled BinaryFormatter in .NET 9.

Parse the records yourself and only accept the expected class names. The libraries in this repository do exactly that, and so does `System.Formats.Nrbf` on .NET 9+.

## Object graph

All classes live in the game's assembly. Current builds write the library name

```
Assembly-CSharp, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null
```

The class names are the game's internal C# names (nested classes, hence the `+`):

```
LevelSavingManager+SaveData              (root object)
├── _Player      LevelSavingManager+Player
│   ├── Position              LevelSavingManager+SerializableVector3
│   ├── GlobalRotation        LevelSavingManager+SerializableVector3
│   ├── GlobalRotationCamera  LevelSavingManager+SerializableVector3
│   ├── Inventory             int[]
│   ├── SelectedSlot          int
│   ├── AdditionalInts        int[]       (null)
│   └── AdditionalStrings     string[]    (null)
├── building     byte[]        ← a building record, see structure.md
├── Roots        LevelSavingManager+Root[]   (null; legacy)
├── Blocks       LevelSavingManager+Block[]  (null; legacy)
├── freezedRoots bool[]
└── Settings     LevelSavingManager+LevelSettings  (may be null)
```

`SerializableVector3` has three `float` members: `x`, `y`, `z`.

## Field reference

### SaveData

| Member | NRBF type | Meaning |
|---|---|---|
| `_Player` | class | the player, see below |
| `building` | `byte[]` | Every root and block of the world, as a [building record](structure.md#building-record). Current builds write version 10 in high precision. The first byte is `0x8A` or `0xCA` with [paint overrides](structure.md#paint-overrides). In the latter case the sign bit of each block's X rotation encodes its material marker. Older saves contain low-precision versions 1–8. |
| `Roots`, `Blocks` | class arrays | Before `building` existed, roots and blocks were stored as objects here. The current game always writes null. |
| `freezedRoots` | `bool[]` | one flag per root of `building`, in root order: is the root frozen in place? Absent in older saves. Ignore it if its length differs from the root count. |
| `Settings` | class | the world's map and rules, see below; null in some old saves |

### Player

| Member | NRBF type | Meaning |
|---|---|---|
| `Position` | vector | world position |
| `GlobalRotation` | vector | body Euler angles (degrees); only `y` (heading) is meaningful |
| `GlobalRotationCamera` | vector | camera Euler angles; `x` is the pitch |
| `Inventory` | `int[]` | block ID in each hotbar slot (25 slots) |
| `SelectedSlot` | `int` | selected hotbar slot |
| `AdditionalInts`, `AdditionalStrings` | `int[]`, `string[]` | unused, null |

### LevelSettings

Members are listed in the order the current game writes them. The last three were added in later game versions and are missing from older files.

| Member | NRBF type | Default | Meaning |
|---|---|---|---|
| `TextureMapID` | `int` | 0 | terrain coloring (biome) of a heightmap world |
| `_heightMapID` | `int` | 0 | built-in heightmap index. Negative: one of the multiplayer maps, `-(id + 1)` |
| `TextureName` | `string` | | name of the heightmap; the game looks the heightmap up by this name first and falls back to `_heightMapID` |
| `DisableDestruction` | `bool` | true | blocks can't be destroyed |
| `ChangeTime` | `bool` | false | day/night cycle |
| `TimeF2` | `float` | -1.15 | sun position **minus 2**: the sun position on the usual 0–2 scale (1 = noon) is `TimeF2 + 2`. `0` means "use the default". |
| `MinHeight`, `MaxHeight` | `float` | -4.9, 30.1 | heightmap range, multiplied by `PartScale` |
| `PartScale` | `float` | 10 | world units per heightmap pixel |
| `TextureMapHashCode` | `string` | | checksum of the heightmap image, as a decimal string |
| `EnableVegetation` | `bool` | true | grass and trees |
| `EnableDamageDisplay` | `bool` | true | *(added later)* show damage |
| `WeatherType` | `byte` | 1 | *(added later)* 0 clear, 1 sunny, 2 cloudy, 3 rain, 4 snow, 5 storm |
| `CustomMapId` | `string` | null | *(added later)* id (32 hex characters) of the [`.swmap`](swmap.md) the world is played on; the game loads `CustomMaps/{id}.swmap` |

## Reading

1. Parse the NRBF stream into plain objects (class name plus member values), resolving `MemberReference`s.
2. Check that the root object's class is `LevelSavingManager+SaveData`.
3. Look members up **by name** and treat missing ones as absent. The member list has grown over time; this repository's corpus has four different `LevelSettings` layouts.
4. Parse `building` as a [building record](structure.md). If parsing fails and its first byte is `0x08`, retry with the first byte set to `0x88`. A development build in mid-2025 wrote high-precision buildings without the flag.
5. Apply `freezedRoots` to the roots if the lengths match.

## Writing byte-identical files

Any valid NRBF encoding of the graph loads in the game. To produce exactly the bytes the game would, follow BinaryFormatter's layout rules:

- The stream header names root object id `1` and header id `-1`, version `1.0`.
- Object ids are handed out in order: the root object gets `1`. The library record takes the next id when it is first needed, so it gets `2`, right before the root object's class record.
- A class is described in full (`ClassWithMembersAndTypes`) the first time an instance of it is written; later instances use `ClassWithId`, pointing at the first instance's id.
- Primitive members (`int`, `float`, `bool`, `byte`) are written inline.
- A string member is written inline as a `BinaryObjectString` with a fresh id.
- Class instances and arrays are **never inlined**: the member is a `MemberReference` to a fresh id, and the object is queued. Queued objects are written after the current object, first in, first out.
- Null members are `ObjectNull`.

The game always writes `Roots` and `Blocks` as null, all 14 `LevelSettings` members, and `freezedRoots` with one entry per root.

This is the complete record sequence of [`samples/cart-world.save`](../samples/cart-world.save) (offsets in hex):

```
0000 SerializedStreamHeader        rootId=1 headerId=-1 version 1.0
0011 BinaryLibrary                 id=2 "Assembly-CSharp, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null"
005d ClassWithMembersAndTypes      id=1 LevelSavingManager+SaveData, 6 members, library 2
       _Player       MemberReference -> 3
       building      MemberReference -> 4
       Roots         ObjectNull
       Blocks        ObjectNull
       freezedRoots  MemberReference -> 5
       Settings      MemberReference -> 6
0158 ClassWithMembersAndTypes      id=3 LevelSavingManager+Player, 7 members, library 2
       Position              MemberReference -> 7
       GlobalRotation        MemberReference -> 8
       GlobalRotationCamera  MemberReference -> 9
       Inventory             MemberReference -> 10
       SelectedSlot          2                    (inline int)
       AdditionalInts        ObjectNull
       AdditionalStrings     ObjectNull
0289 ArraySinglePrimitive          id=4  719 x Byte      (the building record)
0562 ArraySinglePrimitive          id=5  2 x Boolean     (freezedRoots)
056e ClassWithMembersAndTypes      id=6 LevelSavingManager+LevelSettings, 14 members, library 2
       TextureMapID 0, _heightMapID 0,
       TextureName  BinaryObjectString id=11 "Default",
       DisableDestruction false, ChangeTime false, TimeF2 -1.15, MinHeight -4.9,
       MaxHeight 30.1, PartScale 10, TextureMapHashCode ObjectNull,
       EnableVegetation true, EnableDamageDisplay true, WeatherType 2,
       CustomMapId ObjectNull
069a ClassWithMembersAndTypes      id=7 LevelSavingManager+SerializableVector3, 3 members, library 2
       x 4, y 3, z -6
06e6 ClassWithId                   id=8 -> metadata of 7      x 0, y 315, z 0
06fb ClassWithId                   id=9 -> metadata of 7      x 12.5, y 0, z 0
0710 ArraySinglePrimitive          id=10 25 x Int32     (Inventory)
077e MessageEnd
```

Note how the ids follow the queue order: the player (3), its vectors (7–9) and its inventory (10) get ids as they are referenced, but are written only after the objects queued before them.

### Member type metadata

For each class, the `ClassWithMembersAndTypes` record lists member names, then one `BinaryTypeEnumeration` byte per member, then the additional type info. The values the game's classes use:

| Member type | BinaryType | Additional info |
|---|---|---|
| `int` / `float` / `bool` / `byte` | `0` Primitive | PrimitiveType: `8` Int32 / `11` Single / `1` Boolean / `2` Byte |
| `string` | `1` String | none |
| `string[]` | `6` StringArray | none |
| `int[]` / `byte[]` / `bool[]` | `7` PrimitiveArray | PrimitiveType of the element |
| a game class, e.g. `Player` | `4` Class | class name (`string`) + library id (`i32`) |
| a game class array, e.g. `Root[]` | `4` Class | class name with `[]` appended (`"LevelSavingManager+Root[]"`) + library id |

## NRBF record cheat sheet

Only these record types occur in `.save` files. Strings in NRBF records use the same `string` encoding as everywhere else (LEB128 length + UTF-8).

| Type | Record | Layout after the type byte |
|---|---|---|
| 0 | SerializedStreamHeader | `rootId: i32`, `headerId: i32`, `major: i32` (1), `minor: i32` (0) |
| 1 | ClassWithId | `objectId: i32`, `metadataId: i32`, then member values |
| 5 | ClassWithMembersAndTypes | `objectId: i32`, `name: string`, `count: i32`, `string[count]` names, `u8[count]` binary types, additional infos, `libraryId: i32`, then member values |
| 6 | BinaryObjectString | `objectId: i32`, `value: string` |
| 9 | MemberReference | `idRef: i32` |
| 10 | ObjectNull | |
| 11 | MessageEnd | |
| 12 | BinaryLibrary | `libraryId: i32`, `name: string` |
| 13 | ObjectNullMultiple256 | `count: u8` (in arrays only) |
| 15 | ArraySinglePrimitive | `objectId: i32`, `length: i32`, `primitiveType: u8`, elements |
| 17 | ArraySingleString | `objectId: i32`, `length: i32`, elements (string records / references / nulls) |

Very old saves with object-form `Roots` and `Blocks` also contain `BinaryArray` (7) records; see MS-NRBF § 2.4.3.1.
