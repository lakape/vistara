using Vistara.Core;
using Xunit;

public sealed class ArrangingTest
{
    static readonly Project Flat = Sample.Flat;
    static readonly Furniture Lamp = Flat.Furniture.Single(f => f.Id == "lamp");

    [Fact]
    public void A_light_goes_with_its_furniture()
    {
        var quarter = Math.Sqrt(0.5);
        var light = Flat.Lights[0] with { Position = new(0.7, 1.5, 3.5) };
        var flat = Flat.Apply(Edit.Of(Change.Replace(Flat.Lights[0], light)));
        var after = flat.Apply(Arranging.Replace(flat, Lamp, Lamp with { Position = new(3, 0.8, 1), Rotation = new(0, quarter, 0, quarter) })).Lights[0];
        // 20 cm to the side become 20 cm towards negative Z after a quarter turn.
        Assert.Equal((3, 1.5, 0.8), (Math.Round(after.Position.X, 9), Math.Round(after.Position.Y, 9), Math.Round(after.Position.Z, 9)));

        var (edit, id) = Arranging.Duplicate(Flat, Lamp);
        var two = Flat.Apply(edit);
        Assert.Equal(["lamp", id], two.Lights.Select(l => l.Furniture));
        Assert.Equal("lamp", Assert.Single(two.Apply(Arranging.Delete(two, two.Furniture.Single(f => f.Id == id))).Lights).Furniture);
    }

    [Fact]
    public void Paint_stays_on_what_was_chosen()
    {
        var room = Flat.Rooms[0];
        var once = Flat.Apply(Arranging.Paint(Flat, room, PaintArea.Wall, 0, "#336699")!);
        string Color(Project p, int r, int w) => p.Materials.Single(m => m.Id == p.Rooms[r].Walls[w].Material).Color;
        Assert.Equal(("#336699", "#f4f2ee", "#a9b8a0", "#f4f2ee"), (Color(once, 0, 0), Color(once, 0, 1), Color(once, 0, 2), Color(once, 1, 0)));
        Assert.Null(Arranging.Paint(once, once.Rooms[0], PaintArea.Wall, 0, "#336699"));

        // Colours that were only tried do not pile up.
        var twice = once.Apply(Arranging.Paint(once, once.Rooms[0], PaintArea.Wall, 0, "#996633")!);
        Assert.Equal(once.Materials.Count, twice.Materials.Count);
        var all = twice.Apply(Arranging.Paint(twice, twice.Rooms[0], PaintArea.Walls, 0, "#996633")!);
        Assert.Single(all.Rooms[0].Walls.Select(w => w.Material).Distinct());
    }
}
