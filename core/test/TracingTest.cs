using Vistara.Core;
using Xunit;

public sealed class TracingTest
{
    static Project With(Project project, params Vec2[] corners) => project.Apply(Tracing.AddRoom(project, corners, 0, 2.5)!);

    /// 2 rooms with a wall of 15 cm between them.
    static readonly Project Home = With(With(new Project { Name = "Invented plan" }, new(0, 0), new(4, 0), new(4, 3), new(0, 3)), new(4.15, 0), new(7, 0), new(7, 3), new(4.15, 3));

    [Fact]
    public void Corners_become_rooms()
    {
        Assert.Equal((2, 3), (Home.Rooms.Count, Home.Materials.Count));
        Assert.All(Home.Rooms, r => Assert.Equal(4, r.Walls.Count));
        Assert.Equal(12, Tracing.Area(Home.Rooms[0].Floor), 9);
        Assert.Null(Tracing.AddRoom(Home, [new(0, 0), new(4, 3), new(4, 0), new(0, 3)], 0, 2.5));
        Assert.Null(Tracing.AddRoom(Home, [new(0, 0), new(4, 0), new(4, 0)], 0, 2.5));

        Assert.Equal(new Vec2(4, 3), Tracing.Snap(new(4.05, 2.96), 0.1, Home.Rooms[0].Floor));
        Assert.Equal(new Vec2(2, 3), Tracing.Snap(new(2, 2.96), 0.1, Home.Rooms[0].Floor));
    }

    [Fact]
    public void A_door_is_in_the_walls_of_both_rooms()
    {
        var home = Home.Apply(Tracing.AddOpening(Home, OpeningKind.Door, new(4.02, 1), new(4.05, 1.9), 0)!);
        var here = Assert.Single(home.Rooms[0].Walls[1].Openings);
        var there = Assert.Single(home.Rooms[1].Walls[3].Openings);
        Assert.Equal((1, 0.9, Hinge.Start, true), (Math.Round(here.Offset, 9), Math.Round(here.Width, 9), here.Hinge, here.OpensInward));
        Assert.Equal((1.1, 0.9, Hinge.End, false), (Math.Round(there.Offset, 9), Math.Round(there.Width, 9), there.Hinge, there.OpensInward));
        Assert.Equal(2, home.Rooms.Sum(r => r.Walls.Sum(w => w.Openings.Count)));

        // A window in the same place takes it over, and one step deletes both sides.
        var window = home.Apply(Tracing.AddOpening(home, OpeningKind.Window, new(4, 1.2), new(4, 2.2), 0)!);
        Assert.Equal(OpeningKind.Window, Assert.Single(window.Rooms[1].Walls[3].Openings).Kind);
        var none = window.Apply(Tracing.ChangeOpening(window, window.Rooms[1], 3, 0, _ => null));
        Assert.Equal(0, none.Rooms.Sum(r => r.Walls.Sum(w => w.Openings.Count)));

        // An outer wall has one side only.
        Assert.Single(Tracing.AddOpening(Home, OpeningKind.Window, new(1, 0), new(2, 0), 0)!.Changes);
        Assert.Null(Tracing.AddOpening(Home, OpeningKind.Window, new(1, 1.5), new(2, 1.5), 0));
    }

    [Fact]
    public void A_corner_takes_its_walls_along()
    {
        var home = Home.Apply(Tracing.AddOpening(Home, OpeningKind.Window, new(2.5, 0), new(3.9, 0), 0)!);
        var after = home.Apply(Tracing.MoveCorner(home, new(4, 0), new(3, 0), 0)!);
        Assert.Equal((new Vec2(3, 0), new Vec2(3, 0)), (after.Rooms[0].Walls[0].End, after.Rooms[0].Walls[1].Start));
        Assert.Equal((1.6, 1.4), (Math.Round(after.Rooms[0].Walls[0].Openings[0].Offset, 9), Math.Round(after.Rooms[0].Walls[0].Openings[0].Width, 9)));
        Assert.Null(Tracing.MoveCorner(home, new(4, 0), new(0, 5), 0));
        home.Apply(Edit.Of(Change.Replace(home.Rooms[0], Tracing.WithHeight(home.Rooms[0], 1.5))));
    }

    /// As a scan brings it: the walls in any order, one that stands in the room, and a side without a wall. There is a niche at the top.
    static readonly Room Scanned = new()
    {
        Id = "scanned",
        Height = 2.5,
        Floor = [new(0, 0), new(2, 0), new(2, -0.4), new(4, -0.4), new(4, 0), new(6, 0), new(6, 3), new(0, 3)],
        Walls =
        [
            new() { Start = new(6, 3), End = new(0, 3), Material = "a", Openings = [new() { Kind = OpeningKind.Window, Offset = 1, Width = 1, Height = 1, Sill = 1 }] },
            new() { Start = new(0, 3), End = new(0, 0), Material = "a" },
            new() { Start = new(0, 0), End = new(2, 0), Material = "b", Openings = [new() { Kind = OpeningKind.Door, Offset = 0.5, Width = 1, Height = 2, Hinge = Hinge.Start }] },
            new() { Start = new(4, 0), End = new(4, -0.4), Material = "a" },
            new() { Start = new(2, 0), End = new(2, -0.4), Material = "a" },
            new() { Start = new(4, 0), End = new(6, 0), Material = "a" },
            new() { Start = new(6, 0), End = new(6, 3), Material = "c" },
            new() { Start = new(3, 3), End = new(3, 1), Material = "a" },
        ],
    };

    static readonly Project Flat = new Project { Name = "Invented scan", Materials = [new() { Id = "a" }, new() { Id = "b" }, new() { Id = "c" }] }.Apply(Edit.Of(Change.Add(Scanned)));

    static Wall WallAt(Project home, Vec2 a, Vec2 b) => Assert.Single(home.Rooms[0].Walls, w => (w.Start, w.End).Equals((a, b)) || (w.Start, w.End).Equals((b, a)));

    [Fact]
    public void A_corner_can_go_and_its_walls_become_one()
    {
        var home = Flat;
        foreach (var corner in new Vec2[] { new(2, -0.4), new(4, -0.4), new(2, 0), new(4, 0) })
            home = home.Apply(Tracing.RemoveCorner(home, corner, 0)!);
        Assert.Equal([new(0, 0), new(6, 0), new(6, 3), new(0, 3)], home.Rooms[0].Floor);
        Assert.Equal(5, home.Rooms[0].Walls.Count);
        // The door is still where it was, and so is everything else.
        var wall = WallAt(home, new(0, 0), new(6, 0));
        var door = Assert.Single(wall.Openings);
        Assert.Equal((0.5, Hinge.Start), (Math.Round(wall.Start.X == 0 ? door.Offset : 6 - door.Offset - door.Width, 9), wall.Start.X == 0 ? door.Hinge : door.Hinge == Hinge.End ? Hinge.Start : Hinge.End));
        Assert.Single(WallAt(home, new(6, 3), new(0, 3)).Openings);
        Assert.Equal("c", WallAt(home, new(6, 0), new(6, 3)).Material);

        // The end of a wall in the room takes the wall along. A triangle needs all of its corners.
        home = home.Apply(Tracing.RemoveCorner(home, new(3, 1), 0)!);
        Assert.Equal(4, home.Rooms[0].Walls.Count);
        home = home.Apply(Tracing.RemoveCorner(home, new(6, 0), 0)!);
        Assert.Null(Tracing.RemoveCorner(home, new(0, 0), 0));
    }

    [Fact]
    public void A_corner_on_the_next_one_becomes_the_same()
    {
        var home = Flat.Apply(Tracing.MoveCorner(Flat, new(6, 0), new(4, 0), 0)!);
        Assert.Equal((7, 7), (home.Rooms[0].Floor.Count, home.Rooms[0].Walls.Count));
        Assert.Equal("c", WallAt(home, new(4, 0), new(6, 3)).Material);
    }

    [Fact]
    public void A_wall_of_a_scan_moves_with_what_is_in_it()
    {
        var after = Flat.Apply(Tracing.MoveWall(Flat, Scanned, 0, 0.5, true)!);
        Assert.Single(WallAt(after, new(6, 3.5), new(0, 3.5)).Openings);
        Assert.Equal("c", WallAt(after, new(6, 0), new(6, 3.5)).Material);
        // The wall that ends there comes along, and the open side stays open.
        WallAt(after, new(3, 3.5), new(3, 1));
        Assert.DoesNotContain(after.Rooms[0].Walls, w => w.Start.Y == -0.4 && w.End.Y == -0.4);
        Assert.Null(Tracing.MoveWall(Flat, Scanned, 0, -4, true));

        // The wall at the end moves, so the corners stay as they are.
        var longer = Flat.Apply(Tracing.SetLength(Flat, Scanned, 5, 3, true)!);
        Assert.Equal((new Vec2(7, 0), new Vec2(7, 3)), (longer.Rooms[0].Floor[5], longer.Rooms[0].Floor[6]));
        var shorter = Flat.Apply(Tracing.SetLength(Flat, Scanned, 7, 0.5, true)!);
        Assert.Equal(new Vec2(3, 2.5), shorter.Rooms[0].Walls[7].End);
    }

    [Fact]
    public void A_wall_that_is_wrong_can_go()
    {
        Assert.Equal(7, Flat.Apply(Tracing.RemoveWall(Scanned, 7)!).Rooms[0].Walls.Count);

        // A step: the shorter part comes into line.
        Vec2[] step = [new(0, 0), new(3, 0), new(3, 0.2), new(4, 0.2), new(4, 3), new(0, 3)];
        var home = With(new Project { Name = "Invented plan" }, step);
        Assert.Equal([new(0, 0), new(4, 0), new(4, 3), new(0, 3)], home.Apply(Tracing.RemoveWall(home.Rooms[0], 1)!).Rooms[0].Floor);
        // A cut corner becomes a whole one.
        home = With(new Project { Name = "Invented plan" }, new(0, 0), new(3, 0), new(4, 1), new(4, 3), new(0, 3));
        Assert.Equal([new(0, 0), new(4, 0), new(4, 3), new(0, 3)], home.Apply(Tracing.RemoveWall(home.Rooms[0], 1)!).Rooms[0].Floor);
        // The end of a niche.
        home = With(new Project { Name = "Invented plan" }, new(0, 0), new(1, 0), new(1, -1), new(2, -1), new(2, 0), new(4, 0), new(4, 3), new(0, 3));
        Assert.Equal(6, home.Apply(Tracing.RemoveWall(home.Rooms[0], 2)!).Rooms[0].Floor.Count);
        Assert.Null(Tracing.RemoveWall(Home.Rooms[0], 0));
    }

    [Fact]
    public void A_wall_can_be_bent_and_a_crossed_room_put_right()
    {
        var bent = Flat.Apply(Tracing.AddCorner(Scanned, 0, new(4, 3.1))!);
        Assert.Equal((9, 9), (bent.Rooms[0].Floor.Count, bent.Rooms[0].Walls.Count));
        Assert.Single(WallAt(bent, new(6, 3), new(4, 3)).Openings);
        // Also in the middle of the window.
        Assert.Single(Flat.Apply(Tracing.AddCorner(Scanned, 0, new(4.5, 3))!).Rooms[0].Walls.SelectMany(w => w.Openings), o => o.Kind == OpeningKind.Window);

        // Its walls lie on each other, as if somebody had tried to get rid of corners by putting them in line.
        var crossed = Scanned with { Floor = [new(0, 0), new(3, 0), new(2, 0), new(2.5, 0), new(6, 0), new(6, 3), new(0, 3)], Walls = [] };
        var home = Flat.Apply(Edit.Of(Change.Replace(Scanned, crossed)));
        home = home.Apply(Tracing.RemoveCorner(home, new(2, 0), 0)!);
        Assert.Equal(6, home.Rooms[0].Floor.Count);
        Assert.NotNull(Tracing.MoveCorner(home, new(6, 3), new(6, 4), 0));
    }
    [Fact]
    public void Corners_and_walls_stop_where_they_fit()
    {
        // A room that is turned, as in a scan, with one corner out of place.
        static Vec2 Turned(double x, double y) => new(x * 0.8 - y * 0.6, x * 0.6 + y * 0.8);
        var home = With(new Project { Name = "Invented plan" }, Turned(0, 0), Turned(4, 0), Turned(4.4, 3.3), Turned(0, 3));
        var snapped = Tracing.Snap(home.Rooms[0], Turned(4.4, 3.3), Turned(4.04, 3.05), 0.1);
        Assert.InRange(Tracing.Distance(snapped, Turned(4, 3)), 0, 1e-9);
        Assert.Equal(Turned(4, 0), Tracing.Snap(home.Rooms[0], Turned(4.4, 3.3), Turned(4.05, 0.02), 0.1));
        Assert.Equal(Turned(3.5, 2.5), Tracing.Snap(home.Rooms[0], Turned(4.4, 3.3), Turned(3.5, 2.5), 0.1));

        // The wall of the step comes into line with the other one, and the step is gone.
        home = With(new Project { Name = "Invented plan" }, new(0, 0), new(3, 0), new(3, 0.2), new(4, 0.2), new(4, 3), new(0, 3));
        var after = home.Apply(Tracing.SlideWall(home, home.Rooms[0], 2, new(3.5, 0.2), new(3.7, 0.03), 0.1)!);
        Assert.Equal([new(0, 0), new(3, 0), new(4, 0), new(4, 3), new(0, 3)], after.Rooms[0].Floor);
    }

    [Fact]
    public void A_plan_is_scaled_with_the_home()
    {
        var plan = new Plan { Id = "plan", Image = new string('a', 64) + ".png", Corner = new(-1, -1), Size = new(10, 7) };
        var home = Home.Apply(Edit.Of(Change.Add(plan)));
        var after = home.Apply(Arranging.Scale(home, 2));
        Assert.Equal((new Vec2(-2, -2), new Vec2(20, 14)), (after.Plans[0].Corner, after.Plans[0].Size));
        Assert.Equal(Json.Write(after), Json.Write(Json.Read<Project>(Json.Write(after))));
        Assert.Throws<FormatException>(() => home.Apply(Edit.Of(Change.Replace(plan, plan with { Image = "../plan.png" }))));
    }
}
