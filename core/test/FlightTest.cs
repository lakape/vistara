using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Xunit;

namespace Vistara.Core.Test;

/// A mistake here flies a drone into a tree.
public class FlightTest
{
    const double Latitude = 45, Longitude = -30;

    [Theory]
    [InlineData(4, 4, 0)]
    [InlineData(15, 10, 12)]
    [InlineData(30, 40, 25)]
    [InlineData(50, 55, 8)]
    [InlineData(6, 6, 60)]
    public void Flight_stays_above_everything_and_below_the_limit(double east, double north, double tallest)
    {
        var flight = Flight.Read(Mission(east, north));
        Assert.Equal(Math.Sqrt(east * east + north * north), flight.Radius, 0.05);
        var stops = flight.Stops(tallest)!;
        Assert.InRange(stops.Count, 60, Flight.MostStops);
        Assert.InRange(stops.Count(s => s.Photo), 60, 300);
        Assert.All(stops, s =>
        {
            Assert.InRange(s.Height, Math.Max(tallest, Flight.Lowest) + Flight.Clearance, Flight.Highest);
            Assert.InRange(Math.Sqrt(s.X * s.X + s.Y * s.Y), 0, flight.Reach + 0.001);
            Assert.InRange(s.Pitch, -90, -20);
            Assert.InRange(s.Heading, -180, 180);
        });
        // It never comes down between two stops, and the camera has always turned before a photo.
        Assert.All(stops.Zip(stops.Skip(1)), p => Assert.True(p.Second.Height >= p.First.Height && (!p.Second.Photo || Math.Abs(p.First.Pitch - p.Second.Pitch) < 0.001)));
        // On the rounds it looks to the middle.
        Assert.All(stops.Where(s => s.Pitch > -89), s => Assert.Equal(0, s.X * Math.Cos(s.Heading * Math.PI / 180) - s.Y * Math.Sin(s.Heading * Math.PI / 180), 0.001));
        Assert.All(stops.Where(s => s.Pitch > -89), s => Assert.True(s.X * Math.Sin(s.Heading * Math.PI / 180) + s.Y * Math.Cos(s.Heading * Math.PI / 180) < 0));
    }

    [Theory]
    [InlineData("12", Units.Metric, 12)]
    [InlineData("12,5", Units.Metric, 12.5)]
    [InlineData(" 12 m", Units.Metric, 12)]
    [InlineData("40", Units.Imperial, 12.192)]
    [InlineData("40 ft", Units.Imperial, 12.192)]
    public void Height_without_a_unit_is_not_in_centimetres(string text, Units units, double metres)
    {
        Assert.True(Flight.TryReadHeight(text, units, out var read));
        Assert.Equal(metres, read, 0.001);
        Assert.False(Flight.TryReadHeight("-3", units, out _));
        Assert.False(Flight.TryReadHeight("high", units, out _));
    }

    [Fact]
    public void What_cannot_be_flown_gives_no_flight()
    {
        Assert.Null(Flight.Read(Mission(10, 10)).Stops(105));
        Assert.Null(Flight.Read(Mission(10, 10)).Stops(double.NaN));
        Assert.Null(Flight.Read(Mission(1, 1)).Stops(10));
        Assert.Null(Flight.Read(Mission(80, 80)).Stops(10));
    }

    [Fact]
    public void Mission_of_the_controller_gets_the_flight_and_keeps_the_rest()
    {
        var flight = Flight.Read(Mission(15, 10));
        var stops = flight.Stops(12)!;
        var file = new MemoryStream();
        flight.Write(stops, file);
        file.Position = 0;
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        Assert.Equal("as it was", new StreamReader(archive.GetEntry("wpmz/template.kml")!.Open()).ReadToEnd());
        var mission = XDocument.Load(archive.GetEntry("wpmz/waylines.wpml")!.Open());
        XNamespace kml = "http://www.opengis.net/kml/2.2", wpml = "http://www.uav.com/wpmz/1.0.2";
        Assert.Equal("68", mission.Descendants(wpml + "droneEnumValue").Single().Value);
        Assert.Equal("goHome", mission.Descendants(wpml + "finishAction").Single().Value);
        Assert.Equal("goBack", mission.Descendants(wpml + "executeRCLostAction").Single().Value);
        Assert.Equal("relativeToStartPoint", mission.Descendants(wpml + "executeHeightMode").Single().Value);
        var places = mission.Descendants(kml + "Placemark").ToArray();
        Assert.Equal(stops.Count, places.Length);
        Assert.Equal(stops.Count(s => s.Photo), mission.Descendants(wpml + "actionActuatorFunc").Count(a => a.Value == "takePhoto"));
        for (var i = 0; i < places.Length; i++)
        {
            Assert.Equal(i.ToString(), places[i].Element(wpml + "index")!.Value);
            var at = places[i].Descendants(kml + "coordinates").Single().Value.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            Assert.Equal(stops[i].X, (at[0] - Longitude) * 111320 * Math.Cos(Latitude * Math.PI / 180), 0.01);
            Assert.Equal(stops[i].Y, (at[1] - Latitude) * 111320, 0.01);
            Assert.Equal(stops[i].Height, double.Parse(places[i].Element(wpml + "executeHeight")!.Value, System.Globalization.CultureInfo.InvariantCulture), 0.06);
        }
    }

    [Fact]
    public void Other_files_are_refused()
    {
        Assert.Throws<InvalidDataException>(() => Flight.Read(new MemoryStream(Encoding.UTF8.GetBytes("no archive"))));
        Assert.Throws<InvalidDataException>(() => Flight.Read(Archive("<kml><Folder/></kml>")));
        Assert.Throws<InvalidDataException>(() => Flight.Read(Archive("<!DOCTYPE a [<!ENTITY b SYSTEM \"file:///c\">]><kml>&b;</kml>")));
        Assert.Throws<InvalidDataException>(() => Flight.Read(Archive("not xml")));
    }

    static MemoryStream Mission(double east, double north)
    {
        string Corner(int side) => FormattableString.Invariant($"<Placemark><Point><coordinates>\n {Longitude + side * east / 111320 / Math.Cos(Latitude * Math.PI / 180)},{Latitude + side * north / 111320}\n</coordinates></Point></Placemark>");
        return Archive($"""
            <kml xmlns="http://www.opengis.net/kml/2.2" xmlns:wpml="http://www.uav.com/wpmz/1.0.2"><Document>
            <wpml:missionConfig><wpml:finishAction>noAction</wpml:finishAction><wpml:droneInfo><wpml:droneEnumValue>68</wpml:droneEnumValue></wpml:droneInfo></wpml:missionConfig>
            <Folder><wpml:templateId>0</wpml:templateId>{Corner(-1)}{Corner(1)}</Folder></Document></kml>
            """);
    }

    static MemoryStream Archive(string mission)
    {
        var file = new MemoryStream();
        using (var archive = new ZipArchive(file, ZipArchiveMode.Create, true))
            foreach (var (name, text) in new[] { ("wpmz/template.kml", "as it was"), ("wpmz/waylines.wpml", mission) })
                using (var writer = new StreamWriter(archive.CreateEntry(name).Open()))
                    writer.Write(text);
        file.Position = 0;
        return file;
    }
}