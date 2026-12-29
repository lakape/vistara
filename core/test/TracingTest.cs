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
