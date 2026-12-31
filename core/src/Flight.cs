using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace Vistara.Core
{
    /// A place where the drone stops, in metres from the middle: X to the east, Y to the north, height above the take-off.
    /// Heading is clockwise from north, pitch is 0 ahead and -90 straight down.
    public sealed record FlightStop(double X, double Y, double Height, double Heading, double Pitch, bool Photo);

    /// The photos of a house from outside, flown by a drone of DJI that knows waypoints.
    ///
    /// DJI Fly cannot import. But it opens a mission that it has saved itself after something else has replaced its file.
    /// So the user marks the property there with two corners, and this puts the flight into that very file.
    /// Everything else in it stays as DJI Fly wrote it, because the format for these drones is not documented.
    /// The file says where the home is. Nothing of that goes into a project.
    public sealed class Flight
    {
        /// Above what the user calls the highest thing. The height of a drone is not exact.
        public const double Clearance = 8;
        /// The law ends at 120 m in many countries.
        public const double Highest = 115;
        public const double LeastRadius = 5, MostRadius = 80;
        /// DJI Fly refuses more.
        public const int MostStops = 200;
        /// There is a house, whatever the user has typed.
        public const double Lowest = 3;
        /// Metres per second.
        const double Speed = 4;
        const double SecondsForPhoto = 4;
        const double MetresPerDegree = 111320;
        /// The part of the ground that a photo straight down shows for each metre of height, across and along, for 24 mm.
        const double Across = 1.44, Along = 1.08, Step = 0.3;

        readonly List<(string Name, byte[] Data)> rest = new List<(string, byte[])>();
        readonly XDocument mission;
        readonly string missionName;
        readonly double latitude, longitude;

        /// From the middle of the property to its corners.
        public double Radius { get; }

        Flight(string missionName, XDocument mission, List<(string, byte[])> rest)
        {
            (this.missionName, this.mission, this.rest) = (missionName, mission, rest);
            var corners = mission.Descendants().Where(e => e.Name.LocalName == "coordinates").Select(e => e.Value.Split(','))
                .Select(p => p.Length >= 2 && Number(p[1]) is { } north && Number(p[0]) is { } east && Math.Abs(north) <= 85 && Math.Abs(east) <= 180
                    ? (North: north, East: east) : throw new InvalidDataException("A corner is not on earth.")).ToArray();
            // A flight that is already in there would be taken for the property.
            if (corners.Length < 2 || corners.Length > 20)
                throw new InvalidDataException("There are no two corners.");
            latitude = (corners.Min(c => c.North) + corners.Max(c => c.North)) / 2;
            longitude = (corners.Min(c => c.East) + corners.Max(c => c.East)) / 2;
            Radius = corners.Max(c => Math.Sqrt(Math.Pow((c.North - latitude) * MetresPerDegree, 2) + Math.Pow((c.East - longitude) * MetresPerDegree * Shrink, 2)));
        }

        /// A degree to the east is shorter far from the equator.
        double Shrink => Math.Cos(latitude * Math.PI / 180);

        /// A mission as DJI Fly saves it. Throws InvalidDataException if it is something else.
        public static Flight Read(Stream stream)
        {
            try
            {
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read, true);
                var files = archive.Entries.Where(e => !e.FullName.EndsWith("/")).ToArray();
                if (files.Length > 20 || files.Sum(e => e.Length) > 10_000_000)
                    throw new InvalidDataException("That is no mission.");
                (string, XDocument)? mission = null;
                var rest = new List<(string, byte[])>();
                foreach (var file in files)
                {
                    using var from = file.Open();
                    using var data = new MemoryStream();
                    from.CopyTo(data);
                    if (!file.FullName.EndsWith("waylines.wpml"))
                    {
                        rest.Add((file.FullName, data.ToArray()));
                        continue;
                    }
                    data.Position = 0;
                    using var reader = XmlReader.Create(data, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                    mission = (file.FullName, XDocument.Load(reader));
                }
                if (!(mission is var (name, document)) || First(document, "Folder") == null || First(document, "missionConfig") == null)
                    throw new InvalidDataException("That is no mission.");
                return new Flight(name, document, rest);
            }
            catch (XmlException e)
            {
                throw new InvalidDataException("That is no mission.", e);
            }
        }

        /// Three rounds, each higher and steeper than the one before, then rows that look straight down.
        /// `tallest` is the highest thing around, seen from where the drone takes off. Null if this cannot be flown.
        public IReadOnlyList<FlightStop>? Stops(double tallest)
        {
            if (Radius < LeastRadius || Radius > MostRadius || !(tallest >= 0))
                return null;
            tallest = Math.Max(tallest, Lowest);
            var stops = new List<FlightStop>();
            // The middle of a house, also beside high trees.
            var (aim, height) = (Math.Min(tallest / 2, 5), tallest + Clearance);
            foreach (var (share, steep, photos) in new[] { (1.0, 27.0, 36), (0.8, 42.0, 30), (0.6, 57.0, 24) })
            {
                var radius = Reach * share;
                height = Math.Max(height + (stops.Count > 0 ? 4 : 0), aim + Math.Tan(steep * Math.PI / 180) * radius);
                var pitch = -Math.Atan2(height - aim, radius) * 180 / Math.PI;
                // The camera turns at the first stop. A photo right after that would show where it was turned before.
                for (var i = 0; i <= photos; i++)
                {
                    var angle = i * 2 * Math.PI / photos;
                    stops.Add(new FlightStop(Math.Sin(angle) * radius, Math.Cos(angle) * radius, height, Turned(angle * 180 / Math.PI + 180), pitch, i > 0));
                }
            }
            height = Math.Max(height, tallest + 0.8 * Radius);
            // How far apart the photos may be is decided by the roof, which is nearer than the ground.
            var (across, along) = ((height - tallest) * Across * Step, (height - tallest) * Along * Step);
            var (columns, rows) = ((int)Math.Ceiling(Radius / across), (int)Math.Ceiling(Radius / along));
            var turns = true;
            for (var c = -columns; c <= columns; c++)
            {
                var column = Enumerable.Range(-rows, 2 * rows + 1).Select(r => (X: c * across, Y: r * along)).Where(p => Math.Sqrt(p.X * p.X + p.Y * p.Y) <= Radius + along / 2).ToArray();
                foreach (var (x, y) in (c + columns) % 2 == 0 ? column : column.Reverse())
                {
                    stops.Add(new FlightStop(x, y, height, 0, -90, !turns));
                    turns = false;
                }
            }
            return height <= Highest && stops.Count <= MostStops ? stops : null;
        }

        /// The first round, the widest one.
        public double Reach => Radius + 10;

        public static TimeSpan Time(IReadOnlyList<FlightStop> stops) => TimeSpan.FromSeconds(
            stops.Zip(stops.Skip(1), (a, b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2) + Math.Pow(a.Height - b.Height, 2))).Sum() / Speed + stops.Count * SecondsForPhoto);

        /// The file that takes the place of the one that was read.
        public void Write(IReadOnlyList<FlightStop> stops, Stream to)
        {
            var document = new XDocument(mission);
            var config = First(document, "missionConfig")!;
            var wpml = config.Name.Namespace;
            // If the connection is lost it comes back, and at the end too.
            Set(config, "finishAction", "goHome");
            Set(config, "exitOnRCLost", "executeLostAction");
            Set(config, "executeRCLostAction", "goBack");
            var folders = document.Descendants().Where(e => e.Name.LocalName == "Folder").ToArray();
            foreach (var other in folders.Skip(1))
                other.Remove();
            var folder = folders[0];
            var kml = folder.Name.Namespace;
            foreach (var old in folder.Elements().Where(e => e.Name.LocalName == "Placemark" || e.Name.LocalName == "startActionGroup").ToArray())
                old.Remove();
            Set(folder, "executeHeightMode", "relativeToStartPoint");
            Set(folder, "autoFlightSpeed", Text(Speed));
            var (group, action) = (0, 0);
            for (var i = 0; i < stops.Count; i++)
            {
                var stop = stops[i];
                var place = new XElement(kml + "Placemark",
                    new XElement(kml + "Point", new XElement(kml + "coordinates",
                        (longitude + stop.X / MetresPerDegree / Shrink).ToString("F8", CultureInfo.InvariantCulture) + "," + (latitude + stop.Y / MetresPerDegree).ToString("F8", CultureInfo.InvariantCulture))),
                    E("index", i), E("executeHeight", Text(stop.Height)), E("waypointSpeed", Text(Speed)),
                    // Toward a point of interest the drone would aim the camera itself, at the ground.
                    E("waypointHeadingParam", E("waypointHeadingMode", "smoothTransition"), E("waypointHeadingAngle", Text(stop.Heading)), E("waypointPoiPoint", "0.000000,0.000000,0.000000"),
                        E("waypointHeadingAngleEnable", 1), E("waypointHeadingPathMode", "followBadArc"), E("waypointHeadingPoiIndex", 0)),
                    E("waypointTurnParam", E("waypointTurnMode", "toPointAndStopWithDiscontinuityCurvature"), E("waypointTurnDampingDist", 0)),
                    E("useStraightLine", 1));
                var actions = new List<XElement>();
                if (i == 0 || Math.Abs(stops[i - 1].Pitch - stop.Pitch) > 0.05)
                    actions.Add(Action("gimbalRotate", E("gimbalHeadingYawBase", "aircraft"), E("gimbalRotateMode", "absoluteAngle"), E("gimbalPitchRotateEnable", 1), E("gimbalPitchRotateAngle", Text(stop.Pitch)),
                        E("gimbalRollRotateEnable", 0), E("gimbalRollRotateAngle", 0), E("gimbalYawRotateEnable", 0), E("gimbalYawRotateAngle", 0), E("gimbalRotateTimeEnable", 0), E("gimbalRotateTime", 0), E("payloadPositionIndex", 0)));
                if (stop.Photo)
                    actions.Add(Action("takePhoto", E("fileSuffix", "vistara" + i.ToString(CultureInfo.InvariantCulture)), E("payloadPositionIndex", 0)));
                if (actions.Count > 0)
                    place.Add(E("actionGroup", E("actionGroupId", ++group), E("actionGroupStartIndex", i), E("actionGroupEndIndex", i), E("actionGroupMode", "sequence"),
                        E("actionTrigger", E("actionTriggerType", "reachPoint")), actions));
                place.Add(E("waypointGimbalHeadingParam", E("waypointGimbalPitchAngle", Text(stop.Pitch)), E("waypointGimbalYawAngle", 0)));
                folder.Add(place);
            }

            using var archive = new ZipArchive(to, ZipArchiveMode.Create, true);
            foreach (var (name, data) in rest)
                using (var entry = archive.CreateEntry(name).Open())
                    entry.Write(data, 0, data.Length);
            using var file = archive.CreateEntry(missionName).Open();
            using var writer = XmlWriter.Create(file, new XmlWriterSettings { Indent = true, Encoding = new System.Text.UTF8Encoding(false) });
            document.Save(writer);

            XElement E(string name, params object[] content) => new XElement(wpml + name, content);
            XElement Action(string what, params object[] parameters) => E("action", E("actionId", ++action), E("actionActuatorFunc", what), E("actionActuatorFuncParam", parameters));
            void Set(XElement of, string name, string value)
            {
                if (of.Element(wpml + name) is { } there)
                    there.Value = value;
                else
                    of.Add(E(name, value));
            }
        }

        static XElement? First(XContainer document, string name) => document.Descendants().FirstOrDefault(e => e.Name.LocalName == name);

        /// What somebody types for the highest thing. A number alone means metres or feet here, not centimetres as for furniture.
        public static bool TryReadHeight(string text, Units units, out double metres) =>
            Length.TryRead(Number(text.Replace(',', '.')) != null ? text.Trim() + (units == Units.Imperial ? " ft" : " m") : text, units, out metres) && metres >= 0;

        /// From -180 to 180.
        static double Turned(double degrees) => degrees - 360 * Math.Floor((degrees + 180) / 360);

        static string Text(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);

        static double? Number(string text) => double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && !double.IsNaN(value) && !double.IsInfinity(value) ? value : (double?)null;
    }
}