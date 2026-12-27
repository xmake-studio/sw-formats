# swformats (Python)

Read and write Sandbox World `.structure`, `.save` and `.swmap` files. Pure Python, no dependencies, Python 3.8+.

```bash
pip install ./python          # from a clone of this repository
```

```python
from swformats import structure, save, swmap, BlockCatalog

# a building
s = structure.Structure.load("MyTank.structure")
catalog = BlockCatalog.default()
for block in s.blocks[:5]:
    print(catalog[block.id].name, block.position, block.color)
s.save("MyTank-copy.structure")

# a singleplayer world
world = save.SaveFile.load("MyWorld.save")
print(world.player.position, len(world.world.blocks), world.settings.weather)

# a custom map
m = swmap.SwMap.load("Island.swmap")
print(m.name, m.terrain.size_meters, len(m.objects))
```

### Paint and early maps

For painted blocks, `metallic` and `smoothness` take integer levels 0–14. Use `None` to keep a channel's default. Both fields are ignored when `color` is absent.

```python
block = structure.Block(0, color=(220, 40, 40, 255), metallic=7, smoothness=14)

# Convert an early map with a text GUID to the current layout.
from pathlib import Path
swmap.read_legacy(Path("Old.swmap").read_bytes()).save("Converted.swmap")
```

### Command line

```bash
python -m swformats info MyTank.structure
python -m swformats json Island.swmap --skip-terrain > island.json
```

More in [`examples/`](examples) and the format specifications in [`../docs`](../docs).

## Tests

```bash
cd python
python -m pytest
SW_CORPUS="path/to/game/data" python -m pytest -k corpus   # read every file you have
```
