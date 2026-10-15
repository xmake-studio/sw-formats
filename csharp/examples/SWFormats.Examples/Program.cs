// Small tour of the SWFormats library.
//   dotnet run -- info <file>                 describe a .structure, .save or .swmap
//   dotnet run -- pyramid <out.structure>     generate a building
//   dotnet run -- flatten <in.swmap> <out>    level a map's terrain to its average height
using System;
using System.IO;
using System.Linq;
using SWFormats;

if (args.Length < 2)
{
    Console.WriteLine("usage: info <file> | pyramid <out.structure> | flatten <in.swmap> <out.swmap>");
    return 1;
}

switch (args[0])
{
    case "info":
        Info(args[1]);
        break;
    case "pyramid":
        Pyramid(args[1]);
        break;
    case "flatten" when args.Length >= 3:
        Flatten(args[1], args[2]);
        break;
    default:
        Console.WriteLine("unknown command");
        return 1;
}
return 0;

static void Info(string path)
{
    var data = File.ReadAllBytes(path);
    var ext = Path.GetExtension(path).ToLowerInvariant();
    if (ext == ".swmap")
    {
        var m = SwMap.Read(data);
        Console.WriteLine($"map \"{m.Name}\" by \"{m.Author}\", {m.Terrain.SizeMeters} m, modified {m.Modified:u}");
        Console.WriteLine($"terrain {m.Terrain.HeightRes}^2 heights, {m.Terrain.AlphaRes}^2 paint, layers " +
                          string.Join(", ", m.Terrain.LayerIds.Select(id => MapCatalog.Default.Layers.TryGetValue(id, out var l) ? l.Name : id.ToString())));
        foreach (var g in m.Objects.GroupBy(o => o.Kind))
            Console.WriteLine($"  {g.Count(),5} x {g.Key}");
        Console.WriteLine($"online id (SHA-256): {SwMap.ComputeHash(data)}");
        return;
    }

    Structure s;
    if (ext == ".save")
    {
        var save = SaveFile.Read(data);
        Console.WriteLine($"player at {save.Player.Position}, weather {save.Settings?.Weather}, custom map {save.Settings?.CustomMapId ?? "none"}");
        s = save.World ?? new Structure();
    }
    else
    {
        s = Structure.Read(data);
    }

    Console.WriteLine($"version {s.Version}{(s.HighPrecision ? " (high precision)" : "")}, {s.Roots.Count} roots, {s.Blocks.Count} blocks");
    foreach (var g in s.Blocks.GroupBy(b => b.Id).OrderByDescending(g => g.Count()).Take(10))
        Console.WriteLine($"  {g.Count(),5} x {(BlockCatalog.Default.TryGet(g.Key, out var info) ? info.Name : "id " + g.Key)}");
}

static void Pyramid(string path)
{
    const int layers = 8;
    var s = new Structure { Roots = { new Root() } };
    for (int level = 0; level < layers; level++)
    {
        int size = layers - level;
        var color = new Rgba32((byte)(255 - level * 30), (byte)(80 + level * 20), 60);
        for (int x = -size + 1; x < size; x++)
            for (int z = -size + 1; z < size; z++)
                s.Blocks.Add(new Block { Id = 0, Position = new Vec3(x, level + 0.5f, z), Color = color });
    }
    s.Save(path);
    Console.WriteLine($"wrote {path}: {s.Blocks.Count} blocks");
}

static void Flatten(string src, string dst)
{
    var m = SwMap.Load(src);
    var h = m.Terrain.Heights;
    var avg = (ushort)h.Average(v => (double)v);
    Array.Fill(h, avg);
    m.Modified = DateTime.UtcNow;
    m.Save(dst);
    Console.WriteLine($"flattened to {Terrain.SampleToUnits(avg):0.0} units -> {dst}");
}
