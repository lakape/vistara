using System.Diagnostics;
using System.Numerics;
using System.Text;
using Newtonsoft.Json.Linq;
using Vistara.Core;
using Xunit;
using Xunit.Abstractions;

public sealed class ImportTest(ITestOutputHelper output) : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("vistara-").FullName;

    public void Dispose() => Directory.Delete(dir, true);

    static byte[] PlyBytes(Mesh mesh)
    {
        var stream = new MemoryStream();
        Ply.Write(stream, mesh);
        return stream.ToArray();
    }

    static readonly Mesh Triangle = new([0, 0, 0, 1, 0, 0, 0, 1, 0], [0, 1, 2], [0, 1, 1, 1, 0, 0], [4]);

    [Fact]
    public void A_mesh_comes_back_and_a_broken_one_is_refused()
    {
        var bytes = PlyBytes(Triangle);
        var read = Ply.Read(new MemoryStream(bytes));
        Assert.Equal(Triangle.Positions, read.Positions);
        Assert.Equal(Triangle.Triangles, read.Triangles);
        Assert.Equal(Triangle.Classes, read.Classes);

        byte[] Text(string from, string to) => Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(bytes).Replace(from, to));
        byte[] With(int fromEnd, params byte[] value) => [.. bytes[..^fromEnd], .. value, .. bytes[^(fromEnd - value.Length)..]];
        foreach (var broken in new[]
        {
            [], bytes[..40], bytes[..^1], [.. bytes, 0],
            Text("vertex 3", "vertex 4294967295"), Text("vertex 3", "vertex 2"), Text("face 1", "face 700000000"), Text("vertex 3", "vertex -3"),
            Text("little", "big"), Text("uchar class", "uchar colour"),
            With(14, 4), With(13, 3, 0, 0, 0), With(13, 255, 255, 255, 255), With(50, 0, 0, 192, 127), With(50, 0, 0, 128, 126),
        })
            Assert.Throws<FormatException>(() => Ply.Read(new MemoryStream(broken)));
    }

    [Fact]
    public void A_model_is_valid_and_carries_its_texture()
    {
        var png = Picture.Png(1, 1, [0, 255, 0, 0]);
        var stream = new MemoryStream();
        Glb.Write(stream, Triangle, png);
        var (json, data, points, corners) = ReadGlb(stream.ToArray());
        Assert.Equal([new(-0.5f, -0.5f, 0), new(0.5f, -0.5f, 0), new(-0.5f, 0.5f, 0)], points);
        Assert.Equal([0, 1, 2], corners);
        var view = json["bufferViews"]![(int)json["images"]![0]!["bufferView"]!]!;
        Assert.Equal(png, data[(int)view["byteOffset"]!..((int)view["byteOffset"]! + (int)view["byteLength"]!)]);
        Assert.Equal("image/png", (string?)json["images"]![0]!["mimeType"]);
    }

    /// Scans from photos show more than the rooms that were found in them. Here the room ends in the middle of the sofa.
    [Fact]
    public void What_stands_mostly_outside_of_the_rooms_does_not_stop_the_import()
    {
        var invented = InventedScan.OneRoom(new(), cell: 0.03f);
        var room = InventedScan.Room("part", (0, 0), (1, 0), (1, 5), (0, 5));
        var result = Splitter.Split(invented.Scan with { Rooms = [room], Furniture = [] }, invented.Mesh);
        Assert.Contains(result.Pieces, p => p != null);
    }

    /// Rooms of a scan have the same form as those of a project, but the materials they can name are not there.
    [Fact]
    public void A_scan_that_names_a_material_is_imported()
    {
        var invented = InventedScan.OneRoom(new(), cell: 0.05f);
        var rooms = invented.Scan.Rooms.Select(r => r with { FloorMaterial = "oak", Walls = r.Walls.Select(x => x with { Material = "paint" }).ToArray() }).ToArray();
        var folder = ProjectFolder.Create(Path.Combine(dir, "home"), new Project { Name = "Invented" });
        ProjectFolder.WriteScan(folder.ScanFolder("invented"), invented.Scan with { Rooms = rooms });
        File.WriteAllBytes(Path.Combine(folder.ScanFolder("invented"), Scan.Mesh), PlyBytes(invented.Mesh));
        Assert.Single(folder.Load().Apply(Import.Run(folder, "invented")).Rooms);
    }

    /// One room with every difficulty: found, missed, touching and overlapping furniture.
    [Fact]
    public void A_scan_becomes_a_project_with_every_piece_on_its_own()
    {
        var invented = InventedScan.OneRoom(new(), cell: 0.03f);
        var folder = ProjectFolder.Create(Path.Combine(dir, "home"), Sample.Flat);
        ProjectFolder.WriteScan(folder.ScanFolder("invented"), invented.Scan);
        File.WriteAllBytes(Path.Combine(folder.ScanFolder("invented"), Scan.Mesh), PlyBytes(invented.Mesh));

        Assert.ThrowsAny<OperationCanceledException>(() => Import.Run(folder, "invented", null, new CancellationToken(true)));
        var edit = Import.Run(folder, "invented");
        var project = Sample.Flat.Apply(edit);
        folder.Save(project);
        Assert.Equal(Sample.Flat.Rooms.Count + 1, project.Rooms.Count);
        var history = new History();
        history.Add(edit);
        Assert.Equal(Json.Write(Sample.Flat), Json.Write(project.Apply(history.Undo(project)!)));

        var pieces = project.Furniture.Skip(Sample.Flat.Furniture.Count).ToArray();
        // The carpet is too flat to stand out.
        Assert.Equal(invented.Things.Count - 1, pieces.Length);
        foreach (var piece in pieces)
        {
            var points = ReadGlb(File.ReadAllBytes(folder.Asset(piece.Model!))).points;
            var size = points.Aggregate(Vector3.Max) - points.Aggregate(Vector3.Min);
            Assert.Equal(piece.Size.X, size.X, 1e-3);
            Assert.Equal(piece.Size.Y, size.Y, 1e-3);
            Assert.Equal(piece.Size.Z, size.Z, 1e-3);
        }
    }

    /// A chair under the table that the device did not recognise. The home was scaled and the table moved before the user says so.
    [Fact]
    public void A_missed_piece_is_cut_out_of_the_one_it_was_a_part_of()
    {
        const double Scale = 1.1;
        var invented = InventedScan.OneRoom(new(), cell: 0.03f);
        var chair = invented.Things[3];
        var folder = ProjectFolder.Create(Path.Combine(dir, "home"), new Project { Name = "Invented" });
        ProjectFolder.WriteScan(folder.ScanFolder("invented"), invented.Scan with { Furniture = invented.Scan.Furniture.Where(f => f.Id != "thing-3").ToArray() });
        File.WriteAllBytes(Path.Combine(folder.ScanFolder("invented"), Scan.Mesh), PlyBytes(invented.Mesh));
        var project = folder.Load().Apply(Import.Run(folder, "invented"));
        project = project.Apply(Arranging.Scale(project, Scale));
        var count = project.Furniture.Count;
        Assert.Equal(["invented"], Import.Surfaces(folder));

        var place = chair.Place * (float)Scale;
        var marked = Kinds.Missed(project, "chair", new(place.X, 0, place.Z)) with { Position = new(place.X, 0.5, place.Z), Rotation = Rotation.None };
        project = project.Apply(Edit.Of(Change.Add(marked)));
        var edit = Import.Cut(folder, "invented", project, marked.Id)!;
        var after = project.Apply(edit);
        folder.Save(after);
        var found = after.Furniture.Single(f => f.Id == marked.Id);
        output.WriteLine($"{found.Size} instead of {chair.Size * 1.1f}, at {found.Position} instead of {chair.Centre * 1.1f}, {edit.Changes.Count} changes, {count} pieces before");
        Assert.NotNull(found.Model);
        Assert.Equal(chair.Size.Y * Scale, found.Size.Y, 0.06);
        Assert.True(Math.Max(found.Size.X, found.Size.Z) < 0.55, "Only the chair, not the table over it.");
        var table = after.Furniture.Where(f => f.Category == "table").MaxBy(f => f.Size.X)!;
        Assert.Equal(invented.Things[2].Size.X * Scale, table.Size.X, 0.06);
        Assert.Equal(invented.Things[2].Size.Z * Scale, table.Size.Z, 0.06);
        Assert.Equal(chair.Centre.X * Scale, found.Position.X, 0.08);
        Assert.Equal(chair.Centre.Z * Scale, found.Position.Z, 0.08);
        // Whoever had it before has lost it, and the rest is as it was.
        var others = edit.Changes.Where(c => c.Either.Id != marked.Id).Select(c => c.Either).Cast<Furniture>().ToArray();
        Assert.InRange(others.Length, 1, 2);
        Assert.Equal(project.Furniture.Count(f => others.All(o => o.Id != f.Id)), after.Furniture.Count(f => others.All(o => o.Id != f.Id)));
        Assert.Null(Import.Cut(folder, "invented", project.Apply(Edit.Of(Change.Replace(marked, marked with { Position = new(3.3, 1.5, 2.8) }))), marked.Id));
    }

    [Fact]
    public void Furniture_and_shell_are_told_apart_with_and_without_rooms_and_classes()
    {
        Parallel.ForEach(new InventedScan.Faults[] { new(), new(WrongClasses: 1), new(HasRooms: false) }, faults =>
        {
            var invented = InventedScan.OneRoom(faults, cell: 0.03f);
            var split = Splitter.Split(invented.Scan, invented.Mesh);
            var measured = Measured.From(invented, split);
            Assert.True(measured.Right > 0.95, $"{faults}: {measured}");
            Assert.True(measured.ShellInFurniture < 0.02, $"{faults}: {measured}");
            Assert.All(split.Pieces, p => Assert.Equal(0, OpenEdges(p!.Mesh)));
            Assert.Single(split.Rooms);
            Assert.Equal(6, split.Rooms[0].Floor.Count);
        });
    }

    /// A scan of almost nothing still arrives: what the device recognised is there as boxes.
    [Fact]
    public void A_poor_mesh_does_not_stop_the_import()
    {
        var random = new Random(1);
        var points = Enumerable.Range(0, 900).Select(_ => random.NextSingle() * 3).ToArray();
        foreach (var mesh in new Mesh[] { new([], []), new([1, 1, 1], [0, 0, 0]), Triangle, new(points, [.. Enumerable.Range(0, 900).Select(_ => random.Next(300))]) })
            foreach (var rooms in new[] { Sample.Scan.Rooms, [] })
            {
                var folder = ProjectFolder.Create(Path.Combine(dir, Part.NewId()), new Project());
                ProjectFolder.WriteScan(folder.ScanFolder("poor"), Sample.Scan with { Id = "poor", Rooms = rooms, Frames = [] });
                File.WriteAllBytes(Path.Combine(folder.ScanFolder("poor"), Scan.Mesh), PlyBytes(mesh));
                var project = new Project().Apply(Import.Run(folder, "poor"));
                Assert.Contains(project.Furniture, f => f.Category == "sofa");
            }
    }

    /// Off by default: VISTARA_IMPORT_REPORT=<folder> dotnet test measures larger homes and draws them.
    [Fact]
    public void Report()
    {
        if (Environment.GetEnvironmentVariable("VISTARA_IMPORT_REPORT") is not { Length: > 0 } target)
            return;
        Directory.CreateDirectory(target);
        var clock = Stopwatch.StartNew();
        var text = new StringBuilder();
        void Line(string s)
        {
            output.WriteLine(s);
            text.AppendLine(s);
        }
        var cases = new (string name, InventedScan.Faults faults)[]
        {
            ("normal", new()), ("no classes", new(WrongClasses: 1)), ("40 % wrong classes", new(WrongClasses: 0.4f)), ("no rooms", new(HasRooms: false)),
            ("noise x 1.5", new(Noise: 0.012f)), ("boxes twice as bad", new(Shift: 0.08f, Shrink: 0.16f, Turn: 8)), ("rooms 4 cm off", new(Rooms: 0.04f)),
        };
        var runs = cases.SelectMany(c => Enumerable.Range(1, 3).Select(seed => (c.name, c.faults, seed))).ToArray();
        // 8 at a time: each needs some hundred megabytes.
        foreach (var lines in runs.AsParallel().AsOrdered().WithDegreeOfParallelism(8).Select(run =>
        {
            var invented = InventedScan.TwoRooms(run.faults, run.seed);
            var split = Splitter.Split(invented.Scan, invented.Mesh);
            var measured = Measured.From(invented, split);
            return measured.Lines.Concat(run.faults.HasRooms ? [] : split.Rooms.Select(r => $"outline {r.Level:0.00} {r.Height:0.00}: " + string.Join(", ", r.Floor.Select(c => $"{c.X:0.00} {c.Y:0.00}")))).Select(l => "    " + l)
                .Prepend($"{run.name}, seed {run.seed}: {measured}, rooms {split.Rooms.Count}, open edges {split.Pieces.Sum(p => p == null ? 0 : OpenEdges(p.Mesh))}").ToArray();
        }))
            foreach (var line in lines)
                Line(line);
        Line($"cases: {clock.Elapsed.TotalSeconds:0.0} s");

        var two = InventedScan.TwoRooms(new());
        Draw(two, Path.Combine(target, "project"), target);

        Line($"pictures: {clock.Elapsed.TotalSeconds:0.0} s");
        var home = InventedScan.Home(new());
        Line($"home made: {clock.Elapsed.TotalSeconds:0.0} s");
        var folder = ProjectFolder.Create(Path.Combine(target, "home-" + Part.NewId()), new Project());
        ProjectFolder.WriteScan(folder.ScanFolder("invented"), home.Scan);
        File.WriteAllBytes(Path.Combine(folder.ScanFolder("invented"), Scan.Mesh), PlyBytes(home.Mesh));
        var triangles = home.Mesh.Triangles.Length / 3;
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
        var before = Process.GetCurrentProcess().WorkingSet64;
        for (var round = 0; round < 2; round++)
        {
            var most = 0L;
            using var timer = new Timer(_ => most = Math.Max(most, Process.GetCurrentProcess().WorkingSet64), null, 0, 20);
            var watch = Stopwatch.StartNew();
            Import.Run(folder, "invented");
            Line($"home: {triangles} triangles, {watch.Elapsed.TotalSeconds:0.0} s, {(most - before) / 1e6:0} MB on top of {before / 1e6:0} MB");
        }
        Directory.Delete(folder.Path, true);
        File.WriteAllText(Path.Combine(target, "report.txt"), text.ToString());
    }

    static void Draw(InventedScan invented, string path, string target)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, true);
        var folder = ProjectFolder.Create(path, new Project());
        ProjectFolder.WriteScan(folder.ScanFolder("invented"), invented.Scan);
        File.WriteAllBytes(Path.Combine(folder.ScanFolder("invented"), Scan.Mesh), PlyBytes(invented.Mesh));
        var project = folder.Load().Apply(Import.Run(folder, "invented"));

        // The sofa to the window, the dining table away from its chairs.
        var sofa = project.Furniture.First(f => f.Category == "sofa");
        var table = project.Furniture.Where(f => f.Category == "table").OrderByDescending(f => f.Size.X).First();
        var moved = project.Apply(Edit.Of(
            Change.Replace(sofa, sofa with { Position = new(0.55, sofa.Position.Y, 1.7), Rotation = new(0, Math.Sin(Math.PI / 4), 0, Math.Cos(Math.PI / 4)) }),
            Change.Replace(table, table with { Position = new(2.95, table.Position.Y, 1.6), Rotation = new(0, Math.Sin(Math.PI / 4), 0, Math.Cos(Math.PI / 4)) })));

        var views = new (string name, Func<Picture> make)[]
        {
            ("top", () => new(1100, 620) { Eye = new(5, 9, 2.5f), Target = new(5, 0, 2.5f), Span = 10.8f }),
            ("perspective", () => new(1100, 700) { Eye = new(5.6f, 4.4f, -2.2f), Target = new(3, 0.3f, 2.7f), Degrees = 62 }),
            ("behind", () => new(1100, 700) { Eye = new(1.2f, 3.6f, 8.2f), Target = new(3.4f, 0.4f, 2.4f), Degrees = 55 }),
            ("bedroom", () => new(1100, 700) { Eye = new(6.2f, 3.6f, -2), Target = new(8.4f, 0.6f, 2.2f), Degrees = 60 }),
            ("below", () => new(1100, 700) { Eye = new(7, -4.5f, 8), Target = new(4.8f, 0.4f, 2.2f), Degrees = 62 }),
        };
        foreach (var (name, make) in views)
        {
            var scan = make();
            var p = invented.Mesh.Positions;
            Vector3 At(int i) => new(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]);
            for (var i = 0; i < invented.Mesh.Triangles.Length; i += 3)
                scan.Draw(At(invented.Mesh.Triangles[i]), At(invented.Mesh.Triangles[i + 1]), At(invented.Mesh.Triangles[i + 2]), new(0.86f, 0.84f, 0.8f));
            scan.Save(Path.Combine(target, $"before-{name}.png"));
            foreach (var (state, shown) in new[] { ("split", project), ("after", moved) })
            {
                var picture = make();
                Draw(picture, folder, shown);
                picture.Save(Path.Combine(target, $"{state}-{name}.png"));
            }
        }
    }

    static void Draw(Picture picture, ProjectFolder folder, Project project)
    {
        foreach (var room in project.Rooms)
        {
            var y = (float)room.Level;
            Vector3 On(Vec2 c, double height) => new((float)c.X, y + (float)height, (float)c.Y);
            var middle = room.Floor[0];
            for (var i = 0; i < room.Floor.Count; i++)
            {
                var (a, b) = (room.Floor[i], room.Floor[(i + 1) % room.Floor.Count]);
                // Fan from the first corner: right for these rooms, drawn from both sides.
                picture.Draw(On(middle, 0), On(b, 0), On(a, 0), new(0.78f, 0.66f, 0.52f));
                picture.Draw(On(a, 0), On(b, 0), On(b, room.Height), new(0.95f, 0.94f, 0.91f));
                picture.Draw(On(a, 0), On(b, room.Height), On(a, room.Height), new(0.95f, 0.94f, 0.91f));
            }
        }
        Vector3[] colours = [new(0.36f, 0.52f, 0.7f), new(0.85f, 0.55f, 0.35f), new(0.45f, 0.65f, 0.45f), new(0.75f, 0.45f, 0.55f), new(0.6f, 0.5f, 0.75f), new(0.85f, 0.75f, 0.4f), new(0.4f, 0.65f, 0.68f)];
        foreach (var (f, i) in project.Furniture.Select((f, i) => (f, i)))
        {
            var (_, _, points, corners) = ReadGlb(File.ReadAllBytes(folder.Asset(f.Model!)));
            var turn = new Quaternion((float)f.Rotation.X, (float)f.Rotation.Y, (float)f.Rotation.Z, (float)f.Rotation.W);
            var world = points.Select(p => Vector3.Transform(p, turn) + new Vector3((float)f.Position.X, (float)f.Position.Y, (float)f.Position.Z)).ToArray();
            for (var c = 0; c < corners.Length; c += 3)
                picture.Draw(world[corners[c]], world[corners[c + 1]], world[corners[c + 2]], colours[i % colours.Length]);
        }
    }

    static (JObject json, byte[] data, Vector3[] points, int[] corners) ReadGlb(byte[] file)
    {
        Assert.Equal("glTF", Encoding.ASCII.GetString(file, 0, 4));
        Assert.Equal(file.Length, BitConverter.ToInt32(file, 8));
        var length = BitConverter.ToInt32(file, 12);
        Assert.Equal(0, length % 4);
        var json = JObject.Parse(Encoding.UTF8.GetString(file, 20, length));
        var data = file[(28 + length)..];
        Assert.Equal(data.Length, BitConverter.ToInt32(file, 20 + length));
        var primitive = json["meshes"]![0]!["primitives"]![0]!;
        T[] Read<T>(JToken accessor, int size, Func<int, T> read)
        {
            var a = json["accessors"]![(int)accessor]!;
            var from = (int)json["bufferViews"]![(int)a["bufferView"]!]!["byteOffset"]!;
            return [.. Enumerable.Range(0, (int)a["count"]!).Select(i => read(from + i * size))];
        }
        return (json, data,
            Read(primitive["attributes"]!["POSITION"]!, 12, at => new Vector3(BitConverter.ToSingle(data, at), BitConverter.ToSingle(data, at + 4), BitConverter.ToSingle(data, at + 8))),
            Read(primitive["indices"]!, 4, at => BitConverter.ToInt32(data, at)));
    }

    /// Edges that are not used once in each direction.
    static int OpenEdges(Mesh mesh)
    {
        var edges = new Dictionary<(int, int), int>();
        for (var i = 0; i < mesh.Triangles.Length; i++)
        {
            var (a, b) = (mesh.Triangles[i], mesh.Triangles[i % 3 == 2 ? i - 2 : i + 1]);
            var key = a < b ? (a, b) : (b, a);
            edges[key] = edges.GetValueOrDefault(key) + (a < b ? 1 : -1);
        }
        return edges.Values.Count(n => n != 0);
    }

    /// Compares a split with what the generator knows.
    sealed record Measured(double Right, double ShellInFurniture, double ShellShare, double WorstSize, double WorstPosition, int Extra, IReadOnlyList<string> Lines)
    {
        public override string ToString() =>
            $"right {Right:P1}, shell taken {ShellInFurniture:P3} ({ShellShare:P1} of the furniture), worst size {WorstSize:0.0} cm, worst position {WorstPosition:0.0} cm, extra pieces {Extra}";

        public static Measured From(InventedScan invented, Splitter.Result split)
        {
            var areas = new float[invented.Truth.Length];
            var p = invented.Mesh.Positions;
            Vector3 At(int i) => new(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]);
            for (var t = 0; t < areas.Length; t++)
                areas[t] = Vector3.Cross(At(invented.Mesh.Triangles[t * 3 + 1]) - At(invented.Mesh.Triangles[t * 3]), At(invented.Mesh.Triangles[t * 3 + 2]) - At(invented.Mesh.Triangles[t * 3])).Length() / 2;
            var (all, right, shell, taken, furniture) = (0.0, 0.0, 0.0, 0.0, 0.0);
            var given = new Dictionary<(int thing, int owner), double>();
            for (var t = 0; t < areas.Length; t++)
            {
                var truth = invented.Truth[t];
                // A flat carpet is floor.
                if (truth >= 0 && invented.Things[truth].Category == "carpet")
                    truth = -1;
                if (split.Owner[t] >= 0)
                    furniture += areas[t];
                if (truth < 0)
                {
                    shell += areas[t];
                    taken += split.Owner[t] >= 0 ? areas[t] : 0;
                }
                else
                {
                    all += areas[t];
                    given[(truth, split.Owner[t])] = given.GetValueOrDefault((truth, split.Owner[t])) + areas[t];
                }
            }
            var lines = new List<string>();
            var (worstSize, worstPosition, next) = (0.0, 0.0, 0);
            var used = new HashSet<int>();
            for (var i = 0; i < invented.Things.Count; i++)
            {
                var thing = invented.Things[i];
                var index = thing.HasBox ? next++ : given.Where(g => g.Key.thing == i && g.Key.owner >= invented.Scan.Furniture.Count).OrderByDescending(g => g.Value).Select(g => g.Key.owner).FirstOrDefault(-1);
                if (thing.Category == "carpet")
                    continue;
                var total = given.Where(g => g.Key.thing == i).Sum(g => g.Value);
                var own = given.GetValueOrDefault((i, index));
                right += index >= 0 ? own : 0;
                if (index < 0 || split.Pieces[index] is not { } piece)
                {
                    lines.Add($"{thing.Category}: LOST");
                    worstSize = 999;
                    continue;
                }
                used.Add(index);
                var yaw = 2 * Math.Atan2(piece.Rotation.Y, piece.Rotation.W);
                var quarters = (int)Math.Round((yaw - thing.Yaw) / (Math.PI / 2));
                var (sx, sz) = quarters % 2 == 0 ? (piece.Size.X, piece.Size.Z) : (piece.Size.Z, piece.Size.X);
                double[] size = [(sx - thing.Size.X) * 100, (piece.Size.Y - thing.Size.Y) * 100, (sz - thing.Size.Z) * 100];
                var off = (new Vector3((float)piece.Position.X, (float)piece.Position.Y, (float)piece.Position.Z) - thing.Centre) * 100;
                worstSize = Math.Max(worstSize, size.Max(Math.Abs));
                worstPosition = Math.Max(worstPosition, off.Length());
                var others = string.Join(" ", given.Where(g => g.Key.thing == i && g.Key.owner != index && g.Value > total * 0.01).Select(g => $"{g.Key.owner}:{g.Value / total:P0}"));
                lines.Add($"{thing.Category,-8} right {own / total:P1} size {size[0]:0.0} {size[1]:0.0} {size[2]:0.0} position {off.X:0.0} {off.Y:0.0} {off.Z:0.0} turn {(yaw - thing.Yaw - quarters * Math.PI / 2) * 180 / Math.PI:0.0} {others}");
            }
            return new(right / all, taken / shell, taken / furniture, worstSize, worstPosition, Enumerable.Range(0, split.Pieces.Count).Count(i => split.Pieces[i] != null && !used.Contains(i)), lines);
        }
    }
}
