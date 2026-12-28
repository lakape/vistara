using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Vistara.Core;
using Xunit;

public sealed class CoreTest : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("vistara-").FullName;

    public void Dispose() => Directory.Delete(dir, true);

    static string Fixture(string name, [CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "../../fixtures/invented", name);

    // VISTARA_WRITE_FIXTURES=1 dotnet test writes them after a change of the format.
    [Fact]
    public void The_samples_for_the_other_apps_match_the_format()
    {
        foreach (var (file, text) in new[] { ("flat/project.json", Json.Write(Sample.Flat)), ("flat-scan/scan.json", Json.Write(Sample.Scan)) })
        {
            if (Environment.GetEnvironmentVariable("VISTARA_WRITE_FIXTURES") == "1")
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Fixture(file))!);
                File.WriteAllText(Fixture(file), text);
            }
            Assert.Equal(File.ReadAllText(Fixture(file)), text);
        }
        Assert.Equal(Json.Write(Sample.Scan), Json.Write(ProjectFolder.ReadScan(Fixture("flat-scan"))));
    }

    [Fact]
    public void A_project_comes_back_as_it_was_saved()
    {
        ProjectFolder.Create(dir, Sample.Flat);
        Assert.Equal(Json.Write(Sample.Flat), Json.Write(new ProjectFolder(dir).Load()));
        Assert.Throws<IOException>(() => ProjectFolder.Create(dir, new Project()));
    }

    [Fact]
    public void A_refused_save_keeps_the_file_and_a_good_one_keeps_a_backup()
    {
        var folder = ProjectFolder.Create(dir, Sample.Flat);
        Assert.Throws<FormatException>(() => folder.Save(Sample.Flat with { Furniture = [Sample.Sofa with { Size = new(1, double.NaN, 1) }] }));
        Assert.Equal("Invented flat", folder.Load().Name);
        folder.Save(Sample.Flat with { Name = "Second" });
        Assert.Equal("Second", folder.Load().Name);
        Assert.Contains("Invented flat", File.ReadAllText(Path.Combine(dir, "project.json.bak")));
    }

    [Fact]
    public void A_newer_file_is_refused_as_newer_and_a_broken_one_as_broken()
    {
        var folder = new ProjectFolder(dir);
        var file = Path.Combine(dir, "project.json");
        File.WriteAllText(file, """{ "format": 2, "future": true }""");
        Assert.Throws<NewerFormatException>(folder.Load);
        foreach (var text in new[] { "", "{", "[]", "{}x", """{ "format": 1, "unknown": true }""", """{ "format": 0 }""" })
        {
            File.WriteAllText(file, text);
            Assert.Throws<FormatException>(folder.Load);
        }
    }

    [Theory]
    [InlineData("../../secret.glb")]
    [InlineData("/etc/passwd")]
    [InlineData("a.glb")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000.glb\n")]
    public void A_received_project_cannot_name_a_file_outside_its_folder(string name)
    {
        Assert.Throws<FormatException>(() => Rules.Check(Sample.Flat with { Furniture = [Sample.Sofa with { Model = name }], Lights = [] }));
        Assert.Throws<FormatException>(() => new ProjectFolder(dir).Asset(name));
        Assert.Throws<FormatException>(() => new ProjectFolder(dir).ScanFolder(name));
        Assert.Throws<FormatException>(() => Rules.Check(Sample.Scan with { Frames = [Sample.Scan.Frames[0] with { Photo = name }] }));
    }

    [Fact]
    public void An_asset_is_stored_once()
    {
        var folder = new ProjectFolder(dir);
        var names = new[] { "model", "model", "other" }.Select(s => folder.AddAsset(new MemoryStream(Encoding.UTF8.GetBytes(s)), "glb")).ToArray();
        Assert.Equal(names[0], names[1]);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(dir, "assets")).Length);
        Assert.Equal("other", File.ReadAllText(folder.Asset(names[2])));
        Assert.Throws<FormatException>(() => folder.AddAsset(new MemoryStream(), "exe"));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(dir, "assets")).Length);
    }

    [Fact]
    public void Undo_and_redo_restore_the_project_also_after_a_trip_over_the_network()
    {
        var history = new History();
        var lamp = Sample.Flat.Furniture.Single(f => f.Id == "lamp");
        var edit = Edit.Of(Change.Delete(Sample.Flat.Lights[0]), Change.Delete(lamp), Change.Replace(Sample.Living, Sample.Living with { Name = "Lounge" }));
        var edited = Sample.Flat.Apply(Json.Read<Edit>(Json.Write(edit)));
        history.Add(edit);
        Assert.Empty(edited.Lights);
        Assert.Equal("Lounge", edited.Rooms[0].Name);

        var undone = edited.Apply(Json.Read<Edit>(Json.Write(history.Undo(edited)!)));
        Assert.Equal(Json.Write(Sample.Flat), Json.Write(undone));
        Assert.Equal(Json.Write(edited), Json.Write(undone.Apply(history.Redo(undone)!)));
        Assert.True(history.CanUndo);
    }

    [Fact]
    public void Undo_leaves_what_someone_else_changed_since()
    {
        var history = new History();
        var moved = Sample.Sofa with { Position = new(1, 0.4, 1) };
        var mine = Edit.Of(Change.Replace(Sample.Sofa, moved));
        history.Add(mine);
        var theirs = Sample.Flat.Apply(mine).Apply(Edit.Of(Change.Replace(moved, moved with { Name = "Theirs" })));
        Assert.Null(history.Undo(theirs));
    }

    [Fact]
    public void An_edit_that_breaks_a_rule_changes_nothing()
    {
        Assert.Throws<FormatException>(() => Sample.Flat.Apply(Edit.Of(Change.Delete(Sample.Flat.Materials[0]))));
        Assert.Throws<FormatException>(() => Json.Read<Edit>("""{ "changes": [{ "kind": "system", "after": {} }] }"""));
    }

    [Fact]
    public void The_original_size_can_be_restored_and_replaced()
    {
        var big = Sample.Sofa.Resize(new(3, 1, 1));
        Assert.False(big.HasOriginalSize);
        Assert.Equal(0, big.Position.Y - big.Size.Y / 2, 9);
        Assert.Equal(Sample.Sofa.Position.Y, big.ResetSize().Position.Y, 9);
        Assert.True(big.ResetSize().HasOriginalSize);
        Assert.Equal(new Vec3(3, 1, 1), big.SetSizeAsOriginal().ResetSize().Size);
    }

    [Theory]
    [InlineData(0.85, "85 cm", "2 ft 9 1/2 in")]
    [InlineData(0.005, "0,5 cm", "1/4 in")]
    [InlineData(0.9999, "1 m", "3 ft 3 3/8 in")]
    [InlineData(1.254, "1,254 m", "4 ft 1 3/8 in")]
    [InlineData(0.3048, "30,5 cm", "1 ft")]
    [InlineData(2.4384, "2,438 m", "8 ft")]
    [InlineData(3218.688, "3,22 km", "2 mi")]
    [InlineData(0, "0 cm", "0 in")]
    [InlineData(-0.5, "-50 cm", "-1 ft 7 5/8 in")]
    public void Lengths_are_shown_in_both_systems(double metres, string metric, string imperial)
    {
        Assert.Equal(metric, Length.Show(metres, Units.Metric, CultureInfo.GetCultureInfo("de")));
        Assert.Equal(imperial, Length.Show(metres, Units.Imperial, CultureInfo.GetCultureInfo("en")));
    }

    [Theory]
    [InlineData("85", Units.Metric, 0.85)]
    [InlineData("1,25 m", Units.Metric, 1.25)]
    [InlineData("1.25m", Units.Imperial, 1.25)]
    [InlineData("12 mm", Units.Metric, 0.012)]
    [InlineData("10", Units.Imperial, 0.254)]
    [InlineData("4 ft 1 3/8 in", Units.Imperial, 1.254125)]
    [InlineData("4' 1 3/8\"", Units.Metric, 1.254125)]
    [InlineData("4 ft 1", Units.Imperial, 1.2446)]
    [InlineData("2 mi", Units.Imperial, 3218.688)]
    public void Typed_lengths_are_read(string text, Units units, double metres)
    {
        Assert.True(Length.TryRead(text, units, out var read));
        Assert.Equal(metres, read, 6);
    }

    [Theory]
    [InlineData("")]
    [InlineData("wide")]
    [InlineData("-5")]
    [InlineData("0")]
    [InlineData("1/0")]
    [InlineData("5 5")]
    [InlineData("1 in 4 ft")]
    [InlineData("1.2.3")]
    public void Nonsense_is_not_a_length(string text) => Assert.False(Length.TryRead(text, Units.Metric, out _));
}
