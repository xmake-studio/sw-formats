# SW Formats

Specifications and reference libraries for the file formats of **Sandbox World**:

| File | Contains | Spec |
|---|---|---|
| `.structure` | a building: vehicles, bases, contraptions | [docs/structure.md](docs/structure.md) |
| `.save` | a singleplayer world: all its buildings, the player, map and rules | [docs/save.md](docs/save.md) |
| `.swmap` | a custom map: terrain, props, spawns, capture points | [docs/swmap.md](docs/swmap.md) |

Use them to build tools around the game: building generators, converters, map makers, viewers, save editors, bots that analyze vehicles, Blender importers, and so on.

**New in 0.2.0** — Both libraries support [metallic and smoothness overrides](docs/structure.md#paint-overrides) in buildings and worlds, recognize the Rocket tube (block 139), and can [import early maps](docs/swmap.md#early-v1-maps). The format definitions were checked against Sandbox World 12.05.

## What's here

```
docs/      the format specifications (start with docs/README.md)
data/      block IDs, map props and terrain layers as JSON
python/    swformats: Python library + command line tool (no dependencies)
csharp/    SWFormats: C# library (netstandard2.1, no dependencies, works in Unity)
samples/   small example files of each format
tools/     scripts that keep data, generated code and samples in sync
```

## Quick start

### Python

```bash
pip install ./python
python -m swformats info "MyTank.structure"
```

```python
from swformats import structure, BlockCatalog
from swformats.structure import Block, Root, Structure

# read
tank = Structure.load("MyTank.structure")
names = BlockCatalog.default()
print(len(tank.blocks), "blocks;", names[tank.blocks[0].id].name)

# generate: a 10 x 10 floor of red metal blocks
floor = Structure(roots=[Root()])
for x in range(10):
    for z in range(10):
        floor.blocks.append(Block(id=0, position=(x, 0.5, z), color=(220, 40, 40, 255)))
floor.save("Floor.structure")
```

More examples: [python/examples](python/examples), covering a pyramid generator, recoloring, turning a world into a building, and a procedural map.

### C#

```bash
dotnet add reference csharp/src/SWFormats/SWFormats.csproj
```

```csharp
using SWFormats;

var map = SwMap.Load("Island.swmap");
Console.WriteLine($"{map.Name}: {map.Terrain.SizeMeters} m, {map.Objects.Count} objects");

var world = SaveFile.Load("MyWorld.save");
Console.WriteLine($"{world.World.Blocks.Count} blocks, player at {world.Player.Position}");
```

In **Unity**, copy `csharp/src/SWFormats/*.cs` into your project (it only uses `System.*`). The library has its own `Vec3`/`Quat` types, so convert to `Vector3`/`Quaternion` at the boundary. Example: [csharp/examples](csharp/examples/SWFormats.Examples/Program.cs).

## Where the game keeps its files

Windows: `%USERPROFILE%\AppData\LocalLow\XMAKE\Sandbox World\`. Buildings (`*.structure`) and worlds (`*.save`) are in that folder, custom maps in `CustomMaps\`. Put a generated `.structure` there and it appears in the game's building list.

## How accurate is this?

The specs were written from the game's source code. Both libraries read all [samples](samples) and a separate collection of 1,149 buildings (versions 0–10), 482 worlds and 14 maps, including two early maps read through the legacy importer.

We compared both libraries with the independent building writer used by the game's online services. The bytes matched for all 256 metallic and smoothness combinations across versions 1–10 and high-precision versions 8–10. Python and C# also wrote byte-identical worlds with those materials. For fields that can change on a read/write cycle, see [lossy fields](docs/structure.md#lossy-fields).

You can run the corpus test on your own files: set `SW_CORPUS` to your data folder and run the tests (see [python/README.md](python/README.md) and [csharp/README.md](csharp/README.md)).

## Game updates

New blocks get new IDs, and `.structure` parsing needs to know a few facts about every ID ([why](docs/structure.md#block-catalog)). When the game adds blocks, [data/blocks.json](data/blocks.json) gets new entries. Old IDs never change meaning. If a library reports an unknown block id, update the data.

To change the data: edit `data/*.json`, then run `python tools/sync_data.py`. It copies the JSON into the Python package and regenerates the C# tables and the doc tables. `python tools/make_samples.py` regenerates `samples/`.

## License

[MIT](LICENSE)
