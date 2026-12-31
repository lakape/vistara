using System.Numerics;
using Vistara.Core;
using Vistara.Photos;
using Xunit;

public sealed class SensorSurfaceTest : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("vistara-").FullName;

    public void Dispose() => Directory.Delete(dir, true);

    // An invented room with a box on the floor that the phone has missed.
    static readonly (Vector3 Low, Vector3 High) Room = (new(0, 0, 0), new(4, 2.5f, 3)), Box = (new(1.5f, 0, 1.2f), new(2.3f, 0.6f, 1.8f));

    /// Where a ray enters or leaves a box, in multiples of the ray.
    static float Hit((Vector3 Low, Vector3 High) box, Vector3 from, Vector3 ray, bool isInside)
    {
        var (a, b) = ((box.Low - from) / ray, (box.High - from) / ray);
        var (near, far) = (Vector3.Min(a, b), Vector3.Max(a, b));
        var (enter, leave) = (MathF.Max(near.X, MathF.Max(near.Y, near.Z)), MathF.Min(far.X, MathF.Min(far.Y, far.Z)));
        return isInside ? leave : enter < leave && enter > 0 ? enter : float.MaxValue;
    }

    static float Off((Vector3 Low, Vector3 High) box, Vector3 p)
    {
        var d = Vector3.Abs(p - (box.Low + box.High) / 2) - (box.High - box.Low) / 2;
        return MathF.Abs(Vector3.Max(d, Vector3.Zero).Length() + MathF.Min(0, MathF.Max(d.X, MathF.Max(d.Y, d.Z))));
    }

    /// Photos around the room, whose depth pictures are written. The phone was wrong about the place of one.
    Frame[] Frames(int wrong)
    {
        Directory.CreateDirectory(Path.Combine(dir, "depth"));
        return [.. Enumerable.Range(0, 12).Select(i =>
        {
            // Around the room and down, so nobody sees the ceiling.
            var turn = Quaternion.CreateFromYawPitchRoll(i * MathF.Tau / 12 + 0.1f, -0.5f, 0);
            var ahead = Vector3.Transform(-Vector3.UnitZ, turn);
            var place = new Vector3(2, 1.5f, 1.5f) - new Vector3(ahead.X, 0, ahead.Z) * 0.9f;
            var depth = new float[128 * 96];
            for (var k = 0; k < depth.Length; k++)
            {
                var ray = Vector3.Transform(new((k % 128 + 0.5f - 64) / 80, -(k / 128 + 0.5f - 48) / 80, -1), turn);
                depth[k] = MathF.Min(Hit(Room, place, ray, true), Hit(Box, place, ray, false));
            }
            Image.SaveDepth(Path.Combine(dir, "depth", $"{i:0000}.png"), 128, 96, depth);
            if (i == wrong)
                place += new Vector3(0.4f, 0.3f, 0);
            return new Frame { Photo = $"photos/{i:0000}.jpg", Depth = $"depth/{i:0000}.png", Position = new(place.X, place.Y, place.Z), Rotation = new(turn.X, turn.Y, turn.Z, turn.W), Width = 640, Height = 480, Focal = new(400, 400), Center = new(320, 240) };
        })];
    }

    static Vector3[] Points(Mesh mesh) => [.. mesh.Positions.Chunk(3).Select(p => new Vector3(p[0], p[1], p[2]))];

    [Fact]
    public void Depth_pictures_give_a_finer_surface_and_the_phone_the_rest()
    {
        var frames = Frames(wrong: 5);
        // Two triangles a side, as coarse as it gets. The front looks into the room.
        var (l, h) = (Room.Low, Room.High);
        float[] corners = [l.X, l.Y, l.Z, h.X, l.Y, l.Z, h.X, l.Y, h.Z, l.X, l.Y, h.Z, l.X, h.Y, l.Z, h.X, h.Y, l.Z, h.X, h.Y, h.Z, l.X, h.Y, h.Z];
        (int[] Corners, byte Class)[] sides = [([0, 3, 2, 1], Axes.Floor), ([4, 5, 6, 7], Axes.Ceiling), ([0, 1, 5, 4], Axes.Wall), ([2, 3, 7, 6], Axes.Wall), ([1, 2, 6, 5], Axes.Wall), ([3, 0, 4, 7], Axes.Wall)];
        var phone = new Mesh(corners, [.. sides.SelectMany(s => new[] { 0, 1, 2, 0, 2, 3 }.Select(i => s.Corners[i]))], null, [.. sides.SelectMany(s => new[] { s.Class, s.Class })]);
        using (var file = File.Create(Path.Combine(dir, Scan.Mesh)))
            Ply.Write(file, phone);
        ProjectFolder.WriteScan(dir, new Scan { Id = "scan", HasMesh = true, Frames = frames });
        var before = File.ReadAllBytes(Path.Combine(dir, Scan.Mesh));

        var mesh = SensorSurface.Make(dir, _ => { }, default);

        Assert.Equal(before, File.ReadAllBytes(Path.Combine(dir, Scan.Mesh)));
        var points = Points(mesh);
        // Nothing beside the walls and the box, not even from the photo in the wrong place.
        Assert.InRange(points.Max(p => MathF.Min(Off(Room, p), Off(Box, p))), 0, 0.06f);
        Assert.True(points.Count(p => MathF.Abs(p.Y - Box.High.Y) < 0.02f && p.X is > 1.6f and < 2.2f && p.Z is > 1.3f and < 1.7f) > 300);
        Assert.True(points.Count(p => p.Y > 2.45f && p.X is > 1 and < 3 && p.Z is > 1 and < 2) > 2000);
        foreach (var kind in new[] { Axes.Wall, Axes.Floor, Axes.Ceiling })
            Assert.True(mesh.Classes!.Count(k => k == kind) > mesh.Classes!.Length / 10);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Where_the_phone_has_no_surface_the_depth_pictures_make_it(bool knowsAnotherRoom)
    {
        using (var file = File.Create(Path.Combine(dir, Scan.Mesh)))
            Ply.Write(file, knowsAnotherRoom ? new Mesh([9, 0, 0, 9, 0, 3, 9, 2, 0], [0, 1, 2], null, [Axes.Wall]) : new Mesh([], [], null, []));
        ProjectFolder.WriteScan(dir, new Scan { Id = "scan", HasMesh = true, Frames = Frames(wrong: -1) });

        var points = Points(SensorSurface.Make(dir, _ => { }, default)).Where(p => p.X < 8).ToArray();

        Assert.InRange(points.Max(p => MathF.Min(Off(Room, p), Off(Box, p))), 0, 0.06f);
        Assert.True(points.Count(p => MathF.Abs(p.Y - Box.High.Y) < 0.02f && p.X is > 1.6f and < 2.2f && p.Z is > 1.3f and < 1.7f) > 300);
        Assert.True(points.Count(p => p.Y < 0.02f) > 2000);
    }

    [Fact]
    public void Without_depth_there_is_nothing_to_build()
    {
        using (var file = File.Create(Path.Combine(dir, Scan.Mesh)))
            Ply.Write(file, new Mesh([0, 0, 0, 1, 0, 0, 0, 1, 0], [0, 1, 2]));
        ProjectFolder.WriteScan(dir, new Scan { Id = "scan", HasMesh = true });
        Assert.Equal("no_surface", Assert.Throws<Problem>(() => SensorSurface.Make(dir, _ => { }, default)).Reason);
    }
}
