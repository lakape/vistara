using Vistara.Core;
using Xunit;

public sealed class IfcHomeTest
{
    /// 2 rooms in millimetres far from zero, with a door between them, and a third one that is open to the second.
    static string File(string more = "") => $"""
        ISO-10303-21;
        HEADER;FILE_NAME('Invented');ENDSEC;
        DATA;
        #1=IFCUNITASSIGNMENT((#2)); /* a comment; with a point */
        #2=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);
        #3=IFCCARTESIANPOINT((4000000.,5000000.,0.));
        #4=IFCAXIS2PLACEMENT3D(#3,$,$);
        #5=IFCLOCALPLACEMENT($,#4);
        #6=IFCDIRECTION((0.,0.,1.));
        #7=IFCBUILDINGSTOREY('s',$,'Ground',$,$,#5,$,$,.ELEMENT.,0.);
        #10=IFCSPACE('a',$,'1',$,$,#5,#11,'K\X2\00FC\X0\che; it''s big',.ELEMENT.,.INTERNAL.,$);
        #11=IFCPRODUCTDEFINITIONSHAPE($,$,(#12));
        #12=IFCSHAPEREPRESENTATION($,'Body','SweptSolid',(#13));
        #13=IFCEXTRUDEDAREASOLID(#14,$,#6,2500.);
        #14=IFCARBITRARYCLOSEDPROFILEDEF(.AREA.,$,#15);
        #15=IFCINDEXEDPOLYCURVE(#16,$,.F.);
        #16=IFCCARTESIANPOINTLIST2D(((0.,0.),(4000.,0.),(4000.,1500.),(4000.,3000.),(0.,3000.),(0.,0.)));
        #20=IFCSPACE('b',$,'2',$,$,#5,#21,$,.ELEMENT.,.INTERNAL.,$);
        #21=IFCPRODUCTDEFINITIONSHAPE($,$,(#22));
        #22=IFCSHAPEREPRESENTATION($,'Body','Tessellation',(#23));
        #23=IFCTRIANGULATEDFACESET(#24,$,.T.,((1,3,2),(1,4,3),(5,6,7),(5,7,8)),$);
        #24=IFCCARTESIANPOINTLIST3D(((4200.,0.,0.),(7000.,0.,0.),(7000.,3000.,0.),(4200.,3000.,0.),(4200.,0.,2500.),(7000.,0.,2500.),(7000.,3000.,2500.),(4200.,3000.,2500.)));
        #30=IFCSPACE('c',$,'3',$,$,#5,#31,$,.ELEMENT.,.INTERNAL.,$);
        #31=IFCPRODUCTDEFINITIONSHAPE($,$,(#32));
        #32=IFCSHAPEREPRESENTATION($,'Body','SweptSolid',(#33));
        #33=IFCEXTRUDEDAREASOLID(#34,#36,#6,2500.);
        #34=IFCRECTANGLEPROFILEDEF(.AREA.,$,$,2000.,3000.);
        #35=IFCCARTESIANPOINT((8000.,1500.,0.));
        #36=IFCAXIS2PLACEMENT3D(#35,$,$);
        #40=IFCDOOR('d',$,'Door',$,$,#41,$,$,2010.,900.,$,.SINGLE_SWING_LEFT.,$);
        #41=IFCLOCALPLACEMENT(#5,#42);
        #42=IFCAXIS2PLACEMENT3D(#43,$,#44);
        #43=IFCCARTESIANPOINT((4100.,1000.,0.));
        #44=IFCDIRECTION((0.,1.,0.));
        {more}
        ENDSEC;
        END-ISO-10303-21;
        """;

    [Fact]
    public void Spaces_become_rooms_with_doors()
    {
        var home = new IfcHome(File());
        Assert.Equal((3, 0), (home.Project.Rooms.Count, home.Skipped));
        var (kitchen, middle, open) = (home.Project.Rooms[0], home.Project.Rooms[1], home.Project.Rooms[2]);
        Assert.Equal(("Küche; it's big", 0, 2.5), (kitchen.Name, kitchen.Level, kitchen.Height));
        Assert.Equal([12, 8.4, 6], home.Project.Rooms.Select(r => Math.Round(Tracing.Area(r.Floor), 6)));
        Assert.All(home.Project.Rooms, r => Assert.All(r.Floor, c => Assert.InRange(c.X, 0, 9)));

        // Its leaf goes to -x of the file, which is into the kitchen.
        var (here, there) = (Assert.Single(kitchen.Walls.SelectMany(w => w.Openings)), Assert.Single(middle.Walls.SelectMany(w => w.Openings), o => o.Kind == OpeningKind.Door));
        Assert.Equal((OpeningKind.Door, 0.9, 2.01, true, false), (here.Kind, Math.Round(here.Width, 6), Math.Round(here.Height, 6), here.OpensInward, there.OpensInward));
        static double HingeAt(Room room) => room.Walls.SelectMany(w => w.Openings.Where(o => o.Kind == OpeningKind.Door).Select(o => Tracing.At(w, o.Hinge == Hinge.Start ? o.Offset : o.Offset + o.Width).Y)).Single();
        Assert.Equal((2, 2), (Math.Round(HingeAt(kitchen), 6), Math.Round(HingeAt(middle), 6)));

        Assert.Equal(3, Math.Round(Assert.Single(open.Walls.SelectMany(w => w.Openings), o => o.Kind == OpeningKind.Passage).Width, 6));
        new Project { Name = "Invented" }.Apply(new Edit { Changes = home.Project.Materials.Cast<Part>().Concat(home.Project.Rooms).Select(Change.Add).ToArray() });
    }

    [Fact]
    public void A_damaged_file_ends_the_reading_and_not_the_app()
    {
        // Placed in itself.
        Assert.Equal(1, new IfcHome(File("#50=IFCSPACE('e',$,'5',$,$,#51,#11,$,.ELEMENT.,.INTERNAL.,$);#51=IFCLOCALPLACEMENT(#51,#4);")).Skipped);
        Assert.Throws<FormatException>(() => new IfcHome("glTF"));
        Assert.Throws<FormatException>(() => new IfcHome("ISO-10303-21;DATA;#1=IFCSPACE(" + new string('(', 100_000)));
        var whole = File();
        for (var end = 40; end < whole.Length; end += 97)
            try
            {
                _ = new IfcHome(whole[..end]);
            }
            catch (FormatException)
            {
            }
    }
}
