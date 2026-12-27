using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SWFormats;
using SWFormats.Nrbf;
using Xunit;

namespace SWFormats.Tests
{
    public class FormatTests
    {
        private static readonly string Samples = FindSamples();

        private static string FindSamples()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "samples"))) dir = Path.GetDirectoryName(dir);
            return dir == null ? throw new DirectoryNotFoundException("samples/ not found") : Path.Combine(dir, "samples");
        }

        private static byte[] Sample(string name) => File.ReadAllBytes(Path.Combine(Samples, name));

        // ------------------------------------------------------------------ samples (written by the Python library)

        [Fact]
        public void ReadsStructureSample()
        {
            var s = Structure.Read(Sample("cart.structure"));
            Assert.Equal(10, s.Version);
            Assert.Equal(2, s.Roots.Count);
            Assert.Equal(13, s.Blocks.Count);
            var sw = s.Blocks.Single(b => b.Id == 9);
            Assert.Equal("Ignition", sw.Name);
            Assert.Equal(new[] { 8, 9 }, sw.Wires);
            Assert.Equal(12, s.Blocks.Single(b => b.Id == 12).Joint.Target);
            Assert.Equal(new Rgba32(82, 80, 82), s.Blocks[0].Color);
            Assert.Equal("(B-0.5)/8+A*(1-C)+0.5*C", ((MathData)s.Blocks.Single(b => b.Id == 129).Settings.Custom).Expression);
            var mc = (MicrocontrollerData)s.Blocks.Single(b => b.Id == 138).Settings.Custom;
            Assert.Contains("data palette = [8, 9, 10, 11, 12]", mc.Source);
            Assert.Equal(new byte[] { 8, 9, 10, 11, 12 }, mc.DataBlobs.Single());
        }

        [Fact]
        public void ReadsSaveSample()
        {
            var s = SaveFile.Read(Sample("cart-world.save"));
            Assert.Equal(new Vec3(4, 3, -6), s.Player.Position);
            Assert.Equal(2, s.Player.SelectedSlot);
            Assert.Equal(2, s.Settings.Weather);
            Assert.Equal(new[] { false, true }, s.World.Roots.Select(r => r.Frozen));
            Assert.True(s.World.HighPrecision);
            Assert.Equal(13, s.World.Blocks.Count);
        }

        [Fact]
        public void SaveRewritesByteForByte()
        {
            var bytes = Sample("cart-world.save");
            Assert.Equal(bytes, SaveFile.Read(bytes).Write());
        }

        /// <summary>The same building as tools/make_samples.py builds: both writers must produce the same bytes.</summary>
        [Fact]
        public void WritesTheSameBytesAsThePythonLibrary()
        {
            var gray = new Rgba32(82, 80, 82);
            var s = new Structure
            {
                Roots = { new Root { Position = new Vec3(0, 1, 0) }, new Root { Position = new Vec3(1.5f, 0.5f, 0), Rotation = new Vec3(0, 0, 90) } },
            };
            for (int x = 0; x < 3; x++)
                for (int z = 0; z < 2; z++)
                    s.Blocks.Add(new Block { Id = 0, Position = new Vec3(x, 1, z), Color = gray });
            s.Blocks.Add(new Block { Id = 9, Position = new Vec3(0, 2, 0), Name = "Ignition", State = 1, Wires = { 8, 9 } });
            s.Blocks.Add(new Block
            {
                Id = 12, Position = new Vec3(1, 1, -1), Rotation = new Vec3(0, 90, 0), Joint = new Joint { Target = 12 },
                Settings = new BlockSettings { Toggles = { true, false } },
            });
            s.Blocks.Add(new Block
            {
                Id = 15, Position = new Vec3(2, 2, 0), Color = new Rgba32(192, 159, 100),
                Settings = new BlockSettings { Toggles = { true }, Values = { 30, 30 } },
            });
            s.Blocks.Add(new Block
            {
                Id = 129, Position = new Vec3(1, 2, 1), Name = "Throttle",
                Settings = new BlockSettings
                {
                    Custom = new MathData { Expression = "(B-0.5)/8+A*(1-C)+0.5*C", SlotBlockIndices = new byte[] { 2, 1 }, SlotIds = new byte[] { 1, 2 } },
                },
            });
            var mc = new MicrocontrollerData
            {
                Source = "# draws a small gradient\ndata palette = [8, 9, 10, 11, 12]\nclear(0, 0, 16)\nfor x in range(width):\n    pixel(x, 0, palette[x % 5])\n",
            };
            s.Blocks.Add(new Block
            {
                Id = 138, Position = new Vec3(2, 2, 1),
                Settings = new BlockSettings { Toggles = { true }, Values = { 1 }, Dropdowns = { 1 }, Custom = mc },
            });
            s.Blocks.Add(new Block
            {
                Id = 109, Position = new Vec3(0, 1, 2), Color = new Rgba32(54, 85, 9),
                Settings = new BlockSettings { Vectors = { new Vec3(0, -0.25f, 0), new Vec3(2, 0, 0.5f), new Vec3(0, -0.5f, 0), new Vec3(2, 0, 0.5f) } },
            });
            s.Blocks.Add(new Block { Id = 13, Root = 1, Position = new Vec3(1, 1, -1.5f), Rotation = new Vec3(0, 0, 90) });

            Assert.Equal(Sample("cart.structure"), s.Write());
        }

        [Fact]
        public void ReadsMapSample()
        {
            var m = SwMap.Read(Sample("island.swmap"));
            Assert.Equal("5357666f726d61747353616d706c6531", m.Id);
            Assert.Equal("Sample island", m.Name);
            Assert.Equal(2, m.VersionFor());
            Assert.Equal(256f, m.Terrain.SizeMeters);
            Assert.Equal(129, m.Terrain.HeightRes);
            Assert.Equal(new ushort[] { 2, 4, 5, 9 }, m.Terrain.LayerIds);
            Assert.Equal(8, m.Objects.Count);
            var caps = m.ComputeCaps();
            Assert.Equal(1, caps.CapturePoints);
            Assert.Equal(new byte[] { 0, 0, 0, 1, 0, 0, 1, 1, 0 }, caps.SpawnCounts);
            Assert.Equal("Sample island", SwMap.ReadHeader(Sample("island.swmap")).Name);
        }

        [Fact]
        public void ImportsLegacyMap()
        {
            var data = Sample("legacy-flat.swmap");
            Assert.Throws<SWFormats.FormatException>(() => SwMap.Read(data));
            var m = SwMap.ReadLegacy(data);
            Assert.Equal("00112233445566778899aabbccddeeff", m.Id);
            Assert.Equal("Flat", m.Name);
            Assert.Equal("Demo", m.Author);
            Assert.Equal(200, m.ModifiedTicks);
            Assert.Equal(new ushort[] { 2 }, m.Terrain.LayerIds);
            Assert.Equal(2, m.Objects.Count);
            Assert.Equal(1, m.Objects[0].Letter);
            Assert.Equal(MapObjectKind.PlayerSpawn, m.Objects[1].Kind);
            var copy = SwMap.Read(m.Write());
            Assert.Equal(m.ComputeCaps(), copy.ComputeCaps());
            Assert.Equal(m.Terrain.Heights, copy.Terrain.Heights);
            Assert.Throws<SWFormats.FormatException>(() => SwMap.ReadLegacy(data[..^1]));
        }

        [Fact]
        public void MapRoundTrips()
        {
            var m = SwMap.Read(Sample("island.swmap"));
            var again = SwMap.Read(m.Write());
            Assert.Equal(m.Terrain.Heights, again.Terrain.Heights);
            Assert.Equal(m.Terrain.Splat, again.Terrain.Splat);
            Assert.Equal(m.Objects.Count, again.Objects.Count);
            Assert.Equal(m.Objects[1].Color, again.Objects[1].Color);
        }

        // ------------------------------------------------------------------ structure

        private static Structure Build() => new Structure
        {
            Roots = { new Root(), new Root { Position = new Vec3(5, 0, 0) } },
            Blocks =
            {
                new Block { Id = 0, Root = 0, Color = new Rgba32(255, 0, 0) },
                new Block
                {
                    Id = 12, Root = 0, Position = new Vec3(1, 0, 0),
                    Joint = new Joint { Target = 2, External = true, RestPosition = new Vec3(0, 1, 0), RestRotation = Quat.Identity },
                    Settings = new BlockSettings { Toggles = { true, false } },
                },
                new Block { Id = 13, Root = 1, Position = new Vec3(5, 0, 0), Rotation = new Vec3(0, 0, 90), Name = "wheel" },
            },
        };

        public static IEnumerable<object[]> Versions() =>
            Enumerable.Range(0, 11).SelectMany(v => new[] { new object[] { (byte)v, false }, new object[] { (byte)v, true } })
                .Where(a => !(bool)a[1] || (byte)a[0] >= 8);

        [Theory]
        [MemberData(nameof(Versions))]
        public void StructureRoundTripsInEveryVersion(byte version, bool highPrecision)
        {
            var s = Build();
            var o = Structure.Read(s.Write(new StructureWriteOptions { Version = version, HighPrecision = highPrecision }));
            Assert.Equal(10, o.Version); // the external joint with a rest pose needs version 10
            Assert.Equal(new[] { 0, 12, 13 }, o.Blocks.Select(b => b.Id));
            Assert.Equal(2, o.Blocks[1].Joint.Target);
            Assert.True(o.Blocks[1].Joint.External);
            Assert.Equal("wheel", o.Blocks[2].Name);
            Assert.Equal(new Rgba32(255, 0, 0), o.Blocks[0].Color);
            for (int i = 0; i < 3; i++)
                for (int k = 0; k < 3; k++)
                    Assert.InRange(o.Blocks[i].Position[k] - s.Blocks[i].Position[k], -1e-3f, 1e-3f);
        }

        [Theory]
        [MemberData(nameof(Versions))]
        public void PaintOverrides(byte version, bool highPrecision)
        {
            var red = new Rgba32(255, 0, 0);
            var s = new Structure
            {
                Roots = { new Root() },
                Blocks =
                {
                    new Block { Id = 0, Position = new Vec3(-1, 0, 0), Color = red, Metallic = 0, Smoothness = 0 },
                    new Block { Id = 139, Position = new Vec3(1, 0, 0), Color = red, Smoothness = 14, Name = "Tube" },
                    new Block { Id = 0, Color = red, Rotation = new Vec3(-90, 0, 0), Metallic = 7 },
                    new Block { Id = 0, Color = red, Rotation = new Vec3(-0f, 0, 0) },
                    new Block { Id = 0 },
                },
            };
            var options = new StructureWriteOptions { Version = version, HighPrecision = highPrecision };
            var data = s.Write(options);
            byte effectiveVersion = Math.Max((byte)1, version);
            Assert.Equal(effectiveVersion | (highPrecision ? 0xC0 : 0x40), data[0]);
            var result = Structure.Read(data);
            Assert.Equal(effectiveVersion, result.Version);
            Assert.Equal(highPrecision, result.HighPrecision);
            Assert.Equal("Tube", result.Blocks[1].Name);
            for (int i = 0; i < s.Blocks.Count; i++)
            {
                var a = s.Blocks[i];
                var b = result.Blocks[i];
                Assert.Equal((a.Id, a.Color, a.Metallic, a.Smoothness), (b.Id, b.Color, b.Metallic, b.Smoothness));
                Assert.InRange(b.Position.X - a.Position.X, -0.001f, 0.001f);
                a.Metallic = a.Smoothness = null;
            }
            Assert.InRange(result.Blocks[2].Rotation.X, 269.99f, 270.01f);
            options.Version = effectiveVersion;
            var plain = s.Write(options);
            Assert.Equal(data[0] ^ 0x40, plain[0]);
            Assert.Equal(plain.Length + 3, data.Length);
        }

        [Fact]
        public void PaintBytesAndSave()
        {
            var s = new Structure
            {
                Roots = { new Root() },
                Blocks = { new Block { Id = 0, Color = new Rgba32(255, 0, 0), Metallic = 7 } },
            };
            // X offset 0 with bit 14 flipped, or a negative zero X angle in high precision.
            Assert.Equal("00400000000000000000000000341F007F", Convert.ToHexString(s.Write()[^17..]));
            var hp = s.Write(new StructureWriteOptions { HighPrecision = true });
            Assert.Equal(0xCA, hp[0]);
            Assert.Equal("00000080000000000000000000341F007F", Convert.ToHexString(hp[^17..]));
            var world = SaveFile.Read(new SaveFile { World = s }.Write()).World;
            Assert.True(world.HighPrecision);
            Assert.Equal(7, world.Blocks[0].Metallic);
            Assert.Null(world.Blocks[0].Smoothness);
            Assert.Throws<SWFormats.FormatException>(() => Structure.Read(hp[..^1]));
            s.Blocks[0].Metallic = 15;
            Assert.Throws<ArgumentException>(() => s.Write());
        }

        [Fact]
        public void GzipIsDetected()
        {
            var data = Build().Write(new StructureWriteOptions { Compress = true });
            Assert.True(Structure.IsGzip(data));
            Assert.Equal(3, Structure.Read(data).Blocks.Count);
        }

        [Fact]
        public void Rgb565MatchesTheGame()
        {
            Assert.Equal(new Rgba32(255, 0, 0), Rgba32.FromRgb565(0x001F));
            Assert.Equal(new Rgba32(0, 0, 255), Rgba32.FromRgb565(0xF800));
            Assert.Equal(new Rgba32(9, 0, 0), Rgba32.FromRgb565(0x0001));
            for (int c = 0; c < 65536; c += 97) Assert.Equal(c, Rgba32.FromRgb565((ushort)c).ToRgb565());
        }

        [Fact]
        public void SortBlocksByRootRemapsReferences()
        {
            var s = new Structure
            {
                Roots = { new Root(), new Root() },
                Blocks =
                {
                    new Block { Id = 13, Root = 1 },
                    new Block { Id = 12, Root = 0, Joint = new Joint { Target = 0 } },
                    new Block { Id = 9, Root = 0, Wires = { 0, 1 } },
                },
            };
            Assert.Throws<ArgumentException>(() => s.Write());
            s.SortBlocksByRoot();
            Assert.Equal(new[] { 0, 0, 1 }, s.Blocks.Select(b => b.Root));
            Assert.Equal(2, s.Blocks[0].Joint.Target);
            Assert.Equal(new[] { 2, 0 }, s.Blocks[1].Wires);
        }

        [Fact]
        public void TrailingBytesAreRejected()
        {
            Assert.Throws<FormatException>(() => Structure.Read(Sample("cart.structure").Concat(new byte[] { 0 }).ToArray()));
        }

        [Fact]
        public void ScriptPacking()
        {
            var (stripped, blobs) = Script.Encode("data a = [1, 2, 0x10]\nprint(a)");
            Assert.Equal("data a = [@0]\nprint(a)", stripped);
            Assert.Equal(new byte[] { 1, 2, 16 }, blobs[0]);
            Assert.Equal("data a = [1, 2, 16]\nprint(a)", Script.Decode(stripped, blobs));
        }

        // ------------------------------------------------------------------ swmap

        [Fact]
        public void MapPicksTheAlphaVersionOnlyWhenNeeded()
        {
            var m = SwMap.Create("Test", 128);
            m.Objects.Add(new MapObject { PropId = 1, Position = new Vec3(1, 2, 3), Color = new Rgba32(1, 2, 3) });
            Assert.Equal(1, SwMap.ReadHeader(m.Write()).Version);
            m.Objects[0].Color = new Rgba32(1, 2, 3, 100);
            var o = SwMap.Read(m.Write());
            Assert.Equal(new Rgba32(1, 2, 3, 100), o.Objects[0].Color);
        }

        [Fact]
        public void MapRejectsTampering()
        {
            var b = Sample("island.swmap");
            Assert.Throws<FormatException>(() => SwMap.Read(b.Concat(new byte[] { 0 }).ToArray()));
            Assert.Throws<FormatException>(() => SwMap.Read(b.Take(b.Length - 1).ToArray()));
            var noMagic = (byte[])b.Clone();
            noMagic[0] = 0;
            Assert.Throws<FormatException>(() => SwMap.Read(noMagic));
        }

        [Fact]
        public void TextIsCleanedLikeTheGame()
        {
            Assert.Equal("‹b›hi", MapText.Clean("  <b>hi​ ", 48));
            Assert.Equal("a", MapText.Clean("a\U0001F600", 2));
        }

        // ------------------------------------------------------------------ nrbf

        [Fact]
        public void NrbfRoundTrips()
        {
            var cls = new ClassSpec
            {
                Name = "Ns+Thing", Library = "Lib",
                Members = new[] { ("a", MemberType.Prim(PrimitiveType.Int32)), ("s", MemberType.Str()), ("names", MemberType.StrArray()) },
            };
            var root = new Instance { Class = cls, Values = { ["a"] = 7, ["s"] = "hi", ["names"] = new[] { "x", null, null, "y" } } };
            var o = (NrbfObject)NrbfReader.Read(NrbfWriter.Write(root));
            Assert.Equal("Ns+Thing", o.ClassName);
            Assert.Equal(7, o["a"]);
            Assert.Equal("hi", o["s"]);
            Assert.Equal(new object[] { "x", null, null, "y" }, (object[])o["names"]);
        }

        // ------------------------------------------------------------------ your own files

        [Fact]
        public void Corpus()
        {
            var dir = Environment.GetEnvironmentVariable("SW_CORPUS");
            if (string.IsNullOrEmpty(dir)) return; // set SW_CORPUS to a folder of game files to test them
            var failures = new List<string>();
            foreach (var path in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    switch (Path.GetExtension(path).ToLowerInvariant())
                    {
                        case ".structure": Structure.Load(path); break;
                        case ".save": SaveFile.Load(path); break;
                        case ".swmap":
                            var data = File.ReadAllBytes(path);
                            try { SwMap.Read(data); }
                            catch (SWFormats.FormatException) when (data.Length > 6 && data[6] == 32)
                            {
                                SwMap.ReadLegacy(data);
                            }
                            break;
                    }
                }
                catch (Exception e) { failures.Add($"{path}: {e.Message}"); }
            }
            Assert.True(failures.Count == 0, string.Join("\n", failures.Take(20)));
        }
    }
}
