using Vistara.Core;
using Xunit;

public sealed class KindsTest
{
    static readonly Room Living = new()
    {
        Id = "living",
        Level = 0,
        Height = 2.5,
        Floor = [new(0, 0), new(5, 0), new(5, 4), new(0, 4)],
        Walls = [new() { Start = new(0, 0), End = new(5, 0) }, new() { Start = new(5, 0), End = new(5, 4) }, new() { Start = new(5, 4), End = new(0, 4) }, new() { Start = new(0, 4), End = new(0, 0) }],
    };
    static readonly Project Home = new() { Rooms = [Living, Living with { Id = "above", Level = 2.8 }] };

    [Theory]
    [InlineData(2.5, 0.1, 0, 1)]
    [InlineData(4.9, 2, -1, 0)]
    [InlineData(2.5, 3.9, 0, -1)]
    [InlineData(0.1, 2, 1, 0)]
    public void A_missed_piece_stands_with_its_back_to_the_wall(double x, double z, double frontX, double frontZ)
    {
        var sofa = Kinds.Missed(Home, "sofa", new(x, 0, z));
        var turn = 2 * Math.Atan2(sofa.Rotation.Y, sofa.Rotation.W);
        Assert.Equal((frontX, frontZ), (Math.Round(Math.Sin(turn), 6), Math.Round(Math.Cos(turn), 6)));
        // Its back is 1 cm in front of the wall, and it stands on the floor.
        Assert.Equal(0.01, Tracing.Beside(Living.Walls.MinBy(w => Tracing.Beside(w, new(x, z)).Away)!, new(sofa.Position.X, sofa.Position.Z)).Away - sofa.Size.Z / 2, 6);
        Assert.Equal(sofa.Size.Y / 2, sofa.Position.Y, 6);
    }

    [Fact]
    public void It_goes_to_the_room_and_storey_of_the_place()
    {
        var home = Home.Apply(Edit.Of(Change.Add(Kinds.Missed(Home, "table", new(2.5, 2.8, 2))), Change.Add(Kinds.Missed(Home, "", new(9, 0, 9)))));
        var rooms = Kinds.ByRoom(home);
        Assert.Equal(["living", "above", null], rooms.Select(r => r.Room?.Id));
        Assert.Equal([0, 1, 1], rooms.Select(r => r.Furniture.Count));
        Assert.Equal(2.8 + 0.375, rooms[1].Furniture[0].Position.Y, 6);
    }
}