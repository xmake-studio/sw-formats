# SWFormats (C#)

Read and write Sandbox World `.structure`, `.save` and `.swmap` files. `netstandard2.1`, no dependencies: works on .NET Core 3+, .NET 5–10 and Unity 2021+.

```
src/SWFormats/                the library
tests/SWFormats.Tests/        xUnit tests (read samples/, round trips, cross-checks with the Python writer)
examples/SWFormats.Examples/  small command line tour: info, pyramid, flatten
```

## Use

```csharp
using SWFormats;

// buildings
var s = Structure.Load("MyTank.structure");
foreach (var b in s.Blocks.Take(5))
    Console.WriteLine($"{BlockCatalog.Default[b.Id].Name} at {b.Position}, color {b.Color}");
s.Save("copy.structure");                                    // version 10, quantized, like the game

// worlds
var save = SaveFile.Load("MyWorld.save");
save.Player.Position = new Vec3(0, 50, 0);
save.Save("MyWorld-teleported.save");

// maps
var map = SwMap.Create("Flatland", sizeMeters: 512);
map.Objects.Add(new MapObject { Kind = MapObjectKind.PlayerSpawn, Position = new Vec3(0, 5, 0) });
map.Save("Flatland.swmap");
```

Reading never instantiates types named in a file: `.save` files are parsed by a small NRBF reader (`SWFormats.Nrbf`), not by `BinaryFormatter`, so untrusted saves are safe to open.

### Paint and early maps

For painted blocks, `Metallic` and `Smoothness` take integer levels 0–14. Use `null` to keep a channel's default. Both fields are ignored when `Color` is absent.

```csharp
var block = new Block { Id = 0, Color = new Rgba32(220, 40, 40), Metallic = 7, Smoothness = 14 };

// Convert an early map with a text GUID to the current layout.
SwMap.ReadLegacy(System.IO.File.ReadAllBytes("Old.swmap")).Save("Converted.swmap");
```

### Unity

Copy the `.cs` files from `src/SWFormats` into your project, or build the DLL and drop it in `Assets/Plugins`. Convert at the boundary:

```csharp
static Vector3 ToUnity(SWFormats.Vec3 v) => new Vector3(v.X, v.Y, v.Z);
static Quaternion EulerToUnity(SWFormats.Vec3 e) => Quaternion.Euler(e.X, e.Y, e.Z);
```

## Build and test

```bash
cd csharp
dotnet test
SW_CORPUS="path/to/game/data" dotnet test --filter Corpus     # read every file you have
dotnet run --project examples/SWFormats.Examples -- info ../samples/island.swmap
```

`Catalog.Generated.cs` is generated from `data/*.json` by `tools/sync_data.py`; don't edit it by hand.
