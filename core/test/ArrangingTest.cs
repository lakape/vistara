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
    public void One_real_length_corrects_the_whole_home()
    {
        // A door as a scan may measure it: a little beyond its wall.
        var living = Flat.Rooms[0];
        var walls = living.Walls.Select((w, i) => i != 1 ? w : w with { Openings = [w.Openings[0] with { Offset = -0.05, Sill = -0.05, Width = 4.09, Height = 2.59 }] }).ToArray();
        var bought = Flat.Furniture[0] with { Id = "bought", Source = FurnitureSource.Added };
        var flat = Flat.Apply(Edit.Of(Change.Replace(living, living with { Walls = walls }), Change.Add(bought)));

        var edit = Arranging.Scale(flat, 1.2);
        var after = flat.Apply(edit);
        Assert.Equal((6, 3), (Math.Round(after.Rooms[0].Floor[1].X, 9), Math.Round(after.Rooms[0].Height, 9)));
        for (var i = 0; i < flat.Furniture.Count; i++)
        {
            var (before, now) = (flat.Furniture[i], after.Furniture[i]);
            var by = before.Source == FurnitureSource.Added ? 1 : 1.2;
            Assert.Equal((before.Size.X * by, before.OriginalSize.Y * by), (now.Size.X, now.OriginalSize.Y), new Near());
            Assert.Equal((before.Position.X * 1.2, (before.Position.Y - before.Size.Y / 2) * 1.2), (now.Position.X, now.Position.Y - now.Size.Y / 2), new Near());
        }
        var history = new History();
        history.Add(edit);
        Assert.Equal(Json.Write(flat), Json.Write(after.Apply(history.Undo(after)!)));
    }

    [Fact]
    public void A_note_stays_where_it_was_put()
    {
        var quarter = Math.Sqrt(0.5);
        var turned = Lamp with { Rotation = new(0, quarter, 0, quarter) };
        var flat = Flat.Apply(Edit.Of(Change.Replace(Lamp, turned)));
        // On the top edge, towards the wall.
        var place = new Vec3(0.5, 1.6, 3.7);
        var note = Arranging.Pin(place, turned) with { Text = "Too high?" };
        var add = Json.Read<Edit>(Json.Write(Edit.Of(Change.Add(note))));
        flat = flat.Apply(add);
        Assert.Equal(place, Arranging.PlaceOf(flat, note)!.Value, new NearPlace());

        // Moving, turning and resizing the piece takes it along and leaves the note itself alone.
        var move = Arranging.Replace(flat, turned, (Lamp with { Position = new(3, 0.8, 1) }).Resize(new(0.8, 1.6, 0.8)));
        Assert.DoesNotContain(move.Changes, c => c.Either is Note);
        Assert.Equal(new(2.6, 1.6, 1), Arranging.PlaceOf(flat.Apply(move), note)!.Value, new NearPlace());

        var large = flat.Apply(Arranging.Scale(flat, 2));
        Assert.Equal(new(4, 3, 8), large.Notes[0].Position, new NearPlace());
        Assert.Equal(note, large.Notes[1]);

        var without = Arranging.Delete(flat, turned);
        Assert.Equal("note", Assert.Single(flat.Apply(without).Notes).Id);
        // Another device deletes the piece without knowing the note.
        var lost = flat.Apply(without with { Changes = [.. without.Changes.Where(c => c.Either is not Note)] });
        Assert.Equal("Too high?", lost.Notes[1].Text);
        Assert.Null(Arranging.PlaceOf(lost, note));

        Assert.Throws<FormatException>(() => flat.Apply(Edit.Of(Change.Replace(note, note with { Text = new('a', Rules.LongestNote + 1) }))));
    }

    sealed class NearPlace : IEqualityComparer<Vec3>
    {
        public bool Equals(Vec3 a, Vec3 b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) + Math.Abs(a.Z - b.Z) < 1e-9;
        public int GetHashCode(Vec3 _) => 0;
    }

    sealed class Near : IEqualityComparer<(double, double)>
    {
        public bool Equals((double, double) a, (double, double) b) => Math.Abs(a.Item1 - b.Item1) + Math.Abs(a.Item2 - b.Item2) < 1e-9;
        public int GetHashCode((double, double) _) => 0;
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

    [Fact]
    public void Tiles_keep_their_size_and_take_a_colour()
    {
        var tiles = Patterns.WithPiece(Patterns.Cover(Pattern.Tiles), 0.6);
        var home = Flat.Apply(Arranging.Cover(Flat, Flat.Rooms[0], PaintArea.Floor, 0, _ => tiles)!);
        home = home.Apply(Arranging.Paint(home, home.Rooms[0], PaintArea.Floor, 0, "#336699")!);
        Material Floor(Project p) => p.Materials.Single(m => m.Id == p.Rooms[0].FloorMaterial);
        Assert.Equal((Pattern.Tiles, "#336699", 0.6), (Floor(home).Pattern, Floor(home).Color, Math.Round(Patterns.PieceOf(Floor(home)), 9)));
        // The other room keeps its floor.
        Assert.Equal("oak", home.Rooms[1].FloorMaterial);
        // A corrected scale makes the home larger, not the tiles.
        Assert.Equal(0.6, Patterns.PieceOf(Floor(home.Apply(Arranging.Scale(home, 1.2)))), 9);
        Assert.Equal(Json.Write(home), Json.Write(Json.Read<Project>(Json.Write(home))));
        Assert.Throws<FormatException>(() => home.Apply(Edit.Of(Change.Replace(Floor(home), Floor(home) with { TextureSize = null }))));
    }

    [Theory]
    [InlineData(Pattern.Planks), InlineData(Pattern.Herringbone), InlineData(Pattern.Tiles), InlineData(Pattern.Metro), InlineData(Pattern.Stripes), InlineData(Pattern.Woodchip), InlineData(Pattern.Concrete)]
    public void A_pattern_is_light_and_can_be_turned(Pattern pattern)
    {
        var (width, height, rgb) = Patterns.Draw(pattern, false, 64);
        var turned = Patterns.Draw(pattern, true, 64);
        Assert.Equal((height, width), (turned.Width, turned.Height));
        Assert.Equal(rgb[(5 * width + 9) * 3], turned.Rgb[(9 * height + 5) * 3]);
        Assert.InRange(rgb.Average(b => b), 170, 250);
    }
}
