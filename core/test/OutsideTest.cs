using System.Numerics;
using Vistara.Core;
using Xunit;

/// A house with a garden that somebody photographs from a drone.
public sealed class OutsideTest : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("vistara-").FullName;

    public void Dispose() => Directory.Delete(home, true);

    sealed record Face(Vector3 A, Vector3 B, Vector3 C, Func<Vector3, Vector3> Paint)
    {
        public Vector3 Normal => Vector3.Normalize(Vector3.Cross(B - A, C - A));
    }

    const float Turned = 0.35f, Ground = -3;
    static readonly Vector3 House = new(7, 0, -4);

    static Vector3 Out(float x, float y, float z) => House + InventedScan.Turn(new(x, y, z), Turned) + new Vector3(0, Ground, 0);

    static List<Face> Scene()
    {
        var faces = new List<Face>();
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Func<Vector3, Vector3> paint) => faces.AddRange([new(a, b, c, paint), new(a, c, d, paint)]);
        void Block(Vector3 low, Vector3 high, Func<Vector3, Vector3> paint)
        {
            Vector3 P(int x, int y, int z) => Out(x == 0 ? low.X : high.X, y == 0 ? low.Y : high.Y, z == 0 ? low.Z : high.Z);
            Quad(P(0, 0, 1), P(1, 0, 1), P(1, 1, 1), P(0, 1, 1), paint);
            Quad(P(1, 0, 0), P(0, 0, 0), P(0, 1, 0), P(1, 1, 0), paint);
            Quad(P(1, 0, 1), P(1, 0, 0), P(1, 1, 0), P(1, 1, 1), paint);
            Quad(P(0, 0, 0), P(0, 0, 1), P(0, 1, 1), P(0, 1, 0), paint);
            Quad(P(0, 1, 1), P(1, 1, 1), P(1, 1, 0), P(0, 1, 0), paint);
        }
        static Vector3 In(Vector3 p) => InventedScan.Turn(p - House - new Vector3(0, Ground, 0), -Turned);
        static float Grain(Vector3 p) => 0.9f + 0.1f * MathF.Sin(p.X * 7 + 2 * MathF.Sin(p.Z * 5)) * MathF.Sin(p.Z * 9);
        Vector3 Plaster(Vector3 p)
        {
            var q = In(p);
            var along = MathF.Abs(MathF.Abs(q.X) - 5) < 0.05f ? q.Z : q.X;
            var isWindow = MathF.Abs(MathF.IEEERemainder(along, 3)) < 0.6f && (q.Y is > 1 and < 2.2f or > 3.6f and < 4.8f);
            return isWindow ? new(0.08f, 0.1f, 0.14f) : new(0.75f, 0.7f, 0.6f);
        }
        Vector3 Tiles(Vector3 p) => new Vector3(0.5f, 0.16f, 0.1f) * (MathF.IEEERemainder(p.Y, 0.3f) > 0 ? 1 : 0.8f);
        Vector3 Leaves(Vector3 p) => new Vector3(0.1f, 0.25f, 0.08f) * Grain(p * 3);
        // The lawn with a path to the door.
        Quad(Out(-18, 0, 16), Out(18, 0, 16), Out(18, 0, -16), Out(-18, 0, -16), p => MathF.Abs(In(p).X) < 0.8f && In(p).Z > 4 ? new(0.45f, 0.43f, 0.4f) : new Vector3(0.2f, 0.35f, 0.1f) * Grain(p));
        // Walls without a lid, then the roof with its gables.
        var from = faces.Count;
        Block(new(-5, 0, -4), new(5, 5.4f, 4), Plaster);
        faces.RemoveRange(from + 8, 2);
        Quad(Out(-5.4f, 5.2f, 4.4f), Out(5.4f, 5.2f, 4.4f), Out(5.4f, 8, 0), Out(-5.4f, 8, 0), Tiles);
        Quad(Out(5.4f, 5.2f, -4.4f), Out(-5.4f, 5.2f, -4.4f), Out(-5.4f, 8, 0), Out(5.4f, 8, 0), Tiles);
        faces.Add(new(Out(5, 5.4f, 4), Out(5, 5.4f, -4), Out(5, 8, 0), Plaster));
        faces.Add(new(Out(-5, 5.4f, -4), Out(-5, 5.4f, 4), Out(-5, 8, 0), Plaster));
        Block(new(-17, 0, -15), new(17, 1.6f, -14.2f), Leaves);
        Block(new(-17, 0, -14), new(-16.2f, 1.6f, 15), Leaves);
        Block(new(10, 1.6f, 6), new(13, 5, 9), Leaves);
        Block(new(11.3f, 0, 7.3f), new(11.7f, 1.6f, 7.7f), p => new(0.25f, 0.17f, 0.1f));
        return faces;
    }

    static (Face Face, float Far)? Hit(IReadOnlyList<Face> faces, Vector3 from, Vector3 way)
    {
        (Face, float)? best = null;
        var far = float.MaxValue;
        foreach (var f in faces)
        {
            var (e1, e2) = (f.B - f.A, f.C - f.A);
            var p = Vector3.Cross(way, e2);
            var det = Vector3.Dot(e1, p);
            if (det < 1e-7f)
                continue;
            var t = from - f.A;
            var u = Vector3.Dot(t, p) / det;
            var q = Vector3.Cross(t, e1);
            var v = Vector3.Dot(way, q) / det;
            var d = Vector3.Dot(e2, q) / det;
            if (u >= 0 && v >= 0 && u + v <= 1 && d > 0.01f && d < far)
                (best, far) = ((f, d), d);
        }
        return best;
    }

    /// Writes mesh.ply, photos and scan.json.
    static void Fly(string folder, string id, int photos, int width, int height, float cell)
    {
        var faces = Scene();
        Directory.CreateDirectory(Path.Combine(folder, "photos"));
        var frames = new List<Frame>();
        var sun = Vector3.Normalize(new Vector3(0.5f, 0.8f, 0.4f));
        for (var i = 0; i < photos; i++)
        {
            var (angle, high) = (i * 2 * MathF.PI / photos * 3, 2.5f + 12f * (i % 3) / 2);
            var from = House + new Vector3(15 * MathF.Cos(angle), Ground + high, 15 * MathF.Sin(angle));
            var frame = World.Look(from, House + new Vector3(0, Ground + 2.5f, 0), width, height) with { Photo = $"photos/{i:0000}.jpg" };
            var rgb = new byte[width * height * 3];
            Parallel.For(0, height, y =>
            {
                for (var x = 0; x < width; x++)
                {
                    var way = Vector3.Normalize(World.Ray(frame, x + 0.5f, y + 0.5f));
                    var light = new Vector3(0.6f, 0.75f, 0.95f);
                    if (Hit(faces, from, way) is { } hit)
                    {
                        var at = from + way * hit.Far;
                        var shines = Vector3.Dot(hit.Face.Normal, sun) is var s && s > 0 && Hit(faces, at + sun * 0.02f, sun) == null ? s : 0;
                        light = hit.Face.Paint(at) * (0.45f + 0.75f * shines);
                    }
                    for (var k = 0; k < 3; k++)
                        rgb[(y * width + x) * 3 + k] = (byte)(MathF.Pow(Math.Clamp(k == 0 ? light.X : k == 1 ? light.Y : light.Z, 0, 1), 1 / 2.2f) * 255 + 0.5f);
                }
            });
            World.WriteJpeg(Path.Combine(folder, frame.Photo), rgb, width, height, 92);
            frames.Add(frame);
        }

        var random = new Random(3);
        var (points, triangles, known) = (new List<Vector3>(), new List<int>(), new Dictionary<Vector3, int>());
        int Point(Vector3 p)
        {
            var key = new Vector3(MathF.Round(p.X, 2), MathF.Round(p.Y, 2), MathF.Round(p.Z, 2));
            if (!known.TryGetValue(key, out var number))
            {
                known[key] = number = points.Count;
                points.Add(p + 0.01f * new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f));
            }
            return number;
        }
        // Something at the horizon that the cameras saw too.
        faces.Add(new(new(300, 0, 0), new(300, 0, 200), new(300, 60, 0), _ => default));
        foreach (var f in faces)
        {
            var steps = Math.Max(1, (int)(Math.Max((f.B - f.A).Length(), Math.Max((f.C - f.A).Length(), (f.C - f.B).Length())) / (f.A.X > 200 ? 20 : cell)));
            Vector3 At(int i, int j) => f.A + (f.B - f.A) * i / steps + (f.C - f.A) * j / steps;
            for (var i = 0; i < steps; i++)
                for (var j = 0; i + j < steps; j++)
                {
                    triangles.AddRange([Point(At(i, j)), Point(At(i + 1, j)), Point(At(i, j + 1))]);
                    if (i + j + 1 < steps)
                        triangles.AddRange([Point(At(i + 1, j)), Point(At(i + 1, j + 1)), Point(At(i, j + 1))]);
                }
        }
        var mesh = new Mesh([.. points.SelectMany(p => new[] { p.X, p.Y, p.Z })], [.. triangles]);
        using (var file = File.Create(Path.Combine(folder, Scan.Mesh)))
            Ply.Write(file, mesh);
        ProjectFolder.WriteScan(folder, new Scan { Id = id, HasMesh = true, Frames = frames });
    }

    [Fact]
    public void The_outside_lies_around_the_rooms()
    {
        var dir = Environment.GetEnvironmentVariable("VISTARA_OUTSIDE");
        if (dir != null)
            Fly(dir, "outside", 60, 1200, 900, 0.12f);
        var folder = ProjectFolder.Create(Path.Combine(home, "project"), new Project());
        Fly(folder.ScanFolder("drone"), "drone", 18, 320, 240, 0.4f);
        var (left, right) = (new Vec2(-4.8, -3.8), new Vec2(4.8, 3.8));
        Vec2[] floor = [left, new(right.X, left.Y), right, new(left.X, right.Y)];
        var project = new Project { Rooms = [new Room { Id = "room", Floor = floor, Height = 2.5, Walls = [.. floor.Select((c, i) => new Wall { Start = c, End = floor[(i + 1) % 4] })] }] };

        var edit = OutsideImport.Run(folder, project, "drone");

        var piece = project.Apply(edit).Furniture.Single();
        Assert.Equal(FurnitureSource.Outside, piece.Source);
        // 36 by 32 metres turned a little, and nothing of the horizon.
        Assert.InRange(piece.Size.X, 36, 47);
        Assert.InRange(piece.Size.Y, 7.9, 8.1);
        // The middle of the house is the middle of the rooms, its walls lie along theirs, and the lawn is a little below the floor.
        var turn = 2 * Math.Atan2(piece.Rotation.Y, piece.Rotation.W);
        Assert.InRange(turn, -Turned - 0.02, -Turned + 0.02);
        Assert.InRange(piece.Position.Y - piece.Size.Y / 2, -0.2, -0.1);
        Assert.InRange(Math.Abs(piece.Position.X) + Math.Abs(piece.Position.Z), 0, 1);
        Assert.True(new FileInfo(folder.Asset(piece.Model!)).Length > 100_000);
        Assert.Empty(Checks.Find(project with { Furniture = [piece] }));
    }

    /// Without places in the photos the scale is guessed for a room, and a house becomes as small as one.
    [Fact]
    public void A_house_that_is_too_small_gets_the_size_of_its_rooms()
    {
        var folder = ProjectFolder.Create(Path.Combine(home, "project"), new Project());
        var dir = folder.ScanFolder("drone");
        Fly(dir, "drone", 9, 160, 120, 0.4f);
        const float Small = 0.15f;
        var mesh = Ply.Read(Path.Combine(dir, Scan.Mesh));
        using (var file = File.Create(Path.Combine(dir, Scan.Mesh)))
            Ply.Write(file, new Mesh([.. mesh.Positions.Select(p => p * Small)], mesh.Triangles));
        var scan = ProjectFolder.ReadScan(dir);
        ProjectFolder.WriteScan(dir, scan with { Frames = [.. scan.Frames.Select(f => f with { Position = new Vec3(f.Position.X * Small, f.Position.Y * Small, f.Position.Z * Small) })] });
        // Their long side goes the other way.
        Vec2[] floor = [new(-3.8, -4.8), new(3.8, -4.8), new(3.8, 4.8), new(-3.8, 4.8)];
        var project = new Project { Rooms = [new Room { Id = "room", Floor = floor, Height = 2.5, Walls = [.. floor.Select((c, i) => new Wall { Start = c, End = floor[(i + 1) % 4] })] }] };

        var piece = project.Apply(OutsideImport.Run(folder, project, "drone")).Furniture.Single();

        // With its roof it is a little longer than the rooms.
        Assert.InRange(piece.Size.Y, 6.8, 8.1);
        Assert.InRange(piece.Size.X, 31, 47);
        Assert.InRange(Math.Abs(2 * Math.Atan2(piece.Rotation.Y, piece.Rotation.W)), Math.PI / 2 - Turned - 0.03, Math.PI / 2 - Turned + 0.03);
        Assert.InRange(piece.Position.Y - piece.Size.Y / 2, -0.2, -0.1);
        Assert.InRange(Math.Abs(piece.Position.X) + Math.Abs(piece.Position.Z), 0, 1);
    }
}
