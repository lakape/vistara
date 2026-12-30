using System.IO.Compression;
using System.Numerics;
using System.Xml.Linq;
using Vistara.Core;
using Xunit;

public sealed class PrintModelTest
{
    static Project SampleProject()
    {
        var floor = new Vec2[] { new(0, 0), new(4, 0), new(4, 3), new(0, 3) };
        var walls = new Wall[]
        {
            new() { Start = floor[0], End = floor[1], Openings = [new() { Kind = OpeningKind.Door, Offset = 1.5, Sill = 0, Width = 0.9, Height = 2.0 }] },
            new() { Start = floor[1], End = floor[2], Openings = [new() { Kind = OpeningKind.Window, Offset = 0.8, Sill = 0.9, Width = 1.2, Height = 1.1 }] },
            new() { Start = floor[2], End = floor[3] },
            new() { Start = floor[3], End = floor[0] },
        };
        return new Project
        {
            Name = "Sample Flat",
            Rooms = [new() { Id = "room-1", Name = "Living room", Floor = floor, Level = 0, Height = 2.5, Walls = walls }],
            Furniture =
            [
                new()
                {
                    Id = "table-1",
                    Name = "Table",
                    Category = "table",
                    Source = FurnitureSource.Scanned,
                    Position = new(2, 0.375, 1.5),
                    Size = new(1.4, 0.75, 0.8),
                    OriginalSize = new(1.4, 0.75, 0.8),
                },
            ],
        };
    }

    static double SignedVolume(PrintPart part)
    {
        var p = part.Positions;
        var t = part.Triangles;
        var volume = 0.0;
        for (var i = 0; i < t.Length; i += 3)
        {
            var (ia, ib, ic) = (t[i] * 3, t[i + 1] * 3, t[i + 2] * 3);
            var a = new Vector3(p[ia], p[ia + 1], p[ia + 2]);
            var b = new Vector3(p[ib], p[ib + 1], p[ib + 2]);
            var c = new Vector3(p[ic], p[ic + 1], p[ic + 2]);
            volume += Vector3.Dot(a, Vector3.Cross(b, c)) / 6.0;
        }
        return volume;
    }

    static (float MinX, float MaxX, float MinY, float MaxY, float MinZ, float MaxZ) Bounds(PrintBuild build)
    {
        var (minX, minY, minZ) = (float.MaxValue, float.MaxValue, float.MaxValue);
        var (maxX, maxY, maxZ) = (float.MinValue, float.MinValue, float.MinValue);
        foreach (var part in build.Parts)
            for (var i = 0; i < part.Positions.Length; i += 3)
            {
                minX = Math.Min(minX, part.Positions[i]);
                maxX = Math.Max(maxX, part.Positions[i]);
                minY = Math.Min(minY, part.Positions[i + 1]);
                maxY = Math.Max(maxY, part.Positions[i + 1]);
                minZ = Math.Min(minZ, part.Positions[i + 2]);
                maxZ = Math.Max(maxZ, part.Positions[i + 2]);
            }
        return (minX, maxX, minY, maxY, minZ, maxZ);
    }

    [Fact]
    public void Room_and_furniture_export_as_valid_3mf_and_stl_resting_on_z_zero()
    {
        var project = SampleProject();
        var build = PrintModel.Build(project, null, new PrintOptions { Scale = 50, IncludeFurniture = true });

        Assert.False(build.IsEmpty);
        Assert.Equal(50, build.Scale);
        Assert.Equal(2, build.Parts.Count);
        Assert.Equal("Living room", build.Parts[0].Name);
        Assert.Equal("Table", build.Parts[1].Name);

        // Every part must have positive outward volume.
        foreach (var part in build.Parts)
            Assert.True(SignedVolume(part) > 0, $"Part {part.Name} should have positive outward volume.");

        // Centered on XY and sitting flat on Z = 0.
        var (minX, maxX, minY, maxY, minZ, maxZ) = Bounds(build);
        Assert.InRange(minZ, -0.01, 0.01);
        Assert.InRange(minX + maxX, -0.05, 0.05);
        Assert.InRange(minY + maxY, -0.05, 0.05);
        // 4 m room + 2 * 0.15 m walls = 4.3 m -> 86 mm at 1:50.
        Assert.InRange(build.WidthMm, 84, 88);
        // 3 m room + 2 * 0.15 m walls = 3.3 m -> 66 mm at 1:50.
        Assert.InRange(build.DepthMm, 64, 68);
        // 2.5 m height + 0.15 m floor = 2.65 m -> 53 mm at 1:50.
        Assert.InRange(build.HeightMm, 51, 55);
        Assert.InRange(maxZ, 51, 55);

        // Binary STL byte size must match 80 + 4 + 50 * triangles.
        var stl = build.ToBytes(PrintFormat.Stl);
        Assert.Equal(84 + build.Triangles * 50, stl.Length);
        Assert.Equal((uint)build.Triangles, BitConverter.ToUInt32(stl, 80));

        // 3MF must be a valid ZIP with millimetre unit and both objects in build.
        var threeMf = build.ToBytes(PrintFormat.ThreeMf);
        using var archive = new ZipArchive(new MemoryStream(threeMf), ZipArchiveMode.Read);
        Assert.NotNull(archive.GetEntry("[Content_Types].xml"));
        Assert.NotNull(archive.GetEntry("_rels/.rels"));
        var modelEntry = archive.GetEntry("3D/3dmodel.model");
        Assert.NotNull(modelEntry);
        var doc = XDocument.Load(modelEntry!.Open());
        var ns = XNamespace.Get("http://schemas.microsoft.com/3dmanufacturing/core/2015/02");
        Assert.Equal("millimeter", (string?)doc.Root!.Attribute("unit"));
        Assert.Equal(2, doc.Descendants(ns + "object").Count());
        Assert.Equal(2, doc.Descendants(ns + "item").Count());
    }

    [Fact]
    public void Fit_scale_respects_build_plate_and_minimum_wall_thickness()
    {
        var project = SampleProject();
        var fitted = PrintModel.Build(project, null, new PrintOptions { Scale = 0, FitMillimetres = 120 });
        Assert.False(fitted.IsEmpty);
        Assert.True(fitted.WidthMm <= 125);
        Assert.True(fitted.DepthMm <= 125);
        Assert.True(fitted.HeightMm <= 125);

        // At 1:200, 15 cm walls would be 0.75 mm; exporter must clamp up to >= 1.6 mm.
        var small = PrintModel.Build(project, null, new PrintOptions { Scale = 200, IncludeFurniture = false });
        // 4 m room at 1:200 is 20 mm; with >= 1.6 mm walls on both sides, width >= 23.2 mm.
        Assert.True(small.WidthMm >= 23.0, $"Expected wall thickening >= 23 mm, got {small.WidthMm}");
    }

    [Fact]
    public void Single_furniture_and_glb_model_export_at_exact_size()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vistara-print-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // Write a simple unit cube GLB into assets.
            var positions = new float[]
            {
                0, 0, 0,  1, 0, 0,  1, 1, 0,  0, 1, 0,
                0, 0, 1,  1, 0, 1,  1, 1, 1,  0, 1, 1,
            };
            var triangles = new int[]
            {
                4, 5, 6,  4, 6, 7,
                1, 0, 3,  1, 3, 2,
                5, 1, 2,  5, 2, 6,
                0, 4, 7,  0, 7, 3,
                7, 6, 2,  7, 2, 3,
                0, 1, 5,  0, 5, 4,
            };
            var asset = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef.glb";
            using (var fs = File.Create(Path.Combine(dir, asset)))
                Glb.Write(fs, new Mesh(positions, triangles));

            var project = new Project
            {
                Furniture =
                [
                    new()
                    {
                        Id = "chair",
                        Name = "Chair",
                        Model = asset,
                        Position = new(1, 0.45, 2),
                        Size = new(0.5, 0.9, 0.6),
                        OriginalSize = new(0.5, 0.9, 0.6),
                    },
                ],
            };
            var build = PrintModel.Build(project, dir, new PrintOptions { Scale = 10, FurnitureId = "chair" });
            Assert.Single(build.Parts);
            // At 1:10: 0.5m = 50mm, 0.6m = 60mm, 0.9m = 90mm.
            Assert.InRange(build.WidthMm, 49.5, 50.5);
            Assert.InRange(build.DepthMm, 59.5, 60.5);
            Assert.InRange(build.HeightMm, 89.5, 90.5);
            Assert.True(SignedVolume(build.Parts[0]) > 0);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Scan_export_works_from_rooms_and_from_thickened_surface_mesh()
    {
        var scan = new Scan
        {
            Id = "20260101-120000",
            Rooms = SampleProject().Rooms,
            Furniture = [new() { Id = "sofa", Category = "sofa", Position = new(2, 0.4, 1.5), Size = new(2, 0.8, 0.9) }],
            HasMesh = true,
        };
        var roomsBuild = PrintModel.BuildScan(scan, null, new PrintOptions { Scale = 50 });
        Assert.Equal(2, roomsBuild.Parts.Count);
        Assert.True(roomsBuild.Triangles > 20);

        // Open single-sided floor + ceiling quad mesh: ceiling (class 3) dropped by default, floor thickened to watertight solid.
        var positions = new float[]
        {
            0, 0, 0,  2, 0, 0,  2, 0, 2,  0, 0, 2,
            0, 2.5f, 0,  2, 2.5f, 0,  2, 2.5f, 2,  0, 2.5f, 2,
        };
        var triangles = new int[] { 0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7 };
        var classes = new byte[] { 2, 2, 3, 3 };
        var mesh = new Mesh(positions, triangles, null, classes);

        var surfaceBuild = PrintModel.BuildScan(scan, mesh, new PrintOptions { Scale = 50, IncludeCeiling = false }, useSurface: true);
        Assert.Single(surfaceBuild.Parts);
        // Only the floor slab remains (thickened to >= 1.6 mm), not the 2.5 m ceiling (which would be 50 mm).
        Assert.InRange(surfaceBuild.HeightMm, 1.5, 5.0);
        Assert.True(SignedVolume(surfaceBuild.Parts[0]) > 0);
    }

    [Fact]
    public void Multi_storey_stairs_and_storey_filtering_work()
    {
        var low = new Room
        {
            Id = "r1",
            Name = "Ground",
            Level = 0,
            Height = 2.5,
            Floor = [new(0, 0), new(5, 0), new(5, 5), new(0, 5)],
            Walls = [new() { Start = new(0, 0), End = new(5, 0) }, new() { Start = new(5, 0), End = new(5, 5) }, new() { Start = new(5, 5), End = new(0, 5) }, new() { Start = new(0, 5), End = new(0, 0) }],
        };
        var high = low with { Id = "r2", Name = "Upper", Level = 2.8 };
        var size = Stairs.Usual(StairsShape.Straight, 2.8);
        var project = new Project
        {
            Rooms = [low, high],
            Furniture = [new() { Id = "s1", Name = "Stairs", Stairs = StairsShape.Straight, Position = new(2.5, 1.4, 2.5), Size = size, OriginalSize = size }],
        };

        var oneStorey = PrintModel.Build(project, null, new PrintOptions { Scale = 100, Storey = 0 });
        Assert.Equal(2, oneStorey.Parts.Count);
        Assert.InRange(oneStorey.HeightMm, 28, 32);

        var allStoreys = PrintModel.Build(project, null, new PrintOptions { Scale = 100 });
        Assert.Equal(3, allStoreys.Parts.Count);
        Assert.True(allStoreys.HeightMm > 50);
    }

    [Fact]
    public void Safe_file_name_sanitizes_paths_and_extensions()
    {
        Assert.Equal("My-Home.3mf", PrintModel.SafeFileName("My Home", PrintFormat.ThreeMf));
        Assert.Equal("a-b.stl", PrintModel.SafeFileName("a/b", PrintFormat.Stl));
        Assert.Equal("vistara.stl", PrintModel.SafeFileName("   ", PrintFormat.Stl));
    }
}
