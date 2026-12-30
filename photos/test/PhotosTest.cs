using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Vistara.Core;
using Vistara.Photos;
using Xunit;

public sealed class PhotosTest : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("vistara-").FullName;

    public void Dispose() => Directory.Delete(dir, true);

    string In(params string[] path) => Path.Combine([dir, .. path]);

    static Result Run(InventedPhotos photos, string scan, TextWriter? output = null, Measured? distance = null, CancellationToken cancel = default) =>
        new Reconstruction(new Order(photos.Photos, scan) { Colmap = photos.Colmap, Distance = distance, DepthModel = "" }, new Report(output ?? TextWriter.Null), cancel).Run();

    [Fact]
    public void Photos_become_a_scan_that_is_upright_in_metres_and_without_metadata()
    {
        if (OperatingSystem.IsWindows())
            return;
        var photos = new InventedPhotos(dir);
        File.WriteAllBytes(Path.Combine(photos.Photos, "y-broken.jpg"), [0xFF, 0xD8, 0xFF, 0xE0, 0, 9, 1]);
        File.Copy(Path.Combine(photos.Photos, "photo-0003.jpg"), Path.Combine(photos.Photos, "z-copy.jpg"));

        // The long lower edge of a wall, 5 metres, and a pixel of it in 2 photos each.
        var ends = new[] { InventedPhotos.Low with { Z = InventedPhotos.High.Z }, new Vector3(InventedPhotos.High.X, 0, InventedPhotos.High.Z) };
        IReadOnlyList<Mark> Marks(Vector3 place) => [.. Enumerable.Range(0, 24).Select(i => (i, p: photos.See(i, place), z: Vector3.Transform(place - photos.Views[i].Position, Quaternion.Conjugate(photos.Views[i].Turn)).Z))
            .Where(m => m.z > 0 && m.p.X is > 0 and < 640 && m.p.Y is > 0 and < 480).Select(m => new Mark("photo-" + photos.Views[m.i].Name, m.p.X, m.p.Y))];

        var output = new StringWriter();
        var result = Run(photos, In("scan"), output, new Measured(5, [.. ends.Select(Marks)]));
        Assert.Equal(("distance", 26, 24), (result.Scale, result.Photos, result.Placed));
        Assert.Equal([("y-broken.jpg", "broken"), ("z-copy.jpg", "duplicate")], result.Left.Select(l => (l.Photo, l.Reason)));
        Assert.DoesNotContain(dir, output.ToString());

        var scan = ProjectFolder.ReadScan(In("scan"));
        var mesh = Ply.Read(In("scan", "mesh.ply"));
        Vector3[] vertices = [.. mesh.Positions.Chunk(3).Select(p => new Vector3(p[0], p[1], p[2]))];
        var size = vertices.Aggregate(Vector3.Max) - vertices.Aggregate(Vector3.Min);
        Assert.InRange(MathF.Max(size.X, size.Z), 4.9f, 5.1f);
        Assert.InRange(MathF.Min(size.X, size.Z), 3.9f, 4.1f);
        Assert.InRange(size.Y, 2.4f, 2.6f);
        Assert.InRange(vertices.Min(v => v.Y), -0.05f, 0.05f);

        // Faces look into the room, and the classes are where they belong.
        for (var t = 0; t < mesh.Classes!.Length; t += 50)
        {
            var (a, b, c) = (vertices[mesh.Triangles[t * 3]], vertices[mesh.Triangles[t * 3 + 1]], vertices[mesh.Triangles[t * 3 + 2]]);
            var normal = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            if (mesh.Classes[t] == Axes.Floor)
                Assert.True(normal.Y > 0.8f && a.Y < 0.1f);
            if (mesh.Classes[t] == Axes.Ceiling)
                Assert.True(normal.Y < -0.8f && a.Y > 2.4f);
        }
        foreach (var kind in new[] { Axes.Wall, Axes.Floor, Axes.Ceiling })
            Assert.True(mesh.Classes.Count(k => k == kind) > mesh.Classes.Length / 10);

        // Depth and pose of a frame lead to the walls, with the axes scan.json promises.
        Assert.Equal(24, scan.Frames.Count);
        foreach (var frame in scan.Frames)
        {
            var (width, height, depth) = ReadDepth(In("scan", frame.Depth!));
            var turn = new Quaternion((float)frame.Rotation.X, (float)frame.Rotation.Y, (float)frame.Rotation.Z, (float)frame.Rotation.W);
            var z = depth[height / 2 * width + width / 2] / 1000f;
            var (x, y) = ((width / 2 + 0.5) * frame.Width / width, (height / 2 + 0.5) * frame.Height / height);
            var place = new Vector3((float)frame.Position.X, (float)frame.Position.Y, (float)frame.Position.Z)
                + Vector3.Transform(new((float)((x - frame.Center.X) / frame.Focal.X) * z, -(float)((y - frame.Center.Y) / frame.Focal.Y) * z, -z), turn);
            Assert.True(vertices.Min(v => Vector3.Distance(v, place)) < 0.06f);
            Assert.True(Vector3.Transform(Vector3.UnitY, turn).Y > 0.5f);
        }

        foreach (var file in Directory.GetFiles(In("scan"), "*", SearchOption.AllDirectories))
        {
            var text = Encoding.Latin1.GetString(File.ReadAllBytes(file));
            Assert.DoesNotContain("Exif", text);
            Assert.DoesNotContain("SERIAL7", text);
        }
    }

    /// A phone without a depth sensor. No distance is measured here, and the model of COLMAP is turned and in a scale of its own.
    [Fact]
    public void What_the_phone_noted_gives_the_size_and_the_way_up()
    {
        if (OperatingSystem.IsWindows())
            return;
        var photos = new InventedPhotos(dir);
        ProjectFolder.WriteScan(Directory.CreateDirectory(In("phone")).FullName, new Scan
        {
            Id = "phone",
            Frames = [.. photos.Views.Select(v =>
            {
                var turn = v.Turn * new Quaternion(1, 0, 0, 0);
                return new Frame { Photo = "photos/photo-" + v.Name, Position = new(v.Position.X, v.Position.Y, v.Position.Z), Rotation = new(turn.X, turn.Y, turn.Z, turn.W), Width = 640, Height = 480, Focal = new(400, 400), Center = new(320, 240) };
            })],
        });
        var result = new Reconstruction(new Order(photos.Photos, In("scan")) { Colmap = photos.Colmap, DepthModel = "", Places = In("phone") }, new Report(TextWriter.Null), default).Run();
        Assert.Equal(("phone", 24, 24), (result.Scale, result.Photos, result.Placed));

        Vector3[] vertices = [.. Ply.Read(In("scan", "mesh.ply")).Positions.Chunk(3).Select(p => new Vector3(p[0], p[1], p[2]))];
        var size = vertices.Aggregate(Vector3.Max) - vertices.Aggregate(Vector3.Min);
        Assert.InRange(MathF.Max(size.X, size.Z), 4.9f, 5.1f);
        Assert.InRange(MathF.Min(size.X, size.Z), 3.9f, 4.1f);
        Assert.InRange(size.Y, 2.4f, 2.6f);

        // COLMAP is told the same places, seen from the camera.
        var noted = File.ReadAllLines(In("answer", "noted.txt")).Where(l => l != "").Select(l => l.Split(' ')).ToArray();
        Assert.Equal(24, noted.Length);
        foreach (var (line, view) in noted.Zip(photos.Views))
        {
            float At(int i) => float.Parse(line[i], System.Globalization.CultureInfo.InvariantCulture);
            var into = new Quaternion(At(2), At(3), At(4), At(1));
            Assert.True(Vector3.Distance(view.Position, -Vector3.Transform(new(At(5), At(6), At(7)), Quaternion.Conjugate(into))) < 0.001f);
            Assert.True(MathF.Abs(Quaternion.Dot(into, Quaternion.Conjugate(view.Turn))) > 0.9999f);
        }
    }

    [Fact]
    public void What_is_cancelled_leaves_no_scan_and_goes_on_from_there()
    {
        if (OperatingSystem.IsWindows())
            return;
        var photos = new InventedPhotos(dir);
        using var stop = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => Run(photos, In("scan"), new At(@"""step"":""write""", stop.Cancel), cancel: stop.Token));
        Assert.Equal(["work"], Directory.GetFileSystemEntries(In("scan")).Select(Path.GetFileName));
        // The database names the focal lengths of the photos.
        Assert.Empty(Directory.GetFiles(In("scan", "work"), "matches.db*"));

        // Without a mapper it can only end well if it does not start over.
        File.WriteAllText(photos.Colmap, File.ReadAllText(photos.Colmap).Replace("mapper)", "nothing)"));
        Assert.Equal("guess", Run(photos, In("scan")).Scale);
        ProjectFolder.ReadScan(In("scan"));

        Assert.Equal("scan_exists", Assert.Throws<Problem>(() => Run(photos, In("scan"))).Reason);
        Assert.Equal("no_overlap", Assert.Throws<Problem>(() => Run(photos, In("other"))).Reason);
        Assert.Empty(Directory.GetFiles(In("other", "work"), "matches.db*"));
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(In("mine")).FullName, "letter.txt"), "mine");
        Assert.Equal("folder_not_empty", Assert.Throws<Problem>(() => Run(photos, In("mine"))).Reason);
        Assert.Equal("mine", File.ReadAllText(In("mine", "letter.txt")));
    }

    /// Does something once a line with this text is written.
    sealed class At(string text, Action then) : StringWriter
    {
        public override void WriteLine(string? value)
        {
            if (value!.Contains(text))
                then();
        }
    }

    [Fact]
    public void A_photo_loses_its_metadata_and_keeps_its_pixels()
    {
        var random = new Random(1);
        var pixels = new byte[64 * 48 * 3];
        random.NextBytes(pixels);
        new Image(64, 48, pixels).SaveJpeg(In("a.jpg"));
        var plain = File.ReadAllBytes(In("a.jpg"));
        // Phones append a video that has metadata of its own.
        byte[] tagged = [.. InventedPhotos.WithExif(plain, 6), .. InventedPhotos.WithExif(plain, 1)];

        var exif = Exif.Read(tagged);
        Assert.Equal((6, 22 / 43.267), (exif.Orientation, exif.Focal!.Value));
        Assert.Equal((-12.5, 45.25), (exif.Place!.Value.Latitude, exif.Place.Value.Longitude));

        var clean = Jpeg.Strip(tagged);
        Assert.Equal(-1, clean.AsSpan().IndexOf("SERIAL7"u8));
        Assert.Equal(Image.Decode(plain).Pixels, Image.Decode(clean).Pixels);
        // A file that ends early is refused, and nothing in it is trusted.
        for (var i = 0; i < plain.Length + 200; i += 7)
        {
            Exif.Read(tagged[..i]);
            if (i < plain.Length)
                Assert.Throws<FormatException>(() => Image.Decode(plain[..i]));
        }

        // Orientation 6: the left edge of the stored picture is the upper edge of the photo.
        var turned = new Image(3, 2, [1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 6, 6, 6]).Upright(6);
        Assert.Equal((2, 3), (turned.Width, turned.Height));
        Assert.Equal([4, 1, 5, 2, 6, 3], turned.Pixels.Where((_, i) => i % 3 == 0).Select(p => (int)p));
    }

    [Fact]
    public void Places_give_the_scale_outdoors_but_not_in_a_home()
    {
        // A flight of 100 metres in units of 7 metres, 1 place is wrong.
        (Vector3, (double, double, double)) At(float east, float north, float height, double wrong = 0) =>
            (new Vector3(height, -north, east) / 7, (50 + (north + wrong) / 111194.93, 8 + east / (111194.93 * Math.Cos(50 * Math.PI / 180)), 200 + height));
        (Vector3, (double, double, double))[] Flight(float size) => [.. Enumerable.Range(0, 20).Select(i => At(i % 5 * size, i / 5 * size, i % 3 * size / 5, i == 7 ? 60 : 0))];
        var (fit, wide) = Scale.FromPlaces(Flight(25))!.Value;
        Assert.InRange(fit.Scale, 6.9f, 7.1f);
        Assert.True(wide);
        // The height of the model is its X axis.
        Assert.InRange(Vector3.Transform(Vector3.UnitX, fit.Turn).Y, 0.99f, 1);
        Assert.False(Scale.FromPlaces([.. Enumerable.Range(0, 20).Select(i => At(i * 10, i % 2, i % 3))])!.Value.Wide);
        Assert.Null(Scale.FromPlaces(Flight(1)));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "metres": -1, "points": [[], []] }""")]
    [InlineData("""{ "metres": 2, "points": [[{ "photo": "a.jpg", "x": 1, "y": 2 }], [{ "photo": "a.jpg", "x": 1, "y": 2 }]] }""")]
    public void A_wrong_distance_is_refused(string text)
    {
        File.WriteAllText(In("distance.json"), text);
        Assert.Equal("distance_malformed", Assert.Throws<Problem>(() => Measured.Read(In("distance.json"))).Reason);
    }

    [Fact]
    public void Every_code_has_a_text()
    {
        var here = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(here, "texts", "en.json")))
            here = Path.GetDirectoryName(here)!;
        var texts = JsonDocument.Parse(File.ReadAllText(Path.Combine(here, "texts", "en.json"))).RootElement;
        var source = string.Concat(Directory.GetFiles(Path.Combine(here, "photos", "src"), "*.cs").Select(File.ReadAllText));
        foreach (var (pattern, group) in new[] { (@"new Problem\(""(\w+)""", "failed"), (@"Reason = ""(\w+)""", "left"), (@"advice\.Add\(""(\w+)""", "advice"), (@"report\.Step\(""(\w+)""", "step") })
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(source, pattern))
                Assert.True(texts.TryGetProperty($"photos.{group}.{match.Groups[1].Value}", out _), $"photos.{group}.{match.Groups[1].Value}");
    }

    static (int Width, int Height, int[] Millimetres) ReadDepth(string file)
    {
        var png = File.ReadAllBytes(file);
        var (width, height) = (BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
        Assert.Equal((16, 0), (png[24], png[25]));
        var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(33));
        using var zip = new ZLibStream(new MemoryStream(png, 41, length), CompressionMode.Decompress);
        var rows = new byte[height * (1 + width * 2)];
        zip.ReadExactly(rows);
        for (var i = 0; i < rows.Length; i++)
            if (i % (1 + width * 2) != 0 && i > 1 + width * 2)
                rows[i] += rows[i - 1 - width * 2];
        return (width, height, [.. Enumerable.Range(0, width * height).Select(i => BinaryPrimitives.ReadUInt16BigEndian(rows.AsSpan(i / width * (1 + width * 2) + 1 + i % width * 2)))]);
    }
}
