using Vistara.Core;
using Xunit;

public sealed class StairsTest
{
    static Room Room(string id, double level) => new()
    {
        Id = id,
        Level = level,
        Height = 2.5,
        Floor = [new(0, 0), new(6, 0), new(6, 6), new(0, 6)],
        Walls = [new() { Start = new(0, 0), End = new(6, 0) }, new() { Start = new(6, 0), End = new(6, 6) }, new() { Start = new(6, 6), End = new(0, 6) }, new() { Start = new(0, 6), End = new(0, 0) }],
    };

    /// In the middle of 2 rooms above each other, a quarter turned, so that the front looks to positive x.
    static Project Home(StairsShape shape)
    {
        var size = Stairs.Usual(shape, 2.8);
        return new()
        {
            Rooms = [Room("low", 0), Room("high", 2.8)],
            Furniture = [new() { Id = "stairs", Stairs = shape, Position = new(3, 1.4, 3), Rotation = new(0, Math.Sqrt(0.5), 0, Math.Sqrt(0.5)), Size = size, OriginalSize = size }],
        };
    }

    static double Area(IEnumerable<Vec2[]> parts) => parts.Sum(p => Tracing.Area(p));

    [Theory]
    [InlineData(StairsShape.Straight)]
    [InlineData(StairsShape.Left)]
    [InlineData(StairsShape.Right)]
    [InlineData(StairsShape.BackLeft)]
    [InlineData(StairsShape.BackRight)]
    public void Steps_lead_up_and_down_again(StairsShape shape)
    {
        var home = Home(shape);
        Rules.Check(home);
        var piece = home.Furniture[0];
        var tiles = Stairs.Tiles(shape, piece.Size);
        Assert.Equal(16, tiles.Count);
        Assert.Equal(2.8, tiles[^1].Top, 9);

        // In front of the first step, over the middle of each, and back. The front, positive z of the piece, is positive x of the home.
        Vec3 Over(double x, double z) => new(3 + z, 0, 3 - x);
        var way = tiles.Select(t => Over((t.Left + t.Right) / 2, (t.Front + t.Back) / 2)).ToList();
        way.Insert(0, Over((tiles[0].Left + tiles[0].Right) / 2, piece.Size.Z / 2 + 0.2));
        var at = 0.0;
        foreach (var (to, i) in way.Select((p, i) => (p, i)))
        {
            at = Stairs.Ground(home, new(way[Math.Max(0, i - 1)].X, at, way[Math.Max(0, i - 1)].Z), to)!.Value;
            Assert.Equal(2.8 * i / 16, at, 9);
        }
        for (var i = way.Count - 2; i >= 0; i--)
            Assert.Equal(2.8 * i / 16, at = Stairs.Ground(home, new(way[i + 1].X, at, way[i + 1].Z), way[i])!.Value, 9);

        var holes = Stairs.Holes(home, home.Rooms[1], false);
        Assert.Equal(Area(holes.Select(h => h.Outline)), Area(Stairs.Holes(home, home.Rooms[0], true).Select(h => h.Outline)), 9);
        Assert.Empty(Stairs.Holes(home, home.Rooms[0], false));
        Assert.Empty(Stairs.Holes(home, home.Rooms[1], true));
        var left = holes.Aggregate((IEnumerable<Vec2[]>)[[.. home.Rooms[1].Floor]], (parts, hole) => parts.SelectMany(p => Stairs.Cut(p, hole.Outline)).ToArray());
        Assert.Equal(36 - Area(holes.Select(h => h.Outline)), Area(left), 6);
        Assert.InRange(Area(holes.Select(h => h.Outline)), 2.5, 5);
    }

    [Fact]
    public void Nobody_walks_through_the_stairs_or_falls_down()
    {
        var home = Home(StairsShape.Straight);
        // From the side: below the high end there is room, then the steps are in the way. The front is at x 5.08.
        Assert.Equal(0, Stairs.Ground(home, new(1, 0, 2), new(1.1, 0, 3)));
        Assert.Null(Stairs.Ground(home, new(3, 0, 2), new(3, 0, 3)));
        // Off a step to the side, and from the upper floor into the hole.
        Assert.Null(Stairs.Ground(home, new(4, 0.875, 3), new(4, 0.875, 2)));
        Assert.Null(Stairs.Ground(home, new(3, 2.8, 2), new(3, 2.8, 3)));
        Assert.Equal(2.8, Stairs.Ground(home, new(3, 2.8, 2), new(3, 2.8, 1)));
        // A floor that was moved while somebody stood on it, and no floor at all.
        Assert.Equal(0, Stairs.Ground(home, new(3, 1.2, 1), new(3, 1.2, 1)));
        Assert.Equal(0, Stairs.Ground(home, new(6, 0, 1), new(7, 0, 1)));
    }

    [Fact]
    public void Stairs_reach_the_storey_above_when_it_moves()
    {
        var home = Home(StairsShape.Straight);
        Assert.Null(Stairs.Suggest(home, home.Rooms[1]));
        var empty = home with { Furniture = [] };
        var added = Stairs.Suggest(empty, home.Rooms[0])!;
        Assert.Equal((StairsShape.Straight, 2.8), (added.Stairs, added.Size.Y));
        Assert.Empty(Checks.Find(empty with { Furniture = [added] }));
        var lifted = home.Apply(Storeys.Lift(home, 1, 0.2)!).Furniture[0];
        Assert.Equal((0, 3), (Math.Round(Stairs.Foot(lifted), 9), Math.Round(Stairs.Top(lifted), 9)));
        Assert.Equal(StairsShape.Straight, Json.Read<Project>(Json.Write(home)).Furniture[0].Stairs);
    }
}