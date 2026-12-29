using Vistara.Core;
using Xunit;

public sealed class StoreysTest
{
    static Room Room(string id, double level) => new()
    {
        Id = id,
        Level = level,
        Height = 2.5,
        Floor = [new(0, 0), new(4, 0), new(4, 3), new(0, 3)],
        Walls = [new() { Start = new(0, 0), End = new(4, 0) }, new() { Start = new(4, 0), End = new(4, 3) }, new() { Start = new(4, 3), End = new(0, 3) }, new() { Start = new(0, 3), End = new(0, 0) }],
    };

    static Furniture Piece(string id, double floor) => new() { Id = id, Position = new(1, floor + 0.4, 1), Size = new(1, 0.8, 1), OriginalSize = new(1, 0.8, 1), Source = FurnitureSource.Added };

    /// The hall lies a step lower than the kitchen.
    static readonly Project Home = new()
    {
        Name = "Invented",
        Rooms = [Room("kitchen", 0), Room("hall", -0.2), Room("bath", 2.8)],
        Furniture = [Piece("table", 0), Piece("bed", 2.8)],
        Lights = [new() { Id = "low", Position = new(2, 2.3, 1) }, new() { Id = "high", Position = new(1, 3.2, 1), Furniture = "bed" }],
        Plans = [new() { Id = "plan", Image = new string('a', 64) + ".png", Size = new(10, 7), Level = 2.8 }],
        Notes = [new() { Id = "note", Position = new(1, 2.8, 1) }],
    };

    [Fact]
    public void Rooms_above_each_other_are_not_mixed_up()
    {
        Assert.Equal([-0.2, 2.8], Storeys.Of(Home));
        Assert.Equal("bath", Storeys.RoomAt(Home, new(1, 2.8, 1))!.Id);
        Assert.Equal("kitchen", Storeys.RoomAt(Home, new(1, 0, 1))!.Id);
        Assert.Null(Storeys.RoomAt(Home with { Rooms = [Home.Rooms[2]] }, new(1, 0, 1)));
        Assert.Equal((5.6, -3), (Storeys.Above(Home), Storeys.Below(Home)));
    }

    [Fact]
    public void A_storey_moves_and_scales_with_all_that_is_on_it()
    {
        var lifted = Home.Apply(Storeys.Lift(Home, 1, 0.4)!);
        Assert.Equal([0, -0.2, 3.2], lifted.Rooms.Select(r => Math.Round(r.Level, 9)));
        Assert.Equal([0.4, 3.6], lifted.Furniture.Select(f => Math.Round(f.Position.Y, 9)));
        Assert.Equal([2.3, 3.6], lifted.Lights.Select(l => Math.Round(l.Position.Y, 9)));
        Assert.Equal((3.2, 3.2), (Math.Round(lifted.Plans[0].Level, 9), Math.Round(lifted.Notes[0].Position.Y, 9)));
        Assert.Null(Storeys.Lift(Home, 1, -2.5));

        var scaled = Home.Apply(Arranging.Scale(Storeys.Only(Home, s => s == 1), 2, 2.8));
        Assert.Equal(Home.Rooms.Take(2), scaled.Rooms.Take(2));
        Assert.Equal((2.8, 5, new Vec2(8, 0)), (scaled.Rooms[2].Level, scaled.Rooms[2].Height, scaled.Rooms[2].Floor[1]));
        Assert.Equal((new Vec2(20, 14), 2.8), (scaled.Plans[0].Size, scaled.Plans[0].Level));
        Assert.Equal(new Vec3(2, 3.2, 2), new Vec3(scaled.Furniture[1].Position.X, Math.Round(scaled.Furniture[1].Position.Y, 9), scaled.Furniture[1].Position.Z));
        Assert.Equal(Home.Furniture[0], scaled.Furniture[0]);
    }
}
