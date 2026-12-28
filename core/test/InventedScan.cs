using System.Numerics;
using Vistara.Core;

/// Makes the scan a phone would bring back from an invented home, and knows what every triangle really is.
///
/// Rooms and furniture are solids in a distance field. Its surface becomes one connected mesh with rounded corners,
/// as the reconstruction of depth images gives it. What no viewpoint can see is missing, vertices are noisy, some classes are wrong,
/// and rooms and boxes are as inexact as those of a phone.
sealed class InventedScan
{
    public sealed record Solid(Vector3 Centre, Vector3 Half, bool Round = false);

    /// Solids in the coordinates of the piece: the origin is on the floor below its centre.
    public sealed record Thing(string Category, Vector3 Place, float Degrees, Solid[] Solids, byte Class = 0, bool HasBox = true)
    {
        public float Yaw => Degrees * MathF.PI / 180;
        public Vector3 Low => Solids.Select(s => s.Centre - s.Half).Aggregate(Vector3.Min);
        public Vector3 High => Solids.Select(s => s.Centre + s.Half).Aggregate(Vector3.Max);
        public Vector3 Size => High - Low;
        public Vector3 Centre => Place + Turn((High + Low) / 2, Yaw);

        public float Distance(Vector3 p)
        {
            var q = Turn(p - Place, -Yaw);
            var best = float.MaxValue;
            foreach (var s in Solids)
            {
                var d = q - s.Centre;
                var e = s.Round ? new Vector3(new Vector2(d.X, d.Z).Length(), MathF.Abs(d.Y), 0) - new Vector3(s.Half.X, s.Half.Y, 0) : Vector3.Abs(d) - s.Half;
                var outside = Vector3.Max(e, Vector3.Zero).Length();
                best = MathF.Min(best, outside > 0 ? outside : s.Round ? MathF.Max(e.X, e.Y) : MathF.Max(e.X, MathF.Max(e.Y, e.Z)));
            }
            return best;
        }
    }

    public static Vector3 Turn(Vector3 v, float yaw) =>
        new(MathF.Cos(yaw) * v.X + MathF.Sin(yaw) * v.Z, v.Y, -MathF.Sin(yaw) * v.X + MathF.Cos(yaw) * v.Z);

    /// What is wrong with the scan. A share of 1 for WrongClasses means that the device has no classes at all.
    public sealed record Faults(float Noise = 0.008f, float WrongClasses = 0.15f, float Shift = 0.04f, float Shrink = 0.08f, float Turn = 4, float Rooms = 0.015f, bool HasRooms = true);

    public required Mesh Mesh { get; init; }
    public required Scan Scan { get; init; }
    /// Per triangle: the index of a thing, or -1 for the shell.
    public required int[] Truth { get; init; }
    public required IReadOnlyList<Thing> Things { get; init; }

    const byte Wall = 1, Floor = 2, Ceiling = 3, Window = 6, Door = 7;

    public static InventedScan Make(IReadOnlyList<Room> rooms, IReadOnlyList<Thing> things, Faults faults, int seed = 1, float cell = 0.025f)
    {
        var random = new Random(seed);
        var corners = rooms.SelectMany(r => r.Floor).ToArray();
        var origin = new Vector3((float)corners.Min(c => c.X) - 0.3f, -0.1f, (float)corners.Min(c => c.Y) - 0.3f);
        var end = new Vector3((float)corners.Max(c => c.X) + 0.3f, (float)rooms.Max(r => r.Height) + 0.1f, (float)corners.Max(c => c.Y) + 0.3f);
        var (nx, ny, nz) = ((int)((end.X - origin.X) / cell) + 1, (int)((end.Y - origin.Y) / cell) + 1, (int)((end.Z - origin.Z) / cell) + 1);
        Vector3 Point(int x, int y, int z) => origin + new Vector3(x, y, z) * cell;

        // Positive in the air.
        var field = new float[nx * ny * nz];
        int At(int x, int y, int z) => (z * ny + y) * nx + x;
        Parallel.For(0, nz, z =>
        {
            for (var x = 0; x < nx; x++)
            {
                var plan = rooms.Select(r => (Plan(r, Point(x, 0, z)), (float)r.Height)).ToArray();
                var openings = Openings(rooms, Point(x, 0, z)).ToArray();
                for (var y = 0; y < ny; y++)
                    field[At(x, y, z)] = Air(plan, openings, Point(x, y, z).Y);
            }
        });
        foreach (var thing in things)
        {
            var reach = new Vector3(thing.Size.X + thing.Size.Z) / 2 + new Vector3(0.15f);
            var (from, to) = ((thing.Centre - reach - origin) / cell, (thing.Centre + reach - origin) / cell);
            Parallel.For(Math.Max(0, (int)from.Z), Math.Min(nz, (int)to.Z + 2), z =>
            {
                for (var y = 0; y < ny; y++)
                    for (var x = Math.Max(0, (int)from.X); x < Math.Min(nx, (int)to.X + 2); x++)
                    {
                        // A smooth minimum rounds inner corners off.
                        ref var a = ref field[At(x, y, z)];
                        var b = thing.Distance(Point(x, y, z));
                        var h = MathF.Max(0.03f - MathF.Abs(a - b), 0);
                        a = MathF.Min(a, b) - h * h / 0.12f;
                    }
            });
        }

        // One vertex per cell that the surface crosses, one square per edge that it crosses.
        var index = new Dictionary<int, int>();
        var points = new List<Vector3>();
        int Vertex(int x, int y, int z)
        {
            if (index.TryGetValue(At(x, y, z), out var known))
                return known;
            var (sum, crossings) = (Vector3.Zero, 0);
            for (var e = 0; e < 12; e++)
            {
                var (axis, u, v) = (e / 4, e & 1, e >> 1 & 1);
                var (ax, ay, az) = axis == 0 ? (0, u, v) : axis == 1 ? (u, 0, v) : (u, v, 0);
                var (bx, by, bz) = axis == 0 ? (1, u, v) : axis == 1 ? (u, 1, v) : (u, v, 1);
                var (a, b) = (field[At(x + ax, y + ay, z + az)], field[At(x + bx, y + by, z + bz)]);
                if (a > 0 == b > 0)
                    continue;
                sum += Vector3.Lerp(Point(x + ax, y + ay, z + az), Point(x + bx, y + by, z + bz), a / (a - b));
                crossings++;
            }
            index[At(x, y, z)] = points.Count;
            points.Add(sum / crossings);
            return points.Count - 1;
        }
        var triangles = new List<int>();
        void Square(bool flip, int a, int b, int c, int d) => triangles.AddRange(flip ? [a, c, b, a, d, c] : [a, b, c, a, c, d]);
        for (var z = 1; z < nz - 1; z++)
            for (var y = 1; y < ny - 1; y++)
                for (var x = 1; x < nx - 1; x++)
                {
                    var here = field[At(x, y, z)] > 0;
                    if (here != field[At(x + 1, y, z)] > 0)
                        Square(here, Vertex(x, y - 1, z - 1), Vertex(x, y, z - 1), Vertex(x, y, z), Vertex(x, y - 1, z));
                    if (here != field[At(x, y + 1, z)] > 0)
                        Square(here, Vertex(x - 1, y, z - 1), Vertex(x - 1, y, z), Vertex(x, y, z), Vertex(x, y, z - 1));
                    if (here != field[At(x, y, z + 1)] > 0)
                        Square(here, Vertex(x - 1, y - 1, z), Vertex(x, y - 1, z), Vertex(x, y, z), Vertex(x - 1, y, z));
                }

        // Viewpoints of somebody who walks through the middle of each room and along its walls.
        var eyes = new List<Vector3>();
        foreach (var r in rooms)
            for (var x = r.Floor.Min(c => c.X) + 0.5; x < r.Floor.Max(c => c.X); x += 0.9)
                for (var z = r.Floor.Min(c => c.Y) + 0.5; z < r.Floor.Max(c => c.Y); z += 0.9)
                {
                    var eye = new Vector3((float)x, 1.45f, (float)z);
                    if (Plan(r, eye) > 0.35f && things.All(t => t.Distance(eye with { Y = 0.5f }) > 0.2f && t.Distance(eye) > 0.2f))
                        eyes.Add(eye);
                }
        bool Seen(Vector3 p, Vector3 normal)
        {
            foreach (var eye in eyes)
            {
                var way = eye - p;
                var length = way.Length();
                if (length > 5 || Vector3.Dot(way, normal) < 0.1f * length)
                    continue;
                var clear = true;
                for (var s = cell * 2; s < length && clear; s += cell)
                {
                    var q = (p + normal * cell + way * (s / length) - origin) / cell;
                    clear = field[At((int)MathF.Round(q.X), (int)MathF.Round(q.Y), (int)MathF.Round(q.Z))] > 0;
                }
                if (clear)
                    return true;
            }
            return false;
        }
        var count = triangles.Count / 3;
        var (normals, truth, classes, visible) = (new Vector3[count], new int[count], new byte[count], new bool[count]);
        Parallel.For(0, count, t =>
        {
            var (a, b, c) = (points[triangles[t * 3]], points[triangles[t * 3 + 1]], points[triangles[t * 3 + 2]]);
            var p = (a + b + c) / 3;
            normals[t] = Unit(Vector3.Cross(b - a, c - a));
            visible[t] = Seen(p, normals[t]);
            truth[t] = -1;
            var nearest = Air([.. rooms.Select(r => (Plan(r, p), (float)r.Height))], [.. Openings(rooms, p)], p.Y);
            for (var i = 0; i < things.Count; i++)
                if (things[i].Distance(p) is var d && d < nearest)
                    (nearest, truth[t]) = (d, i);
            classes[t] = truth[t] >= 0 ? things[truth[t]].Class
                : normals[t].Y > 0.7f ? Floor : normals[t].Y < -0.7f ? Ceiling
                : Openings(rooms, p).Any(o => o.distance > -0.05f) ? rooms.Any(r => Plan(r, p) > -0.02f) ? Wall : Window : Wall;
            // Mistakes come in patches.
            var patch = Noise(p / 0.2f, seed + 7) * 0.5f + 0.5f;
            if (faults.WrongClasses >= 1)
                classes[t] = 0;
            else if (patch < faults.WrongClasses * 1.3f)
                classes[t] = (byte)((int)(Noise(p / 0.4f, seed + 8) * 50 + 50) % 8);
        });

        // Noise along the normal: patches from the depth images, and a little per vertex.
        var push = new Vector3[points.Count];
        for (var h = 0; h < triangles.Count; h++)
            push[triangles[h]] += normals[h / 3];
        var positions = new float[points.Count * 3];
        for (var i = 0; i < points.Count; i++)
        {
            var p = points[i];
            var noise = Noise(p / 0.12f, seed) * 1.6f + Noise(p / 0.6f, seed + 1) * 1.6f + (float)(random.NextDouble() + random.NextDouble() - 1) * 0.8f;
            p += Unit(push[i]) * noise * faults.Noise;
            (positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2]) = (p.X, p.Y, p.Z);
        }
        var kept = Enumerable.Range(0, count).Where(t => visible[t]).ToArray();

        float Off(float most) => ((float)random.NextDouble() * 2 - 1) * most;
        var boxes = things.Select((t, i) => (t, i)).Where(x => x.t.HasBox).Select(x =>
        {
            var size = x.t.Size + new Vector3(0.03f) - new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * (faults.Shrink + 0.03f);
            var turn = x.t.Yaw + Off(faults.Turn) * MathF.PI / 180;
            var place = x.t.Centre + new Vector3(Off(faults.Shift), Off(faults.Shift / 2), Off(faults.Shift));
            return new FoundFurniture
            {
                Id = "thing-" + x.i,
                Category = x.t.Category,
                Position = new(place.X, place.Y, place.Z),
                Rotation = new(0, Math.Sin(turn / 2.0), 0, Math.Cos(turn / 2.0)),
                Size = new(size.X, Math.Max(0.02, size.Y), size.Z),
            };
        }).ToArray();
        return new InventedScan
        {
            Mesh = new Mesh(positions, [.. kept.SelectMany(t => triangles.GetRange(t * 3, 3))], null, [.. kept.Select(t => classes[t])]),
            Truth = [.. kept.Select(t => truth[t])],
            Things = things,
            Scan = new Scan
            {
                Id = "invented",
                HasMesh = true,
                Rooms = faults.HasRooms ? [.. rooms.Select(r => Shifted(r, Off, faults.Rooms))] : [],
                Furniture = boxes,
            },
        };
    }

    /// Zero stays zero: where 2 surfaces touch in a vertex, their normals can cancel out.
    static Vector3 Unit(Vector3 v) => v.LengthSquared() > 1e-16f ? Vector3.Normalize(v) : Vector3.Zero;

    static Room Shifted(Room room, Func<float, float> off, float most)
    {
        var moved = room.Floor.Select(c => new Vec2(c.X + off(most), c.Y + off(most))).ToArray();
        return room with
        {
            Floor = moved,
            Level = off(most * 0.7f),
            Walls = [.. room.Walls.Select((w, i) => w with { Start = moved[i], End = moved[(i + 1) % moved.Length], Openings = [] })],
        };
    }

    /// Distance from the walls, positive in the room.
    static float Plan(Room room, Vector3 p)
    {
        var (inside, nearest) = (false, float.MaxValue);
        for (int i = 0, j = room.Floor.Count - 1; i < room.Floor.Count; j = i++)
        {
            var (a, b) = (new Vector2((float)room.Floor[j].X, (float)room.Floor[j].Y), new Vector2((float)room.Floor[i].X, (float)room.Floor[i].Y));
            if (a.Y > p.Z != b.Y > p.Z && p.X < (b.X - a.X) * (p.Z - a.Y) / (b.Y - a.Y) + a.X)
                inside = !inside;
            var q = new Vector2(p.X, p.Z) - a;
            nearest = MathF.Min(nearest, (q - (b - a) * Math.Clamp(Vector2.Dot(q, b - a) / (b - a).LengthSquared(), 0, 1)).Length());
        }
        return inside ? nearest : -nearest;
    }

    /// Doors lead through the wall, windows are 8 cm deep.
    static IEnumerable<(float distance, float low, float high)> Openings(IReadOnlyList<Room> rooms, Vector3 p)
    {
        foreach (var wall in rooms.SelectMany(r => r.Walls))
            foreach (var o in wall.Openings)
            {
                var start = new Vector2((float)wall.Start.X, (float)wall.Start.Y);
                var along = Vector2.Normalize(new Vector2((float)wall.End.X, (float)wall.End.Y) - start);
                var q = new Vector2(p.X, p.Z) - start;
                var (s, d) = (Vector2.Dot(q, along), MathF.Abs(q.X * along.Y - q.Y * along.X));
                yield return (MathF.Min(MathF.Min(s - (float)o.Offset, (float)(o.Offset + o.Width) - s), (o.Kind == OpeningKind.Window ? 0.08f : 0.14f) - d), (float)o.Sill, (float)(o.Sill + o.Height));
            }
    }

    static float Air((float distance, float height)[] plan, (float distance, float low, float high)[] openings, float y)
    {
        var air = float.MinValue;
        foreach (var (d, height) in plan)
            air = MathF.Max(air, MathF.Min(d, MathF.Min(y, height - y)));
        foreach (var (d, low, high) in openings)
            air = MathF.Max(air, MathF.Min(d, MathF.Min(y - low, high - y)));
        return air;
    }

    /// Smooth noise between -1 and 1.
    static float Noise(Vector3 p, int seed)
    {
        var (x, y, z) = ((int)MathF.Floor(p.X), (int)MathF.Floor(p.Y), (int)MathF.Floor(p.Z));
        var f = p - new Vector3(x, y, z);
        f = f * f * (new Vector3(3) - 2 * f);
        float Corner(int dx, int dy, int dz)
        {
            var h = unchecked((uint)((x + dx) * 374761393 + (y + dy) * 668265263 + (z + dz) * 1274126177 + seed * 974634777));
            h = unchecked((h ^ h >> 13) * 1274126177);
            return (h ^ h >> 16) % 2001 / 1000f - 1;
        }
        float Line(int dy, int dz) => Corner(0, dy, dz) * (1 - f.X) + Corner(1, dy, dz) * f.X;
        float Plane(int dz) => Line(0, dz) * (1 - f.Y) + Line(1, dz) * f.Y;
        return Plane(0) * (1 - f.Z) + Plane(1) * f.Z;
    }

    static Solid Box(float x, float y, float z, float width, float height, float depth) => new(new(x, y + height / 2, z), new Vector3(width, height, depth) / 2);
    static Solid Round(float x, float y, float z, float radius, float height) => new(new(x, y + height / 2, z), new(radius, height / 2, radius), true);

    static Solid[] Legs(float width, float depth, float height, float thick) =>
        [.. from x in new[] { -1, 1 } from z in new[] { -1, 1 } select Box(x * (width - thick) / 2, 0, z * (depth - thick) / 2, thick, height, thick)];

    public static Thing Sofa(float x, float z, float degrees) => new("sofa", new(x, 0, z), degrees,
        [Box(0, 0, 0, 2.1f, 0.42f, 0.9f), Box(0, 0.4f, -0.34f, 2.1f, 0.42f, 0.22f), Box(-0.95f, 0.4f, 0, 0.2f, 0.2f, 0.9f), Box(0.95f, 0.4f, 0, 0.2f, 0.2f, 0.9f)], 5);
    public static Thing Table(float x, float z, float degrees, bool vase = false) => new("table", new(x, 0, z), degrees,
        [Box(0, 0.7f, 0, 1.6f, 0.05f, 0.9f), .. Legs(1.6f, 0.9f, 0.72f, 0.06f), .. vase ? new[] { Round(0.3f, 0.74f, 0.1f, 0.06f, 0.22f), Box(-0.4f, 0.74f, 0, 0.22f, 0.07f, 0.16f) } : []], 4);
    public static Thing CoffeeTable(float x, float z, float degrees) => new("table", new(x, 0, z), degrees,
        [Box(0, 0.38f, 0, 1.1f, 0.05f, 0.6f), .. Legs(1.1f, 0.6f, 0.4f, 0.06f)], 4);
    public static Thing Chair(float x, float z, float degrees) => new("chair", new(x, 0, z), degrees,
        [Box(0, 0.42f, 0, 0.44f, 0.05f, 0.44f), .. Legs(0.44f, 0.44f, 0.44f, 0.045f), Box(0, 0.44f, -0.2f, 0.44f, 0.44f, 0.045f)], 5);
    public static Thing Bed(float x, float z, float degrees) => new("bed", new(x, 0, z), degrees,
        [Box(0, 0.2f, 0, 1.6f, 0.3f, 2.05f), Box(0, 0, -1, 1.6f, 0.95f, 0.06f), .. Legs(1.6f, 2, 0.22f, 0.08f), Box(-0.4f, 0.48f, -0.7f, 0.6f, 0.1f, 0.4f), Box(0.4f, 0.48f, -0.7f, 0.6f, 0.1f, 0.4f)]);
    public static Thing Storage(float x, float z, float degrees, float width, float height, float depth, bool hasBox = true) =>
        new("storage", new(x, 0, z), degrees, [Box(0, 0, 0, width, height, depth)], 0, hasBox);
    public static Thing Shelf(float x, float y, float z, float degrees) => new("shelf", new(x, 0, z), degrees,
        [Box(0, y, 0, 0.9f, 0.04f, 0.25f), Box(-0.2f, y + 0.03f, 0, 0.3f, 0.2f, 0.16f)], 0, false);
    public static Thing Lamp(float x, float z) => new("lamp", new(x, 0, z), 0,
        [Round(0, 0, 0, 0.15f, 0.03f), Round(0, 0, 0, 0.02f, 1.4f), Round(0, 1.25f, 0, 0.2f, 0.3f)], 0, false);
    /// Too flat to stand out of the floor, so it counts as floor.
    public static Thing Carpet(float x, float z) => new("carpet", new(x, 0, z), 0, [Box(0, 0, 0, 2.4f, 0.012f, 1.7f)], Floor, false);

    public static Room Room(string id, params (double x, double z)[] corners) => new()
    {
        Id = id,
        Height = 2.5,
        Floor = [.. corners.Select(c => new Vec2(c.x, c.z))],
        Walls = [.. corners.Select((c, i) => new Wall { Start = new(c.x, c.z), End = new(corners[(i + 1) % corners.Length].x, corners[(i + 1) % corners.Length].z) })],
    };

    static Room With(Room room, int wall, OpeningKind kind, double offset, double width) => room with
    {
        Walls = [.. room.Walls.Select((w, i) => i != wall ? w : w with
        {
            Openings = [.. w.Openings, new() { Kind = kind, Offset = offset, Width = width, Sill = kind == OpeningKind.Window ? 0.9 : 0, Height = kind == OpeningKind.Window ? 1.3 : 2.05 }],
        })],
    };

    /// An L-shaped living room with a dining corner. The sofa stands at the wall, 4 chairs are pushed under the table.
    public static readonly Room Living = With(Room("living", (0, 0), (6, 0), (6, 3), (4, 3), (4, 5), (0, 5)), 5, OpeningKind.Window, 1.5, 1.6);
    public static readonly Thing[] LivingThings =
    [
        Sofa(1.6f, 4.54f, 180),
        CoffeeTable(1.6f, 3.2f, 3),
        Table(4.4f, 1.4f, 0, true),
        Chair(4.05f, 0.92f, 0), Chair(4.8f, 0.9f, 6), Chair(4.0f, 1.9f, 180), Chair(4.75f, 1.92f, 172),
        Storage(2, 0.22f, 0, 1.5f, 0.75f, 0.4f),
        Storage(3.7f, 4.7f, 180, 0.5f, 0.5f, 0.5f, false),
        Shelf(0.9f, 1.4f, 0.13f, 0),
        Lamp(0.4f, 3.3f),
        Carpet(1.7f, 3.1f),
    ];

    /// A bedroom next to it, 12 cm of wall between, joined by a door.
    static readonly Room Bedroom = With(Room("bedroom", (6.12, 0), (10, 0), (10, 4), (6.12, 4)), 3, OpeningKind.Door, 2.2, 0.9);
    static readonly Thing[] BedroomThings =
    [
        Bed(8.4f, 1.04f, 0),
        Storage(7.32f, 0.22f, 0, 0.45f, 0.5f, 0.4f),
        Storage(9.48f, 0.22f, 0, 0.45f, 0.5f, 0.4f, false),
        Storage(8.6f, 3.69f, 180, 2, 2.1f, 0.6f),
    ];

    public static InventedScan OneRoom(Faults faults, int seed = 1, float cell = 0.025f) => Make([Living], LivingThings, faults, seed, cell);
    public static InventedScan TwoRooms(Faults faults, int seed = 1) => Make([Living, Bedroom], [.. LivingThings, .. BedroomThings], faults, seed);

    /// Three of these flats side by side, about 125 square metres.
    public static InventedScan Home(Faults faults, int seed = 1)
    {
        Room Moved(Room r, int i) => r with
        {
            Id = r.Id + i,
            Floor = [.. r.Floor.Select(c => new Vec2(c.X, c.Y + i * 5.2))],
            Walls = [.. r.Walls.Select(w => w with { Start = new(w.Start.X, w.Start.Y + i * 5.2), End = new(w.End.X, w.End.Y + i * 5.2) })],
        };
        return Make([.. Enumerable.Range(0, 3).SelectMany(i => new[] { Moved(Living, i), Moved(Bedroom, i) })],
            [.. Enumerable.Range(0, 3).SelectMany(i => LivingThings.Concat(BedroomThings).Select(t => t with { Place = t.Place + new Vector3(0, 0, i * 5.2f) }))], faults, seed);
    }
}
