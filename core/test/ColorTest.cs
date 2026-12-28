using System.Numerics;
using BitMiracle.LibJpeg.Classic;
using Vistara.Core;
using Xunit;

public sealed class ColorTest : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("vistara-").FullName;

    public void Dispose() => Directory.Delete(dir, true);

    [Fact]
    public void A_scan_gives_up_its_light_and_keeps_its_colours()
    {
        var world = World.Flat();
        world.Illuminate(0.25f, 24, 4);
        var scan = world.Shoot(dir, 12, 320, 240, new World.Flaws());
        var coloring = new Coloring(scan, dir, world.MeasureAll(0.25f));

        var piece = ColorProof.Pieces(world, 0).ToDictionary(p => p.Name, p => p.Faces);
        var mesh = world.Measure(piece["ceiling"], 0);
        ColoredMesh lit = coloring.Color(mesh, true, 0.02), found = coloring.Color(mesh, false, 0.02);
        Assert.Equal(mesh.Triangles.Length, found.Mesh.Triangles.Length);
        for (var i = 0; i < mesh.Triangles.Length; i++)
            for (var k = 0; k < 3; k++)
                Assert.Equal(mesh.Positions[3 * mesh.Triangles[i] + k], found.Mesh.Positions[3 * found.Mesh.Triangles[i] + k]);
        Assert.All(found.Mesh.Uvs!, uv => Assert.InRange(uv, 0, 1));

        var samples = ColorProof.Compare(world, scan, 0, "", lit, found, 500).Where(s => s.Seen >= 2).ToList();
        double before = ColorProof.Errors(samples, true).Mean, after = ColorProof.Errors(samples, false).Mean;
        Assert.True(after < 6 && after < before, $"Delta E {before:0.0} before, {after:0.0} after");

        // The lamp under the ceiling and the window.
        Assert.Contains(coloring.Lights, l => Math.Abs(l.Position.X - 2.2) < 0.15 && Math.Abs(l.Position.Y - 2.25) < 0.15 && Math.Abs(l.Position.Z - 1.6) < 0.15 && l.Lumen > 400 && l.Lumen < 2500);
        Assert.InRange(Assert.Single(coloring.Windows).Lux, 2000, 8000);

        var materials = coloring.Materials(scan.Rooms);
        Rules.Check(new Project { Rooms = materials.Rooms, Materials = materials.Materials });
        Assert.All(materials.Rooms[0].Walls, w => Assert.NotNull(w.Material));
    }

    [Fact]
    public void Broken_pictures_are_refused()
    {
        var world = World.Flat();
        world.Illuminate(0.5f, 4, 0);
        var scan = world.Shoot(dir, 1, 160, 120, new World.Flaws());
        string photo = Path.Combine(dir, scan.Frames[0].Photo), depth = Path.Combine(dir, scan.Frames[0].Depth!);
        byte[] jpeg = File.ReadAllBytes(photo), png = File.ReadAllBytes(depth);

        void Refused(Scan with) => Assert.Throws<FormatException>(() => new Coloring(with, dir));
        Refused(scan with { Frames = [scan.Frames[0] with { Width = 161 }] });
        Refused(scan with { Frames = [scan.Frames[0] with { Width = 100_000, Height = 100_000 }] });
        foreach (var bytes in new[] { [], jpeg[..(jpeg.Length / 2)], png, new byte[1000] })
        {
            File.WriteAllBytes(photo, bytes);
            Refused(scan);
        }
        File.WriteAllBytes(photo, jpeg);
        // The last one says 8000 x 8000 pixels and holds a few.
        foreach (var bytes in new[] { [], png[..(png.Length / 2)], jpeg, World.WriteDepth(8000, 8000, new ushort[16]) })
        {
            File.WriteAllBytes(depth, bytes);
            Refused(scan);
        }
        Assert.Throws<OperationCanceledException>(() => new Coloring(scan, dir, cancel: new CancellationToken(true)));
    }

    /// VISTARA_COLOR_PROOF=<folder> dotnet test measures a whole room in full quality and leaves the pictures and numbers there.
    [Fact]
    public void Proof()
    {
        if (Environment.GetEnvironmentVariable("VISTARA_COLOR_PROOF") is { Length: > 0 } folder)
            ColorProof.Run(folder);
    }
}

/// Compares textures with the true colours, and lights the room anew to look at them.
static class ColorProof
{
    public sealed record Sample(string Piece, int Seen, Vector3 Truth, Vector3 Lit, Vector3 Found, Vector3 Beside, Vector3 TruthBeside);

    /// Each side of the room and each piece of furniture is a mesh of its own.
    public static IEnumerable<(string Name, List<(World.Box Box, int Face)> Faces)> Pieces(World world, int room)
    {
        var names = new[] { "wall x+", "wall x-", "ceiling", "floor", "wall z+", "wall z-" };
        for (var f = 0; f < 6; f++)
            yield return (names[f], [(world.Rooms[room], f)]);
        foreach (var thing in world.Things[room].GroupBy(b => b.Name))
            yield return (thing.Key, [.. thing.SelectMany(b => Enumerable.Range(0, 6).Select(f => (b, f)))]);
    }

    public static Func<Vector2, Vector3> Texture(byte[] png)
    {
        var (w, h, rgb) = ReadPng(png);
        Vector3 Pixel(int x, int y) => new(World.Linear(rgb[(y * w + x) * 3] / 255f), World.Linear(rgb[(y * w + x) * 3 + 1] / 255f), World.Linear(rgb[(y * w + x) * 3 + 2] / 255f));
        return uv =>
        {
            float x = Math.Clamp(uv.X * w - 0.5f, 0, w - 1.001f), y = Math.Clamp(uv.Y * h - 0.5f, 0, h - 1.001f);
            int i = (int)x, j = (int)y;
            return Vector3.Lerp(Vector3.Lerp(Pixel(i, j), Pixel(i + 1, j), x - i), Vector3.Lerp(Pixel(i, j + 1), Pixel(i + 1, j + 1), x - i), y - j);
        };
    }

    public static List<Sample> Compare(World world, Scan scan, int room, string piece, ColoredMesh lit, ColoredMesh found, int count)
    {
        var (before, after, mesh) = (Texture(lit.Png), Texture(found.Png), found.Mesh);
        Vector3 At(int t, float u, float v)
        {
            Vector3 P(int k) => new(mesh.Positions[3 * mesh.Triangles[t + k]], mesh.Positions[3 * mesh.Triangles[t + k] + 1], mesh.Positions[3 * mesh.Triangles[t + k] + 2]);
            return (1 - u - v) * P(0) + u * P(1) + v * P(2);
        }
        Vector2 Uv(int t, float u, float v)
        {
            Vector2 P(int k) => new(mesh.Uvs![2 * mesh.Triangles[t + k]], mesh.Uvs[2 * mesh.Triangles[t + k] + 1]);
            return (1 - u - v) * P(0) + u * P(1) + v * P(2);
        }
        // All triangles are about 5 cm large, so any of them will do.
        var random = new Random(5);
        var picks = Enumerable.Range(0, count).Select(_ => (T: 3 * random.Next(mesh.Triangles.Length / 3), U: random.NextSingle() / 2, V: random.NextSingle() / 2)).ToArray();
        return picks.AsParallel().AsOrdered().Select(s =>
        {
            Vector3 p = At(s.T, s.U, s.V), n = Vector3.Normalize(Vector3.Cross(At(s.T, 1, 0) - At(s.T, 0, 0), At(s.T, 0, 1) - At(s.T, 0, 0)));
            var (truth, beside) = (world.Truth(room, p, n), world.Truth(room, At(s.T, s.V, s.U), n));
            Vector2 uv = Uv(s.T, s.U, s.V);
            return truth == null || beside == null ? null : new Sample(piece, world.Seen(room, p, n, scan), truth.Value, before(uv), after(uv), after(Uv(s.T, s.V, s.U)), beside.Value);
        }).OfType<Sample>().ToList();
    }

    /// The texture with its light gets the one white balance and brightness that suits it best, the other one gets nothing.
    public static (double Mean, double High) Errors(IReadOnlyList<Sample> samples, bool lit)
    {
        if (samples.Count == 0)
            return (0, 0);
        float Middle(Func<Sample, float> of) => samples.Select(of).Order().ElementAt(samples.Count / 2);
        var best = lit ? new Vector3(Middle(s => s.Truth.X / Math.Max(1e-3f, s.Lit.X)), Middle(s => s.Truth.Y / Math.Max(1e-3f, s.Lit.Y)), Middle(s => s.Truth.Z / Math.Max(1e-3f, s.Lit.Z))) : default;
        return Spread(samples.Select(s => World.DeltaE(s.Truth, lit ? s.Lit * best : s.Found)));
    }

    static (double Mean, double High) Spread(IEnumerable<double> values)
    {
        var all = values.Order().ToArray();
        return all.Length == 0 ? (0, 0) : (all.Average(), all[(int)(all.Length * 0.95)]);
    }

    /// Settings come from the environment, so that one test can measure a small and a large home.
    static int Setting(string name, int usual) => int.TryParse(Environment.GetEnvironmentVariable("VISTARA_COLOR_" + name), out var value) ? value : usual;

    public static void Run(string folder)
    {
        Directory.CreateDirectory(folder);
        using var log = new StreamWriter(Path.Combine(folder, "numbers.txt")) { AutoFlush = true };
        var world = World.Flat(Setting("ROOMS", 1));
        var texel = Setting("TEXEL", 2) / 1000.0;
        if (Setting("SUN", 0) is > 0 and var lux)
            (world.Sun, world.SunLux) = (Vector3.Normalize(new Vector3(0.35f, 0.7f, -0.75f)), lux);
        // Photos of an earlier run are used again.
        if (!File.Exists(Path.Combine(folder, "scan.json")))
        {
            world.Illuminate(0.06f, 80, 6);
            World.WriteJpeg(Path.Combine(folder, "scan.jpg"), Picture(1 / 260f, 5000), 960, 720, 92);
            world.Shoot(folder, Setting("PHOTOS", 60), Setting("WIDTH", 1920), Setting("WIDTH", 1920) * 3 / 4, new World.Flaws(Metadata: Setting("BARE", 0) == 0));
        }
        var scan = ProjectFolder.ReadScan(folder);

        var (watch, process, painting) = (System.Diagnostics.Stopwatch.StartNew(), System.Diagnostics.Process.GetCurrentProcess(), 0.0);
        // Other work on the machine changes the time, but hardly the time of the processor.
        double Busy()
        {
            process.Refresh();
            return process.TotalProcessorTime.TotalSeconds;
        }
        var start = Busy();
        var coloring = new Coloring(scan, folder, world.MeasureAll());
        log.WriteLine($"light: {watch.Elapsed.TotalSeconds:0} s, processor {Busy() - start:0} s");
        foreach (var l in coloring.Lights)
            log.WriteLine($"lamp {l.Position.X:0.00} {l.Position.Y:0.00} {l.Position.Z:0.00}: {l.Lumen} lm, {l.Kelvin} K");
        foreach (var w in coloring.Windows)
            log.WriteLine($"window of {w.Room}: {w.Lux} lx, {w.Kelvin} K");

        var all = new List<Sample>();
        Dictionary<(World.Box, int), World.Paint> colors = [], withLight = [];
        for (var room = 0; room < world.Rooms.Count; room++)
            foreach (var (name, faces) in Pieces(world, room))
            {
                var mesh = world.Measure(faces, name.Contains("wall") || name is "floor" or "ceiling" ? 0 : 0.01f);
                start = Busy();
                var found = coloring.Color(mesh, false, texel);
                painting += Busy() - start;
                var lit = coloring.Color(mesh, true, texel);
                File.WriteAllBytes(Path.Combine(folder, $"{room}-{name}-before.png"), lit.Png);
                File.WriteAllBytes(Path.Combine(folder, $"{room}-{name}-after.png"), found.Png);
                var samples = Compare(world, scan, room, $"{room} {name}", lit, found, 3000);
                Report($"{room} {name}, {found.Seen:P0} in photos", samples);
                all.AddRange(samples);
                if (room > 0)
                    continue;
                foreach (var (key, paint) in world.Read(faces, found.Mesh, Texture(found.Png)))
                    colors[key] = paint;
                foreach (var (key, paint) in world.Read(faces, lit.Mesh, Texture(lit.Png)))
                    withLight[key] = paint;
            }
        Report("all", all);
        start = Busy();
        var materials = coloring.Materials(scan.Rooms);
        log.WriteLine($"textures: processor {painting:0} s, materials: processor {Busy() - start:0} s, memory at most {process.PeakWorkingSet64 >> 20} MB");
        foreach (var m in materials.Materials)
        {
            log.WriteLine($"material {m.Color} {m.TextureSize?.X} {m.TextureSize?.Y}: " + string.Join(", ", materials.Rooms.SelectMany(r => r.Walls.Select((w, i) => (w.Material, $"{r.Id} wall {i}")).Append((r.FloorMaterial, r.Id + " floor")).Append((r.CeilingMaterial, r.Id + " ceiling"))).Where(x => x.Item1 == m.Id).Select(x => x.Item2)));
            if (m.Texture != null)
                File.WriteAllBytes(Path.Combine(folder, $"material-{m.Texture[..8]}.png"), materials.Textures[m.Texture]);
        }

        // An evening with one lamp in another corner. First the truth, then what was found, then the textures that kept their light.
        foreach (var (_, lamp) in world.Lamps)
            lamp.On = false;
        world.Lamps.Add((0, new World.Lamp { Position = new(0.7f, 1.3f, 2.6f), Lumen = 1500, Kelvin = 3200 }));
        (world.SkyLight, world.GroundLight, world.SkyColor, world.SunLux) = (60, 15, 9000, 0);
        foreach (var (name, paints) in new[] { ("truth", null), ("found", colors), ("kept-light", withLight) })
        {
            world.Recolor = paints == null ? null : (box, face, a, b) => paints.TryGetValue((box, face), out var paint) ? paint(a, b) : new Vector3(0.5f);
            world.Illuminate(0.06f, 80, 6);
            World.WriteJpeg(Path.Combine(folder, $"evening-{name}.jpg"), Picture(1 / 110f, 3600), 960, 720, 92);
        }

        byte[] Picture(float exposure, float white) => world.Render(0, World.Look(new(4.3f, 1.6f, 3.3f), new(1.5f, 0.75f, 0.8f), 960, 720), exposure, World.Kelvin(white), 2);

        void Report(string name, List<Sample> samples)
        {
            var seen = samples.Where(s => s.Seen >= 2).ToList();
            var (before, after, hidden) = (Errors(seen, true), Errors(seen, false), Errors([.. samples.Where(s => s.Seen == 0)], false));
            // Neighbours differ by more than the truth where a seam or a border of an old shadow is.
            var seam = Spread(seen.Select(s => Math.Max(0, World.DeltaE(s.Found, s.Beside) - World.DeltaE(s.Truth, s.TruthBeside))));
            log.WriteLine($"{name}: with light {before.Mean:0.0} / {before.High:0.0}, without {after.Mean:0.0} / {after.High:0.0}, hidden {hidden.Mean:0.0} / {hidden.High:0.0}, steps {seam.Mean:0.0} / {seam.High:0.0} ({seen.Count})");
        }
    }

    static (int W, int H, byte[] Rgb) ReadPng(byte[] png)
    {
        int Number(int at) => png[at] << 24 | png[at + 1] << 16 | png[at + 2] << 8 | png[at + 3];
        int w = Number(16), h = Number(20), row = 3 * w;
        var data = new MemoryStream();
        for (var at = 33; at < png.Length; at += Number(at) + 12)
            if (png[at + 4] == 'I' && png[at + 5] == 'D')
                data.Write(png, at + 8, Number(at));
        data.Position = 0;
        var (raw, rgb) = (new byte[(row + 1) * h], new byte[row * h]);
        using var z = new System.IO.Compression.ZLibStream(data, System.IO.Compression.CompressionMode.Decompress);
        z.ReadExactly(raw);
        for (var i = 0; i < rgb.Length; i++)
        {
            // The library writes every row with the filter of Paeth.
            int left = i % row >= 3 ? rgb[i - 3] : 0, up = i >= row ? rgb[i - row] : 0, corner = i % row >= 3 && i >= row ? rgb[i - row - 3] : 0;
            int a = Math.Abs(up - corner), b = Math.Abs(left - corner), c = Math.Abs(left + up - 2 * corner);
            rgb[i] = (byte)(raw[i + i / row + 1] + (a <= b && a <= c ? left : b <= c ? up : corner));
        }
        return (w, h, rgb);
    }
}

/// Renders an invented flat whose colours, lamps and windows are known, with everything a phone gets wrong.
/// Written apart from the library, so that both do not share a mistake.
sealed class World
{
    public const float SkyKelvin = 7000, LampKelvin = 2800;

    public delegate Vector3 Paint(float a, float b);

    /// A box, or the inside of a room when Room is set.
    public sealed class Box
    {
        public string Name = "";
        public Vector3 Center, Half;
        public float Cos = 1, Sin;
        public bool Room;
        public Paint[] Paints = [];
        public Vector3[][] Light = new Vector3[6][];
        public (int W, int H)[] LightSize = new (int, int)[6];

        public Vector3 In(Vector3 v) => new(Cos * v.X - Sin * v.Z, v.Y, Sin * v.X + Cos * v.Z);
        public Vector3 Out(Vector3 v) => new(Cos * v.X + Sin * v.Z, v.Y, -Sin * v.X + Cos * v.Z);
        public (float W, float H) Size(int face) => (2 * Get(Half, Axes(face).A), 2 * Get(Half, Axes(face).B));

        /// Local point of a face, a and b in metres from its corner.
        public Vector3 At(int face, float a, float b)
        {
            var axis = Axes(face);
            var p = new float[3];
            p[face / 2] = face % 2 == 0 ? Get(Half, face / 2) : -Get(Half, face / 2);
            (p[axis.A], p[axis.B]) = (a - Get(Half, axis.A), b - Get(Half, axis.B));
            return Center + Out(new Vector3(p[0], p[1], p[2]));
        }

        public Vector3 Normal(int face)
        {
            var n = new float[3];
            n[face / 2] = (face % 2 == 0 ? 1 : -1) * (Room ? -1 : 1);
            return Out(new Vector3(n[0], n[1], n[2]));
        }

        /// b points up on upright faces.
        public static (int A, int B) Axes(int face) => (face / 2) switch { 0 => (2, 1), 1 => (0, 2), _ => (0, 1) };
        public static float Get(Vector3 v, int i) => i == 0 ? v.X : i == 1 ? v.Y : v.Z;
    }

    public sealed record Opening(int Room, int Face, float A, float B, float W, float H);
    public sealed class Lamp { public Vector3 Position; public float Radius = 0.1f, Lumen = 800, Kelvin = LampKelvin; public bool On = true; }
    public readonly record struct Hit(float T, Box? Box, int Face, float A, float B, int Window, int Lamp);

    public readonly List<Box> Rooms = [];
    public readonly List<List<Box>> Things = [];
    public readonly List<Opening> Windows = [];
    public readonly List<(int Room, Lamp Lamp)> Lamps = [];
    public float SkyLight = 2500, GroundLight = 700, SkyColor = SkyKelvin;
    /// Direction towards the sun, zero without.
    public Vector3 Sun;
    public float SunLux = 0;

    public static float Linear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    public static float Gamma(float c) => c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;
    public static Vector3 Rgb(int hex) => new(Linear((hex >> 16 & 255) / 255f), Linear((hex >> 8 & 255) / 255f), Linear((hex & 255) / 255f));

    /// Colour of a glowing body, green is 1 (fit of Krystek for the locus).
    public static Vector3 Kelvin(float t)
    {
        double u = (0.860117757 + 1.54118254e-4 * t + 1.28641212e-7 * t * t) / (1 + 8.42420235e-4 * t + 7.08145163e-7 * t * t);
        double v = (0.317398726 + 4.22806245e-5 * t + 4.20481691e-8 * t * t) / (1 - 2.89741816e-5 * t + 1.61456053e-7 * t * t);
        double x = 3 * u / (2 * u - 8 * v + 4), y = 2 * v / (2 * u - 8 * v + 4);
        double X = x / y, Z = (1 - x - y) / y;
        var c = new Vector3((float)(3.2406 * X - 1.5372 - 0.4986 * Z), (float)(-0.9689 * X + 1.8758 + 0.0415 * Z), (float)(0.0557 * X - 0.2040 + 1.0570 * Z));
        return Vector3.Max(c, new Vector3(0.001f)) / c.Y;
    }

    static uint Hash(int x, int y, int s)
    {
        var h = (uint)(x * 374761393 + y * 668265263 + s * 1274126177);
        h = (h ^ h >> 13) * 1274126177;
        return h ^ h >> 16;
    }

    static float Random(int x, int y, int s) => Hash(x, y, s) / (float)uint.MaxValue;

    static float Noise(float x, float y, int s)
    {
        int i = (int)MathF.Floor(x), j = (int)MathF.Floor(y);
        float u = x - i, v = y - j;
        (u, v) = (u * u * (3 - 2 * u), v * v * (3 - 2 * v));
        return (Random(i, j, s) * (1 - u) + Random(i + 1, j, s) * u) * (1 - v) + (Random(i, j + 1, s) * (1 - u) + Random(i + 1, j + 1, s) * u) * v;
    }

    public static Paint Plain(int hex) => (_, _) => Rgb(hex);
    public static Paint Cloth(int hex, int seed) => (a, b) => Rgb(hex) * (0.8f + 0.25f * Noise(a * 120, b * 120, seed) + 0.15f * Noise(a * 25, b * 25, seed + 1));
    public static Paint Wood(int hex, float width, float length, int seed) => (a, b) =>
    {
        var row = (int)MathF.Floor(b / width);
        var shift = a + Random(row, 0, seed) * length;
        var board = (int)MathF.Floor(shift / length);
        var tone = 0.8f + 0.35f * Random(row, board, seed + 1);
        var grain = 0.85f + 0.3f * Noise(a * 6 + 50 * row, b * 150, seed + 2);
        float gapB = b - row * width, gapA = shift - board * length;
        return Rgb(hex) * tone * grain * (gapB < 0.003f || gapA < 0.003f ? 0.35f : 1);
    };
    public static Paint Tiles(int hex, int grout, float size, int seed) => (a, b) =>
    {
        int i = (int)MathF.Floor(a / size), j = (int)MathF.Floor(b / size);
        float x = a - i * size, y = b - j * size;
        return x < 0.006f || y < 0.006f ? Rgb(grout) : Rgb(hex) * (0.92f + 0.08f * Random(i, j, seed) + 0.08f * Noise(a * 20, b * 20, seed));
    };
    static readonly int[] Bright = [0xb5382e, 0x2f5d8a, 0xe0b13a, 0x3c7a57, 0xe8e2d4, 0x5a3a63, 0xd97b3a, 0x22262e];
    public static Paint Poster(int seed) => (a, b) =>
    {
        int i = (int)(a / 0.1f), j = (int)(b / 0.12f);
        var inside = MathF.Pow(a % 0.1f - 0.05f, 2) + MathF.Pow(b % 0.12f - 0.06f, 2) < 0.0014f;
        return Rgb(Bright[Hash(i, j, seed + (inside ? 9 : 0)) % 8]);
    };
    static Paint Books(int seed) => (a, b) => b % 0.36f < 0.03f ? Rgb(0xd8d2c6) : Rgb(Bright[Hash((int)(a / 0.045f), (int)(b / 0.36f), seed) % 8]) * (b % 0.36f > 0.28f ? 0.12f : 1);

    /// Rooms of 5.2 x 4.2 m side by side. Every second one has a tiled floor, a pattern and no lamp that is on.
    public static World Flat(int rooms = 1, int wall = 0xf0ece2, int ceiling = 0xf4f2ec)
    {
        var w = new World();
        for (var r = 0; r < rooms; r++)
        {
            var origin = new Vector3(r * 5.4f, 0, 0);
            var even = r % 2 == 0;
            Box Add(string name, float x, float y, float z, float sx, float sy, float sz, Paint paint, float turn = 0, Paint? front = null)
            {
                var box = new Box { Name = name, Center = origin + new Vector3(x, y, z), Half = new Vector3(sx, sy, sz) / 2, Cos = MathF.Cos(turn), Sin = MathF.Sin(turn), Paints = [paint, paint, paint, paint, paint, front ?? paint] };
                w.Things[r].Add(box);
                return box;
            }
            Vector3 wallPaint = Rgb(wall), accent = Rgb(even ? 0x8fa68a : 0xc9a18f);
            var picture = Poster(r + 3);
            Paint Hang(Vector3 paint, float a, float b, float pw, float ph) => (x, y) => x > a && x < a + pw && y > b && y < b + ph ? picture(x - a, y - b) : paint;
            Paint Door(Vector3 paint) => (x, y) => x > 3.2f && x < 4.1f && y < 2.05f ? Rgb(0xd9cdb8) : paint;
            w.Rooms.Add(new Box
            {
                Name = "room",
                Room = true,
                Center = origin + new Vector3(2.6f, 1.25f, 2.1f),
                Half = new Vector3(2.6f, 1.25f, 2.1f),
                Paints = [Door(wallPaint), Hang(wallPaint, 1.6f, 1.1f, 0.6f, 0.8f), Plain(ceiling), even ? Wood(0xb98f63, 0.14f, 1.2f, r) : Tiles(0xc9c4ba, 0x8a857c, 0.3f, r), Hang(accent, 3.6f, 1.2f, 0.7f, 0.7f), Plain(wall)],
            });
            w.Things.Add([]);
            w.Windows.Add(new Opening(r, 5, 1.4f, 0.9f, 1.8f, 1.3f));
            var cloth = Cloth(even ? 0x4f6d8f : 0x8a4b3d, r * 7);
            Add("sofa", 2.4f, 0.22f, 3.6f, 2.0f, 0.44f, 0.9f, cloth);
            Add("sofa", 2.4f, 0.62f, 3.92f, 2.0f, 0.4f, 0.24f, cloth);
            Add("sofa", 1.32f, 0.3f, 3.6f, 0.18f, 0.6f, 0.9f, cloth);
            Add("sofa", 3.48f, 0.3f, 3.6f, 0.18f, 0.6f, 0.9f, cloth);
            var wood = Wood(0x8a5a36, 0.2f, 3, r + 40);
            Add("table", 2.5f, 0.43f, 2.1f, 1.2f, 0.04f, 0.7f, wood, 0.3f);
            foreach (var (x, z) in new[] { (-0.54f, -0.29f), (0.54f, -0.29f), (-0.54f, 0.29f), (0.54f, 0.29f) })
                Add("table", 2.5f + MathF.Cos(0.3f) * x + MathF.Sin(0.3f) * z, 0.205f, 2.1f - MathF.Sin(0.3f) * x + MathF.Cos(0.3f) * z, 0.06f, 0.41f, 0.06f, wood, 0.3f);
            Add("rug", 2.5f, 0.006f, 2.2f, 2.4f, 0.012f, 1.6f, Cloth(0xb7a58a, r * 7 + 3));
            var shelf = Add("shelf", 0.2f, 0.9f, 1.3f, 0.4f, 1.8f, 1.2f, Plain(0xe4ddd0));
            shelf.Paints[0] = Books(r);
            Add("chest", 4.95f, 0.4f, 1.2f, 0.5f, 0.8f, 1.4f, wood);
            Add("lamp", 4.6f, 0.7f, 3.6f, 0.04f, 1.4f, 0.04f, Plain(0x333333));
            w.Lamps.Add((r, new Lamp { Position = origin + new Vector3(4.6f, 1.52f, 3.6f), Radius = 0.12f, Lumen = 900, On = even }));
            w.Lamps.Add((r, new Lamp { Position = origin + new Vector3(2.2f, 2.25f, 1.6f), Radius = 0.1f, Lumen = 1100, Kelvin = 3000, On = even }));
        }
        return w;
    }

    public Hit Trace(int room, Vector3 o, Vector3 d, float far = 100)
    {
        var shell = Rooms[room];
        var best = Cross(shell, o, d, far);
        if (best.Box != null)
            for (var i = 0; i < Windows.Count; i++)
            {
                var x = Windows[i];
                if (x.Room == room && x.Face == best.Face && best.A > x.A && best.A < x.A + x.W && best.B > x.B && best.B < x.B + x.H)
                    best = best with { Window = i };
            }
        foreach (var box in Things[room])
        {
            var hit = Cross(box, o, d, best.T);
            if (hit.Box != null)
                best = hit;
        }
        for (var i = 0; i < Lamps.Count; i++)
            if (Lamps[i].Room == room)
            {
                var to = Lamps[i].Lamp.Position - o;
                var along = Vector3.Dot(to, d);
                var gap = Lamps[i].Lamp.Radius * Lamps[i].Lamp.Radius - (to.LengthSquared() - along * along);
                if (gap > 0 && along - MathF.Sqrt(gap) is var t && t > 0.0005f && t < best.T)
                    best = new Hit(t, null, 0, 0, 0, -1, i);
            }
        return best;
    }

    static Hit Cross(Box box, Vector3 o, Vector3 d, float far)
    {
        o = box.In(o - box.Center);
        d = box.In(d);
        float near = -1e9f, end = 1e9f;
        int nearAxis = 0, endAxis = 0;
        for (var i = 0; i < 3; i++)
        {
            float p = Box.Get(o, i), q = Box.Get(d, i), h = Box.Get(box.Half, i);
            if (MathF.Abs(q) < 1e-9f)
            {
                if (MathF.Abs(p) > h)
                    return new Hit(far, null, 0, 0, 0, -1, -1);
                continue;
            }
            float t1 = (-h - p) / q, t2 = (h - p) / q;
            if (t1 > t2)
                (t1, t2) = (t2, t1);
            if (t1 > near)
                (near, nearAxis) = (t1, i);
            if (t2 < end)
                (end, endAxis) = (t2, i);
        }
        var (t, axis) = box.Room ? (end, endAxis) : (near, nearAxis);
        if (near > end || t < 0.0005f || t >= far)
            return new Hit(far, null, 0, 0, 0, -1, -1);
        var at = o + t * d;
        var face = axis * 2 + (Box.Get(at, axis) > 0 ? 0 : 1);
        var (a, b) = Box.Axes(face);
        return new Hit(t, box, face, Box.Get(at, a) + Box.Get(box.Half, a), Box.Get(at, b) + Box.Get(box.Half, b), -1, -1);
    }

    Vector3 Sky(Vector3 d) => Kelvin(SkyColor) * (d.Y > 0 ? SkyLight * (0.7f + 0.3f * d.Y) : GroundLight);
    static Vector3 Glow(Lamp lamp) => lamp.On ? Kelvin(lamp.Kelvin) * (lamp.Lumen / (4 * MathF.PI * MathF.PI * lamp.Radius * lamp.Radius)) : new Vector3(0);

    /// Light that arrives everywhere, divided by pi, so that colour times this is what a camera sees.
    /// Too few bounces would leave less light than the surfaces give back, and no answer would be right.
    public void Illuminate(float step = 0.05f, int rays = 128, int bounces = 6)
    {
        windowSamples = Math.Min(14, (int)(1 / step));
        for (var bounce = 0; bounce <= bounces; bounce++)
            for (var r = 0; r < Rooms.Count; r++)
                foreach (var box in Things[r].Prepend(Rooms[r]))
                    for (var face = 0; face < 6; face++)
                    {
                        var size = box.Size(face);
                        int w = Math.Max(2, (int)(size.W / step) + 1), h = Math.Max(2, (int)(size.H / step) + 1);
                        var light = new Vector3[w * h];
                        var known = new bool[w * h];
                        var (room, f, first) = (r, face, bounce == 0);
                        Parallel.For(0, h, y =>
                        {
                            for (var x = 0; x < w; x++)
                            {
                                // The same directions everywhere: the light has no noise that a wall would show.
                                var random = new Random(f);
                                var n = box.Normal(f);
                                var p = box.At(f, Math.Clamp(x * size.W / (w - 1), 0.004f, size.W - 0.004f), Math.Clamp(y * size.H / (h - 1), 0.004f, size.H - 0.004f)) + n * 0.002f;
                                if (Things[room].Any(b => Inside(b, p)))
                                    continue;
                                known[y * w + x] = true;
                                light[y * w + x] = first ? Direct(room, p, n, random) : firstLight[(box, f)][y * w + x] + Indirect(room, p, n, rays, random);
                            }
                        });
                        Spread(light, known, w, h);
                        if (first)
                            firstLight[(box, face)] = light;
                        (box.Light[face], box.LightSize[face]) = (light, (w, h));
                    }
    }

    int windowSamples = 14;
    readonly Dictionary<(Box, int), Vector3[]> firstLight = [];

    static bool Inside(Box b, Vector3 p)
    {
        p = Vector3.Abs(b.In(p - b.Center));
        return p.X < b.Half.X && p.Y < b.Half.Y && p.Z < b.Half.Z;
    }

    static void Spread(Vector3[] light, bool[] known, int w, int h)
    {
        for (var more = true; more;)
        {
            more = false;
            var before = (bool[])known.Clone();
            for (var i = 0; i < light.Length; i++)
            {
                if (before[i])
                    continue;
                var (sum, n) = (new Vector3(0), 0);
                foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    int x = i % w + dx, y = i / w + dy;
                    if (x >= 0 && y >= 0 && x < w && y < h && before[y * w + x])
                        (sum, n) = (sum + light[y * w + x], n + 1);
                }
                if (n > 0)
                    (light[i], known[i], more) = (sum / n, true, true);
            }
        }
    }

    Vector3 Direct(int room, Vector3 p, Vector3 n, Random random)
    {
        var sum = new Vector3(0);
        for (var i = 0; i < Windows.Count; i++)
        {
            var win = Windows[i];
            if (win.Room != room)
                continue;
            var side = Math.Max(4, windowSamples);
            var wn = Rooms[room].Normal(win.Face);
            for (var s = 0; s < side * side; s++)
            {
                var q = Rooms[room].At(win.Face, win.A + (s % side + random.NextSingle()) / side * win.W, win.B + (s / side + random.NextSingle()) / side * win.H);
                var d = q - p;
                var length = d.Length();
                d /= length;
                float c1 = Vector3.Dot(n, d), c2 = -Vector3.Dot(wn, d);
                if (c1 > 0 && c2 > 0 && Trace(room, p, d, length + 0.01f).Window == i)
                    sum += Sky(d) * (c1 * c2 / (length * length) * win.W * win.H / (side * side) / MathF.PI);
            }
        }
        for (var i = 0; i < Lamps.Count; i++)
        {
            var (r, lamp) = Lamps[i];
            if (r != room || !lamp.On)
                continue;
            for (var s = 0; s < 24; s++)
            {
                var q = lamp.Position + lamp.Radius * 0.9f * Ball(random);
                var d = q - p;
                var length = d.Length();
                d /= length;
                var c = Vector3.Dot(n, d);
                if (c > 0 && Trace(room, p, d).Lamp == i)
                    sum += Kelvin(lamp.Kelvin) * (lamp.Lumen / (4 * MathF.PI) * c / (length * length) / MathF.PI / 24);
            }
        }
        if (SunLux > 0 && Vector3.Dot(n, Sun) > 0 && Trace(room, p, Sun).Window >= 0)
            sum += Kelvin(5200) * (SunLux * Vector3.Dot(n, Sun) / MathF.PI);
        return sum;
    }

    static Vector3 Ball(Random r)
    {
        float z = 2 * r.NextSingle() - 1, a = 2 * MathF.PI * r.NextSingle(), s = MathF.Sqrt(1 - z * z);
        return new Vector3(s * MathF.Cos(a), z, s * MathF.Sin(a));
    }

    Vector3 Indirect(int room, Vector3 p, Vector3 n, int rays, Random random)
    {
        var sum = new Vector3(0);
        for (var i = 0; i < rays; i++)
        {
            var d = Vector3.Normalize(n * 1.0001f + Ball(random));
            var hit = Trace(room, p, d);
            if (hit.Box != null && hit.Window < 0)
                sum += Surface(hit);
        }
        return sum / rays;
    }

    /// Replaces the true colours, to look at what the import found.
    public Func<Box, int, float, float, Vector3>? Recolor;

    public Vector3 Surface(Hit hit)
    {
        var (w, h) = hit.Box!.LightSize[hit.Face];
        var size = hit.Box.Size(hit.Face);
        float x = Math.Clamp(hit.A / size.W, 0, 1) * (w - 1), y = Math.Clamp(hit.B / size.H, 0, 1) * (h - 1);
        int i = Math.Min((int)x, w - 2), j = Math.Min((int)y, h - 2);
        var light = hit.Box.Light[hit.Face];
        var e = Vector3.Lerp(Vector3.Lerp(light[j * w + i], light[j * w + i + 1], x - i), Vector3.Lerp(light[(j + 1) * w + i], light[(j + 1) * w + i + 1], x - i), y - j);
        return e * (Recolor?.Invoke(hit.Box, hit.Face, hit.A, hit.B) ?? hit.Box.Paints[hit.Face](hit.A, hit.B));
    }

    public Vector3 See(int room, Vector3 o, Vector3 d, out float t)
    {
        var hit = Trace(room, o, d);
        t = hit.T;
        return hit.Lamp >= 0 ? Lamps[hit.Lamp].Lamp.On ? Glow(Lamps[hit.Lamp].Lamp) : new Vector3(30) : hit.Window >= 0 ? Sky(d) : Surface(hit);
    }

    public static Vector3 Ray(Frame f, float x, float y) => Vector3.Transform(new Vector3((x - (float)f.Center.X) / (float)f.Focal.X, -(y - (float)f.Center.Y) / (float)f.Focal.Y, -1), Q(f.Rotation));
    static Quaternion Q(Rotation r) => new((float)r.X, (float)r.Y, (float)r.Z, (float)r.W);
    static Vector3 V(Vec3 v) => new((float)v.X, (float)v.Y, (float)v.Z);

    /// A picture without any flaw of a camera.
    public byte[] Render(int room, Frame f, float exposure, Vector3 white, int samples = 1)
    {
        var rgb = new byte[f.Width * f.Height * 3];
        Parallel.For(0, f.Height, y =>
        {
            for (var x = 0; x < f.Width; x++)
            {
                var c = new Vector3(0);
                for (var s = 0; s < samples * samples; s++)
                    c += Vector3.Min(new Vector3(1), See(room, V(f.Position), Vector3.Normalize(Ray(f, x + (s % samples + 0.5f) / samples, y + (s / samples + 0.5f) / samples)), out _) * exposure / white);
                c /= samples * samples;
                for (var i = 0; i < 3; i++)
                    rgb[(y * f.Width + x) * 3 + i] = (byte)(Gamma(Math.Clamp(Box.Get(c, i), 0, 1)) * 255 + 0.5f);
            }
        });
        return rgb;
    }

    public static Frame Look(Vector3 from, Vector3 to, int width, int height)
    {
        var q = Quaternion.CreateFromRotationMatrix(Matrix4x4.Transpose(Matrix4x4.CreateLookAt(new Vector3(0), to - from, Vector3.UnitY)));
        return new Frame { Position = new(from.X, from.Y, from.Z), Rotation = Turn(q), Width = width, Height = height, Focal = new(width * 0.755, width * 0.755), Center = new(width / 2.0, height / 2.0) };
    }

    static Rotation Turn(Quaternion q)
    {
        q = Quaternion.Normalize(q);
        return new(q.X, q.Y, q.Z, q.W);
    }

    public sealed record Flaws(float Position = 0.01f, float Degrees = 0.5f, float Noise = 1, bool Metadata = true);

    /// Somebody walks around in each room and takes photos.
    public Scan Shoot(string folder, int photos, int width, int height, Flaws flaws, int seed = 1)
    {
        Directory.CreateDirectory(Path.Combine(folder, "photos"));
        Directory.CreateDirectory(Path.Combine(folder, "depth"));
        var random = new Random(seed);
        var frames = new List<Frame>();
        float Bell() => MathF.Sqrt(-2 * MathF.Log(1 - random.NextSingle())) * MathF.Cos(2 * MathF.PI * random.NextSingle());
        for (var i = 0; i < photos; i++)
        {
            var room = i * Rooms.Count / photos;
            var mid = Rooms[room].Center;
            var turn = i * 2.399963f;
            Vector3 from, to;
            for (var tries = 0; ; tries++)
            {
                from = mid + new Vector3(1.75f * MathF.Cos(turn + tries) * (0.5f + 0.5f * random.NextSingle()), 0.05f + 0.45f * random.NextSingle(), 1.3f * MathF.Sin(turn + tries) * (0.5f + 0.5f * random.NextSingle()));
                if (!Things[room].Any(b => Inside(b, from)) && (from - Lamps[room * 2 + 1].Lamp.Position).Length() > 0.6f && (from - Lamps[room * 2].Lamp.Position).Length() > 0.6f)
                    break;
            }
            var away = turn + 2.4f + 1.4f * random.NextSingle();
            to = from + new Vector3(MathF.Cos(away), (i % 4) switch { 0 => -0.9f, 1 => -0.35f, 2 => 0.05f, _ => i % 8 == 3 ? 0.8f : -0.6f }, MathF.Sin(away));
            var truth = Look(from, to, width, height);

            // Automatic exposure and white balance.
            var (log, sum) = (0f, new Vector3(0));
            const int grid = 24;
            for (var s = 0; s < grid * grid; s++)
            {
                var c = See(room, from, Vector3.Normalize(Ray(truth, (s % grid + 0.5f) * width / grid, (s / grid + 0.5f) * height / grid)), out _);
                log += MathF.Log(c.Y + 0.01f);
                sum += Vector3.Min(c, new Vector3(400));
            }
            var gain = 0.2f / MathF.Exp(log / grid / grid);
            var kelvin = 2500f;
            while (kelvin < 7500 && Kelvin(kelvin).X / Kelvin(kelvin).Z > sum.X / sum.Z)
                kelvin += 20;
            kelvin = 4500 + (kelvin - 4500) * 0.7f + 150 * Bell();
            var amount = gain * 252;
            var time = Math.Clamp(amount / 200, 1 / 1000f, 1 / 60f);
            var iso = amount / time;
            var white = Kelvin(kelvin);

            var rgb = new byte[width * height * 3];
            var noise = flaws.Noise * MathF.Sqrt(iso / 200) * 0.006f;
            var start = random.Next();
            Parallel.For(0, height, y =>
            {
                var r = new Random(start + y);
                float Bell2() => MathF.Sqrt(-2 * MathF.Log(1 - r.NextSingle())) * MathF.Cos(2 * MathF.PI * r.NextSingle());
                for (var x = 0; x < width; x++)
                {
                    var c = See(room, from, Vector3.Normalize(Ray(truth, x + 0.5f, y + 0.5f)), out _) * gain / white;
                    for (var k = 0; k < 3; k++)
                    {
                        var v = Box.Get(c, k);
                        v += noise * MathF.Sqrt(Math.Min(v, 1) + 0.02f) * Bell2();
                        rgb[(y * width + x) * 3 + k] = (byte)(Gamma(Math.Clamp(v, 0, 1)) * 255 + 0.5f);
                    }
                }
            });
            const int dw = 256, dh = 192;
            var depth = new ushort[dw * dh];
            for (var y = 0; y < dh; y++)
                for (var x = 0; x < dw; x++)
                {
                    var ray = Ray(truth, (x + 0.5f) * width / dw, (y + 0.5f) * height / dh);
                    See(room, from, Vector3.Normalize(ray), out var t);
                    depth[y * dw + x] = (ushort)Math.Clamp(1000 * (t / ray.Length()) * (1 + 0.004f * flaws.Noise * Bell()), 1, 65535);
                }
            var name = $"{i:0000}";
            WriteJpeg(Path.Combine(folder, "photos", name + ".jpg"), rgb, width, height, 92);
            File.WriteAllBytes(Path.Combine(folder, "depth", name + ".png"), WriteDepth(dw, dh, depth));

            var axis = Vector3.Normalize(new Vector3(Bell(), Bell(), Bell()));
            var wrong = Quaternion.CreateFromAxisAngle(axis, flaws.Degrees * MathF.PI / 180);
            var off = flaws.Position * Vector3.Normalize(new Vector3(Bell(), Bell(), Bell()));
            frames.Add(truth with
            {
                Photo = $"photos/{name}.jpg",
                Depth = $"depth/{name}.png",
                Position = new(from.X + off.X, from.Y + off.Y, from.Z + off.Z),
                Rotation = Turn(wrong * Q(truth.Rotation)),
                Exposure = flaws.Metadata ? time * (1 + 0.02f * Bell()) : null,
                Iso = flaws.Metadata ? iso : null,
                Kelvin = flaws.Metadata ? kelvin + 80 * Bell() : null,
            });
        }
        var scan = new Scan { Id = "invented", Rooms = [.. Rooms.Select((_, r) => Room(r))], Frames = frames };
        ProjectFolder.WriteScan(folder, scan);
        return scan;
    }

    public Room Room(int r)
    {
        var (c, h) = (Rooms[r].Center, Rooms[r].Half);
        float x0 = c.X - h.X, x1 = c.X + h.X, z0 = c.Z - h.Z, z1 = c.Z + h.Z;
        var win = Windows.First(w => w.Room == r);
        return new Room
        {
            Id = $"room-{r}",
            Name = $"Room {r + 1}",
            Floor = [new(x0, z0), new(x1, z0), new(x1, z1), new(x0, z1)],
            Height = 2 * h.Y,
            Walls =
            [
                new() { Start = new(x0, z0), End = new(x1, z0), Openings = [new() { Kind = OpeningKind.Window, Offset = win.A, Sill = win.B, Width = win.W, Height = win.H }] },
                new() { Start = new(x1, z0), End = new(x1, z1), Openings = [new() { Kind = OpeningKind.Door, Offset = 3.2, Width = 0.9, Height = 2.05 }] },
                new() { Start = new(x1, z1), End = new(x0, z1) },
                new() { Start = new(x0, z1), End = new(x0, z0) },
            ],
        };
    }

    /// One face as a grid of 5 cm triangles that waves by a centimetre, as a phone measures it.
    public Mesh Measure(IEnumerable<(Box Box, int Face)> faces, float wave = 0.01f, float step = 0.05f)
    {
        var (points, triangles) = (new List<float>(), new List<int>());
        foreach (var (box, face) in faces)
        {
            var size = box.Size(face);
            int w = Math.Max(1, (int)MathF.Round(size.W / step)), h = Math.Max(1, (int)MathF.Round(size.H / step)), first = points.Count / 3;
            for (var y = 0; y <= h; y++)
                for (var x = 0; x <= w; x++)
                {
                    var p = box.At(face, x * size.W / w, y * size.H / h);
                    p += wave * 2 * new Vector3(Noise(p.X * 9 + p.Y * 7, p.Z * 9, 1) - 0.5f, Noise(p.X * 9, p.Z * 9 + p.Y * 7, 2) - 0.5f, Noise(p.X * 9, p.Z * 9 - p.Y * 7, 3) - 0.5f);
                    points.AddRange([p.X, p.Y, p.Z]);
                }
            var a = box.At(face, 0, 0);
            var flip = Vector3.Dot(Vector3.Cross(box.At(face, 1, 0) - a, box.At(face, 0, 1) - a), box.Normal(face)) < 0;
            foreach (var (x, y) in Cells(box, face, w, h))
            {
                int i = first + y * (w + 1) + x, j = i + 1, k = i + w + 1, l = k + 1;
                triangles.AddRange(flip ? [i, k, j, j, k, l] : [i, j, k, j, l, k]);
            }
        }
        return new Mesh([.. points], [.. triangles]);
    }

    /// The squares of a face, without those in a window.
    IEnumerable<(int X, int Y)> Cells(Box box, int face, int w, int h)
    {
        var size = box.Size(face);
        var windows = box.Room ? Windows.Where(o => o.Face == face && Rooms[o.Room] == box).ToArray() : [];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                float a = (x + 0.5f) * size.W / w, b = (y + 0.5f) * size.H / h;
                if (!windows.Any(o => a > o.A && a < o.A + o.W && b > o.B && b < o.B + o.H))
                    yield return (x, y);
            }
    }

    /// Reads the colours of a measured piece back: for each face what its texture shows at a and b.
    public Dictionary<(Box, int), Paint> Read(IEnumerable<(Box Box, int Face)> faces, Mesh mesh, Func<Vector2, Vector3> texture, float step = 0.05f)
    {
        var (result, next) = (new Dictionary<(Box, int), Paint>(), 0);
        foreach (var (box, face) in faces)
        {
            var size = box.Size(face);
            int w = Math.Max(1, (int)MathF.Round(size.W / step)), h = Math.Max(1, (int)MathF.Round(size.H / step));
            var first = new int[w * h];
            foreach (var (x, y) in Cells(box, face, w, h))
                (first[y * w + x], next) = (next + 1, next + 6);
            result[(box, face)] = (a, b) =>
            {
                float u = Math.Clamp(a / size.W * w, 0, w - 0.001f), v = Math.Clamp(b / size.H * h, 0, h - 0.001f);
                int x = (int)u, y = (int)v, t = first[y * w + x] - 1;
                if (t < 0)
                    return new Vector3(0.5f);
                (u, v) = (u - x, v - y);
                Vector2 Uv(int k) => new(mesh.Uvs![2 * mesh.Triangles[t + k]], mesh.Uvs[2 * mesh.Triangles[t + k] + 1]);
                // The corners of a square are 0 0, 1 0 and 0 1, then 1 0, 1 1 and 0 1. A turned face swaps the last 2 or the outer ones.
                var turned = mesh.Triangles[t + 1] == mesh.Triangles[t + 4] || Same(mesh, mesh.Triangles[t + 1], mesh.Triangles[t + 4]);
                if (u + v <= 1)
                    return texture((1 - u - v) * Uv(0) + u * Uv(turned ? 2 : 1) + v * Uv(turned ? 1 : 2));
                return texture((1 - v) * Uv(3) + (u + v - 1) * Uv(turned ? 5 : 4) + (1 - u) * Uv(turned ? 4 : 5));
            };
        }
        return result;
    }

    static bool Same(Mesh m, int a, int b) => m.Positions[3 * a] == m.Positions[3 * b] && m.Positions[3 * a + 1] == m.Positions[3 * b + 1] && m.Positions[3 * a + 2] == m.Positions[3 * b + 2];

    public Mesh MeasureAll(float step = 0.05f) => Measure(Enumerable.Range(0, Rooms.Count).SelectMany(r => Things[r].Prepend(Rooms[r])).SelectMany(b => Enumerable.Range(0, 6).Select(f => (b, f))), step: step);

    public static void WriteJpeg(string file, byte[] rgb, int width, int height, int quality)
    {
        using var stream = File.Create(file);
        var jpeg = new jpeg_compress_struct(new jpeg_error_mgr());
        jpeg.jpeg_stdio_dest(stream);
        (jpeg.Image_width, jpeg.Image_height, jpeg.Input_components, jpeg.In_color_space) = (width, height, 3, J_COLOR_SPACE.JCS_RGB);
        jpeg.jpeg_set_defaults();
        jpeg.jpeg_set_quality(quality, true);
        jpeg.jpeg_start_compress(true);
        var row = new[] { new byte[width * 3] };
        for (var y = 0; y < height; y++)
        {
            Buffer.BlockCopy(rgb, y * width * 3, row[0], 0, width * 3);
            jpeg.jpeg_write_scanlines(row, 1);
        }
        jpeg.jpeg_finish_compress();
    }

    /// The simplest PNG: rows without a filter.
    public static byte[] WriteDepth(int width, int height, ushort[] depth)
    {
        var raw = new MemoryStream();
        for (var i = 0; i < depth.Length; i++)
        {
            if (i % width == 0)
                raw.WriteByte(0);
            raw.Write([(byte)(depth[i] >> 8), (byte)depth[i]]);
        }
        var data = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(data, System.IO.Compression.CompressionLevel.Fastest, true))
            z.Write(raw.ToArray());
        var file = new MemoryStream();
        file.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        byte[] Number(uint n) => [(byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n];
        void Chunk(string kind, byte[] content)
        {
            byte[] body = [.. System.Text.Encoding.ASCII.GetBytes(kind), .. content];
            var crc = 0xffffffff;
            foreach (var b in body)
            {
                crc ^= b;
                for (var k = 0; k < 8; k++)
                    crc = (crc & 1) != 0 ? 0xedb88320 ^ crc >> 1 : crc >> 1;
            }
            file.Write([.. Number((uint)content.Length), .. body, .. Number(~crc)]);
        }
        Chunk("IHDR", [.. Number((uint)width), .. Number((uint)height), 16, 0, 0, 0, 0]);
        Chunk("IDAT", data.ToArray());
        Chunk("IEND", []);
        return file.ToArray();
    }

    /// The true colour at a point somebody measured, and how many photos show it well.
    public Vector3? Truth(int room, Vector3 p, Vector3 n)
    {
        var (best, color) = (0.05f, (Vector3?)null);
        foreach (var box in Things[room].Prepend(Rooms[room]))
            for (var face = 0; face < 6; face++)
            {
                if (Vector3.Dot(n, box.Normal(face)) < 0.7f)
                    continue;
                var d = p - box.At(face, 0, 0);
                var (a, b) = (Vector3.Dot(d, box.At(face, 1, 0) - box.At(face, 0, 0)), Vector3.Dot(d, box.At(face, 0, 1) - box.At(face, 0, 0)));
                var size = box.Size(face);
                var away = MathF.Abs(Vector3.Dot(d, box.Normal(face)));
                if (away < best && a > 0 && b > 0 && a < size.W && b < size.H)
                    (best, color) = (away, box.Paints[face](a, b));
            }
        return color;
    }

    public int Seen(int room, Vector3 p, Vector3 n, Scan scan) => scan.Frames.Count(f =>
    {
        var from = V(f.Position);
        if (from.X < Rooms[room].Center.X - Rooms[room].Half.X || from.X > Rooms[room].Center.X + Rooms[room].Half.X)
            return false;
        var d = p + 0.03f * n - from;
        var local = Vector3.Transform(d, Quaternion.Conjugate(Q(f.Rotation)));
        float x = (float)(f.Center.X - f.Focal.X * local.X / local.Z), y = (float)(f.Center.Y + f.Focal.Y * local.Y / local.Z);
        return local.Z < 0 && d.Length() < 3.5f && Vector3.Dot(n, d) < -0.35f * d.Length()
            && x > 0.03f * f.Width && y > 0.03f * f.Height && x < 0.97f * f.Width && y < 0.97f * f.Height
            && Trace(room, from, Vector3.Normalize(d)).T > d.Length() - 0.03f;
    });

    /// CIEDE2000.
    public static double DeltaE(Vector3 one, Vector3 two)
    {
        static (double L, double A, double B) Lab(Vector3 c)
        {
            static double F(double t) => t > 216.0 / 24389 ? Math.Cbrt(t) : (24389.0 / 27 * t + 16) / 116;
            double x = F((0.4124564 * c.X + 0.3575761 * c.Y + 0.1804375 * c.Z) / 0.95047), y = F(0.2126729 * c.X + 0.7151522 * c.Y + 0.0721750 * c.Z), z = F((0.0193339 * c.X + 0.1191920 * c.Y + 0.9503041 * c.Z) / 1.08883);
            return (116 * y - 16, 500 * (x - y), 200 * (y - z));
        }
        var (l1, a1, b1) = Lab(one);
        var (l2, a2, b2) = Lab(two);
        double mean = (Math.Sqrt(a1 * a1 + b1 * b1) + Math.Sqrt(a2 * a2 + b2 * b2)) / 2, m7 = Math.Pow(mean, 7), g = 0.5 * (1 - Math.Sqrt(m7 / (m7 + 6103515625)));
        (a1, a2) = (a1 * (1 + g), a2 * (1 + g));
        double c1 = Math.Sqrt(a1 * a1 + b1 * b1), c2 = Math.Sqrt(a2 * a2 + b2 * b2);
        double h1 = (Math.Atan2(b1, a1) * 180 / Math.PI + 360) % 360, h2 = (Math.Atan2(b2, a2) * 180 / Math.PI + 360) % 360;
        double dh = c1 * c2 == 0 ? 0 : (h2 - h1 + 540) % 360 - 180, hm = c1 * c2 == 0 ? h1 + h2 : Math.Abs(h1 - h2) <= 180 ? (h1 + h2) / 2 : (h1 + h2 + 360) / 2 % 360;
        double lm = (l1 + l2) / 2, cm = (c1 + c2) / 2, r = Math.PI / 180;
        double t = 1 - 0.17 * Math.Cos((hm - 30) * r) + 0.24 * Math.Cos(2 * hm * r) + 0.32 * Math.Cos((3 * hm + 6) * r) - 0.20 * Math.Cos((4 * hm - 63) * r);
        double sl = 1 + 0.015 * Math.Pow(lm - 50, 2) / Math.Sqrt(20 + Math.Pow(lm - 50, 2)), sc = 1 + 0.045 * cm, sh = 1 + 0.015 * cm * t;
        double c7 = Math.Pow(cm, 7), rt = -2 * Math.Sqrt(c7 / (c7 + 6103515625)) * Math.Sin(60 * Math.Exp(-Math.Pow((hm - 275) / 25, 2)) * r);
        double dl = (l2 - l1) / sl, dc = (c2 - c1) / sc, dd = 2 * Math.Sqrt(c1 * c2) * Math.Sin(dh / 2 * r) / sh;
        return Math.Sqrt(dl * dl + dc * dc + dd * dd + rt * dc * dd);
    }
}
