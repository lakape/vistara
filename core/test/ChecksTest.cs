using Vistara.Core;
using Xunit;

public sealed class ChecksTest
{
    // 5 x 4 m. The door lies in the left wall, 0.5 to 1.4 m from its start at the lower corner.
    static Room Living(Opening? door = null) => new()
    {
        Id = "living",
        Floor = [new(0, 0), new(5, 0), new(5, 4), new(0, 4)],
        Height = 2.5,
        Walls =
        [
            new() { Start = new(0, 0), End = new(5, 0), Openings = [new() { Kind = OpeningKind.Window, Offset = 1.5, Sill = 0.9, Width = 1.8, Height = 1.3 }] },
            new() { Start = new(5, 0), End = new(5, 4) },
            new() { Start = new(5, 4), End = new(0, 4) },
            new() { Start = new(0, 4), End = new(0, 0), Openings = [door ?? Door] },
        ],
    };

    static readonly Opening Door = new() { Kind = OpeningKind.Door, Offset = 0.5, Width = 0.9, Height = 2.05 };

    // The room behind the left wall, with the same door.
    static Room Hall(Opening door) => new()
    {
        Id = "hall",
        Floor = [new(-2.1, 0), new(-0.1, 0), new(-0.1, 4), new(-2.1, 4)],
        Height = 2.5,
        Walls = [new() { Start = new(-0.1, 0), End = new(-0.1, 4), Openings = [door with { Offset = 4 - door.Offset - door.Width }] }],
    };

    /// From one corner to the opposite one: x, y, z.
    static Furniture Piece(string id, double x0, double y0, double z0, double x1, double y1, double z1, string category = "storage") => new()
    {
        Id = id,
        Category = category,
        Position = new((x0 + x1) / 2, (y0 + y1) / 2, (z0 + z1) / 2),
        Size = new(x1 - x0, y1 - y0, z1 - z0),
    };

    static Furniture Turn(Furniture f, double degrees, double x, double y, double z)
    {
        var half = degrees * Math.PI / 360;
        return f with { Rotation = new(x * Math.Sin(half), y * Math.Sin(half), z * Math.Sin(half), Math.Cos(half)) };
    }

    static Project Of(Room room, params Furniture[] pieces) => new() { Rooms = [room], Furniture = pieces };

    /// The whole home turned about the origin. The findings must not depend on it.
    static Project Turned(Project p, double degrees)
    {
        var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
        Vec2 Flat(Vec2 v) => new(v.X * cos + v.Y * sin, v.Y * cos - v.X * sin);
        Vec3 Place(Vec3 v) => new(v.X * cos + v.Z * sin, v.Y, v.Z * cos - v.X * sin);
        Rotation Way(Rotation r)
        {
            var (w, y) = (Math.Cos(degrees * Math.PI / 360), Math.Sin(degrees * Math.PI / 360));
            return new(w * r.X + y * r.Z, w * r.Y + y * r.W, w * r.Z - y * r.X, w * r.W - y * r.Y);
        }
        return p with
        {
            Rooms = [.. p.Rooms.Select(r => r with
            {
                Floor = [.. r.Floor.Select(Flat)],
                Walls = [.. r.Walls.Select(w => w with { Start = Flat(w.Start), End = Flat(w.End) })],
            })],
            Furniture = [.. p.Furniture.Select(f => f with { Position = Place(f.Position), Rotation = Way(f.Rotation) })],
        };
    }

    static string Show(Finding f) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{f.Kind} {f.Furniture}{(f.Other == null ? "" : "+" + f.Other)}{(f.Wall is { } w && f.Metres > 0.001 ? $" {f.Room}:{w}" : "")} {f.Metres:0.00}{(f.Degrees is { } d ? $" {d:0}°" : "")}");

    static readonly Furniture Shelf = Piece("shelf", 2, 0, 0, 2.4, 2, 3.5);

    public static readonly TheoryData<string, Project, string> Situations = new()
    {
        { "nothing", Of(Living()), "" },
        { "a shelf leaves half a metre to the wall", Of(Living(), Shelf), "NarrowPassage shelf living:2 0.50" },
        { "just too narrow", Of(Living(), Piece("shelf", 2, 0, 0, 2.4, 2, 3.41)), "NarrowPassage shelf living:2 0.59" },
        { "just wide enough", Of(Living(), Piece("shelf", 2, 0, 0, 2.4, 2, 3.4)), "" },
        { "between 2 shelves", Of(Living(), Piece("a", 2, 0, 0, 2.4, 2, 1.7), Piece("b", 2, 0, 2.15, 2.4, 2, 4)), "NarrowPassage a+b 0.45" },
        { "a narrow way beside a wide one", Of(Living(), Piece("shelf", 2, 0, 0.5, 2.4, 2, 3.2)), "" },
        { "2 narrow ways count as the wider one", Of(Living(), Piece("shelf", 2, 0, 0.4, 2.4, 2, 3.5)), "NarrowPassage shelf living:2 0.50" },
        { "a room cut in half", Of(Living(), Piece("shelf", 2, 0, 0, 2.4, 2, 4)), "NarrowPassage shelf 0.00" },
        { "a sofa in front of the door", Of(Living(), Piece("sofa", 0.4, 0, 2, 1.3, 0.8, 4, "sofa")), "NarrowPassage sofa living:3 0.40" },
        { "a sofa against the door", Of(Living(), Piece("sofa", 0, 0, 2, 0.9, 0.8, 4, "sofa")), "NarrowPassage sofa 0.00" },
        { "a sofa at the wall, and nearly", Of(Living(), Piece("sofa", 1, 0, 3.1, 3, 0.8, 4), Piece("chest", 4.4, 0, 1, 4.92, 0.8, 2)), "" },
        { "a bedside table at the bed", Of(Living(), Piece("bed", 1.6, 0, 1.9, 3.2, 0.5, 4, "bed"), Piece("night", 3.23, 0, 3.6, 3.7, 0.5, 4, "table")), "" },
        { "a dead end beside the bed", Of(Living(), Piece("bed", 2.9, 0, 1.9, 4.5, 0.5, 4, "bed")), "" },
        { "a niche behind an armchair", Of(Living(), Turn(Piece("chair", 3.8, 0, 2.8, 4.6, 0.9, 3.6, "chair"), 45, 0, 1, 0)), "" },
        {
            "chairs at a table",
            Of(Living(), Piece("table", 1.8, 0, 1.4, 3.4, 0.75, 2.3, "table"),
                Piece("c1", 1.9, 0, 1, 2.35, 0.9, 1.5, "chair"), Piece("c2", 2.8, 0, 0.9, 3.25, 0.9, 1.4, "chair"),
                Piece("c3", 1.9, 0, 2.2, 2.35, 0.9, 2.7, "chair"), Piece("c4", 2.8, 0, 2.33, 3.25, 0.9, 2.83, "chair")),
            ""
        },
        { "a carpet and a ceiling lamp across the room", Of(Living(), Piece("carpet", 1, 0, 0, 3, 0.01, 4), Piece("lamp", 2, 2.1, 0, 2.4, 2.3, 4, "lamp")), "" },
        { "a shelf on the upper floor", Of(Living(), Piece("shelf", 2, 3, 0, 2.4, 5, 3.5)), "" },
        { "a ladder that leans across", Of(Living(), Turn(Piece("ladder", 2.2, -0.2, 0, 2.25, 2.2, 3.5), 20, 0, 0, 1)), "NarrowPassage ladder living:2 0.50" },

        { "a door with a free way", Of(Living(Door with { Hinge = Hinge.Start, OpensInward = true }), Piece("chest", 1, 0, 2.6, 1.4, 0.8, 3)), "" },
        { "a door hits a chest", Of(Living(Door with { Hinge = Hinge.Start, OpensInward = true }), Piece("chest", 0.5, 0, 2.6, 0.9, 0.8, 3)), "DoorHitsFurniture chest living:3 0.51 35°" },
        { "hinged on the other side", Of(Living(Door with { Hinge = Hinge.End, OpensInward = true }), Piece("chest", 0.5, 0, 2.6, 0.9, 0.8, 3)), "DoorHitsFurniture chest living:3 0.70 51°" },
        { "the first piece stops it", Of(Living(Door with { Hinge = Hinge.Start, OpensInward = true }), Piece("far", 0.75, 0, 3.1, 1, 0.8, 3.4), Piece("near", 0.3, 0, 2.6, 0.5, 0.8, 2.8)), "DoorHitsFurniture near living:3 0.31 20°" },
        { "a cupboard beside the hinge", Of(Living(Door with { Hinge = Hinge.Start, OpensInward = true }), Piece("cupboard", 0, 0, 3.5, 0.6, 2, 4)), "" },
        { "a carpet under and a shelf above the door", Of(Living(Door with { Hinge = Hinge.Start, OpensInward = true }), Piece("carpet", 0, 0, 2, 2, 0.01, 4), Piece("board", 0, 2.1, 2, 0.4, 2.4, 4)), "" },
        { "a sliding door", Of(Living(Door), Piece("chest", 0.5, 0, 2.6, 0.9, 0.8, 3)), "" },
        {
            "a door between 2 rooms counts where it opens",
            new Project
            {
                Rooms = [Living(Door with { Hinge = Hinge.Start }), Hall(Door with { Hinge = Hinge.End, OpensInward = true })],
                Furniture = [Piece("chest", 0.5, 0, 2.6, 0.9, 0.8, 3), Piece("shoes", -1, 0, 2.6, -0.6, 0.8, 3)],
            },
            "DoorHitsFurniture shoes hall:0 0.51 35°"
        },

        { "2 pieces in each other", Of(Living(), Piece("a", 2, 0, 1, 3, 0.8, 2), Piece("b", 2.9, 0, 1, 3.5, 0.8, 2)), "Overlap a+b 0.10" },
        { "side by side", Of(Living(), Piece("a", 2, 0, 1, 3, 0.8, 2), Piece("b", 2.99, 0, 1, 3.5, 0.8, 2)), "" },
        { "turned until it fits", Of(Living(), Piece("a", 1.5, 0, 1, 2.5, 1, 2), Turn(Piece("b", 2.71, 0, 1, 3.71, 1, 2), 45, 0, 1, 0)), "" },
        { "turned and in each other", Of(Living(), Piece("a", 1.5, 0, 1, 2.5, 1, 2), Turn(Piece("b", 2.6, 0, 1, 3.6, 1, 2), 45, 0, 1, 0)), "Overlap a+b 0.11" },
        { "tilted and in each other", Of(Living(), Piece("a", 1.5, 0, 1, 2.5, 1, 2), Turn(Piece("b", 2.6, 0, 1, 3.6, 1, 2), 45, 0, 0, 1)), "Overlap a+b 0.11" },
        { "tilted above a piece", Of(Living(), Piece("a", 1.5, 0, 1, 2.5, 0.5, 2), Turn(Piece("b", 1.8, 0.8, 1, 2.8, 1.4, 2), 20, 0, 0, 1)), "" },
        {
            "a lamp on a table, a cushion on a sofa, a vase in a shelf",
            Of(Living(), Piece("table", 3, 0, 1.4, 4, 0.75, 2, "table"), Piece("lamp", 3.2, 0.73, 1.5, 3.5, 1.2, 1.8, "lamp"),
                Piece("sofa", 1, 0, 3.1, 3, 0.8, 4, "sofa"), Piece("cushion", 1.1, 0.42, 3.3, 1.5, 0.82, 3.7, "cushion"),
                Piece("shelf", 4.6, 0, 2, 5, 2, 3), Piece("vase", 4.7, 1.2, 2.2, 4.9, 1.5, 2.4, "vase")),
            ""
        },

        { "in the wall", Of(Living(), Piece("chest", 4.6, 0, 1, 5.05, 0.8, 2)), "Overlap chest living:1 0.05" },
        { "a turned corner in the wall", Of(Living(), Turn(Piece("chest", 3.9, 0, 1, 4.9, 0.8, 2), 45, 0, 1, 0)), "Overlap chest living:1 0.11" },
        { "on the window sill and in the doorway", Of(Living(), Piece("plant", 2, 0.92, -0.1, 2.3, 1.4, 0.2, "plant"), Piece("mat", -0.2, 0, 2.7, 0.4, 0.05, 3.4)), "" },
        { "below the window", Of(Living(), Piece("radiator", 2, 0.1, -0.1, 3, 0.7, 0.1)), "Overlap radiator living:0 0.10" },
    };

    [Theory]
    [MemberData(nameof(Situations))]
    public void Problems_are_found_and_nothing_else(string situation, Project project, string expected)
    {
        foreach (var degrees in new[] { 0, 30, 90, 217.3 })
            Assert.Equal((situation, degrees, expected), (situation, degrees, string.Join(", ", Checks.Find(Turned(project, degrees)).Select(Show))));
    }

    [Fact]
    public void A_finding_shows_its_place()
    {
        static void At(double x, double y, double z, Project project)
        {
            var place = Checks.Find(project).Single().Place;
            Assert.Equal((x, y, z), (Math.Round(place.X, 2), Math.Round(place.Y, 2), Math.Round(place.Z, 2)));
        }
        At(2.2, 0, 3.75, Of(Living(), Shelf));
        At(0.5, 0, 2.78, Of(Living(Door with { Hinge = Hinge.Start, OpensInward = true }), Piece("chest", 0.5, 0, 2.6, 0.9, 0.8, 3)));
        At(2.95, 0.4, 1.5, Of(Living(), Piece("a", 2, 0, 1, 3, 0.8, 2), Piece("b", 2.9, 0, 1, 3.5, 0.8, 2)));
    }

    [Fact]
    public void A_check_while_dragging_leaves_no_garbage()
    {
        var project = Of(Living(), [.. Enumerable.Range(0, 50).Select(i => Piece("p" + i, 0.1 + i % 10 * 0.48, 0, 0.1 + i / 10 * 0.75, 0.2 + i % 10 * 0.48, 0.8, 0.2 + i / 10 * 0.75))]);
        // Only what it reports, about 200 bytes each.
        var most = 200 * (1 + Checks.Find(project).Count);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Checks.Find(project);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, most);
    }

    [Fact]
    public void The_tape_measure_goes_from_surface_to_surface()
    {
        static void Is(double metres, Vec3 from, Vec3 to, Distance distance)
        {
            Assert.Equal(metres, distance.Metres, 6);
            foreach (var (a, b) in new[] { (from, distance.From), (to, distance.To) })
                Assert.True(Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) + Math.Abs(a.Z - b.Z) < 1e-6, $"{b} is not {a}");
        }
        var a = Piece("a", 1, 0, 1, 2, 1, 2);
        Is(0.5, new(2, 0.5, 1.5), new(2.5, 0.5, 1.5), Measure.Between(a, Piece("b", 2.5, 0, 1, 3, 1, 2)));
        Is(0.5, new(2, 1, 2), new(2.3, 1, 2.4), Measure.Between(a, Piece("b", 2.3, 1, 2.4, 3, 2, 3)));
        // The edge of a piece standing on its edge.
        Is(1.1 - Math.Sqrt(0.5), new(2, 0.5, 1.5), new(3.1 - Math.Sqrt(0.5), 0.5, 1.5), Measure.Between(a, Turn(Piece("b", 2.6, 0, 1, 3.6, 1, 2), 45, 0, 0, 1)));
        Is(0, new(1.95, 0.5, 1.5), new(1.95, 0.5, 1.5), Measure.Between(a, Piece("b", 1.9, 0, 1, 3, 1, 2)));
        Is(3, new(2, 0.5, 1.5), new(5, 0.5, 1.5), Measure.Between(a, Living(), Living().Walls[1]));
    }

    // NASA JPL Horizons, https://ssd.jpl.nasa.gov/horizons: apparent azimuth and elevation of the sun with refraction.
    [Theory]
    [InlineData(52, 0, "2026-06-21T12:00", 1, 151.594, 59.089)]
    [InlineData(52, 0, "2026-12-21T15:30", 0, 227.111, 1.848)]
    [InlineData(41, -74, "2026-03-20T09:00", -4, 110.116, 21.584)]
    [InlineData(41, -74, "2026-10-15T18:35", -4, 262.262, -3.857)]
    [InlineData(64, -22, "2026-06-21T23:30", 0, 332.710, 0.933)]
    [InlineData(0, -78, "2026-09-23T12:00", -5, 104.312, 88.891)]
    [InlineData(36, 140, "2026-11-05T09:00", 9, 140.143, 28.259)]
    [InlineData(-34, 151, "2026-12-22T09:00", 11, 94.542, 38.268)]
    [InlineData(-34, 151, "2026-06-21T13:00", 10, 343.364, 30.711)]
    [InlineData(-34, 18, "2027-04-10T17:45", 2, 285.797, 8.690)]
    [InlineData(-55, -68, "2026-08-01T18:00", -3, 300.017, -0.721)]
    [InlineData(-23, -43, "2026-01-15T12:00", -3, 9.728, 88.018)]
    public void The_sun_stands_where_it_was_published(int latitude, int longitude, string time, double offset, double azimuth, double height)
    {
        foreach (var north in new[] { 0, 90, -200 })
        {
            var sun = Sun.At(new Daylight { Latitude = latitude, Longitude = longitude, Time = time, UtcOffset = offset, North = north });
            var (bearing, up) = ((azimuth + north) * Math.PI / 180, height * Math.PI / 180);
            var expected = new Vec3(Math.Sin(bearing) * Math.Cos(up), Math.Sin(up), -Math.Cos(bearing) * Math.Cos(up));
            var error = Math.Sqrt(Math.Pow(sun.Direction.X - expected.X, 2) + Math.Pow(sun.Direction.Y - expected.Y, 2) + Math.Pow(sun.Direction.Z - expected.Z, 2)) * 180 / Math.PI;
            Assert.InRange(error, 0, 0.1);
            Assert.Equal(height, sun.Height, 0.1);
        }
    }

    [Fact]
    public void The_light_fades_evenly_from_noon_to_night()
    {
        // Every minute from noon to midnight at the equator.
        var day = Enumerable.Range(0, 720).Select(i => Sun.At(new Daylight { Latitude = 0, Time = $"2026-03-20T{12 + i / 60}:{i % 60:00}" })).ToArray();
        Assert.InRange(day[0].Lux, 95_000, 110_000);
        Assert.InRange(day[0].Kelvin, 5400, 5800);
        Assert.InRange(day.Single(s => s.Lux > 0 && s.Height < 0.25).Kelvin, 1900, 2300);
        Assert.InRange(day.First(s => s.Height < -6).SkyLux, 2, 3.5);
        Assert.Equal((0, 0.25), (day[^1].Lux, day[^1].SkyLux));
        foreach (var (now, next) in day.Zip(day.Skip(1)))
        {
            Assert.InRange(next.Lux + next.SkyLux, (now.Lux + now.SkyLux) * 0.6, (now.Lux + now.SkyLux) * 1.001);
            Assert.InRange(next.SkyKelvin, now.SkyKelvin - 1e-6, 12000);
        }
    }
}
