using System;
using System.Collections.Generic;
using System.Linq;

namespace Vistara.Core
{
    /// Makes rooms of the spaces in an IFC file, with its doors and windows. Nothing else is taken from it: such a file also names people, companies and the address.
    public sealed class IfcHome
    {
        /// From a space to the opening in its wall: plaster and tiles.
        const double Near = 0.15;
        const double Smallest = 0.2;

        readonly StepFile file;
        readonly double metre;
        /// Placements in placements that end in themselves would never end.
        int depth;

        public Project Project { get; private set; } = new Project();
        /// Spaces whose shape cannot be a room here.
        public int Skipped { get; private set; }

        public IfcHome(string text)
        {
            file = new StepFile(text);
            metre = Unit();
            var home = new Project();
            // A storey without a place is at zero as well.
            var ground = file.All("IFCBUILDINGSTOREY").Select(i => file[i]).OrderBy(s => Math.Abs(Optional(s, 9))).Select(s => PlaceOf(s).At.Z).DefaultIfEmpty(0).First();
            var spaces = new List<(string Name, Vec2[] Floor, double Level, double Height)>();
            foreach (var space in file.All("IFCSPACE").Select(i => file[i]))
            {
                if (space.Values.Contains(".EXTERNAL.") || space.Values.Contains(".GFA."))
                    continue;
                try
                {
                    if (Floor(Shape(space)) is { } floor)
                        spaces.Add((Name(space), floor.Corners, floor.Level - ground, floor.Height));
                    else
                        Skipped++;
                }
                catch (FormatException)
                {
                    Skipped++;
                }
            }
            if (spaces.Count == 0)
                return;
            // Some files count from the middle of a country, which would be too far for exact pictures and says where the home is.
            var corner = new Vec2(spaces.Min(s => s.Floor.Min(c => c.X)), spaces.Min(s => s.Floor.Min(c => c.Y)));
            foreach (var space in spaces)
            {
                if (!(Tracing.AddRoom(home, space.Floor.Select(c => new Vec2(c.X - corner.X, c.Y - corner.Y)).ToArray(), space.Level, space.Height) is { } edit))
                {
                    Skipped++;
                    continue;
                }
                home = home.Apply(edit);
                home = home with { Rooms = home.Rooms.Select((r, i) => i == home.Rooms.Count - 1 ? r with { Name = space.Name } : r).ToArray() };
            }
            var holes = Holes().Select(h => h.Moved(-corner.X, -ground, -corner.Y)).ToArray();
            var rooms = home.Rooms.Select(r => r with { Walls = r.Walls.Select(w => w with { Openings = In(r, w, holes, home.Rooms) }).ToArray() }).ToArray();
            Project = home with { Rooms = rooms, Daylight = Day(home.Daylight) };
        }

        // What the rooms are made of

        /// The outline of the lowest level face. Triangles of one floor lose the edges between them.
        static (Vec2[] Corners, double Level, double Height)? Floor(List<Vec3[]> faces)
        {
            if (faces.Count == 0)
                return null;
            var (low, high) = (faces.Min(f => f.Min(p => p.Z)), faces.Max(f => f.Max(p => p.Z)));
            if (high - low < 1)
                return null;
            var edges = new Dictionary<((long, long), (long, long)), (Vec2 A, Vec2 B)>();
            static (long, long) Key(Vec2 p) => ((long)Math.Round(p.X * 1000), (long)Math.Round(p.Y * 1000));
            foreach (var face in faces.Where(f => f.All(p => p.Z < low + 0.01)))
                for (var i = 0; i < face.Length; i++)
                {
                    // From above, z of the file is up and its y goes to the back.
                    var (a, b) = (new Vec2(face[i].X, -face[i].Y), new Vec2(face[(i + 1) % face.Length].X, -face[(i + 1) % face.Length].Y));
                    var (from, to) = (Key(a), Key(b));
                    if (from.Equals(to))
                        continue;
                    var key = from.CompareTo(to) < 0 ? (from, to) : (to, from);
                    if (!edges.Remove(key))
                        edges[key] = (a, b);
                }
            Vec2[]? largest = null;
            while (edges.Count > 0)
            {
                var (key, first) = edges.First();
                edges.Remove(key);
                var loop = new List<Vec2> { first.A };
                var next = first.B;
                while (!Key(next).Equals(Key(first.A)))
                {
                    loop.Add(next);
                    var on = edges.Where(e => e.Key.Item1.Equals(Key(next)) || e.Key.Item2.Equals(Key(next))).ToArray();
                    if (on.Length == 0)
                        break;
                    edges.Remove(on[0].Key);
                    next = Key(on[0].Value.A).Equals(Key(next)) ? on[0].Value.B : on[0].Value.A;
                }
                var straight = Straight(loop);
                if (straight.Length > 2 && (largest == null || Tracing.Area(straight) > Tracing.Area(largest)))
                    largest = straight;
            }
            return largest == null ? ((Vec2[], double, double)?)null : (largest, low, high - low);
        }

        /// Without corners that lie on the line between their neighbours.
        static Vec2[] Straight(List<Vec2> loop)
        {
            for (var i = 0; i < loop.Count && loop.Count > 2;)
            {
                var (a, b, c) = (loop[(i + loop.Count - 1) % loop.Count], loop[i], loop[(i + 1) % loop.Count]);
                var length = Tracing.Distance(a, c);
                var away = length < 0.001 ? 0 : Math.Abs((c.X - a.X) * (b.Y - a.Y) - (c.Y - a.Y) * (b.X - a.X)) / length;
                if (away < 0.002)
                    loop.RemoveAt(i);
                else
                    i++;
            }
            return loop.ToArray();
        }

        /// Something that goes through a wall. Points are x and z from above and the height.
        sealed class Hole
        {
            public OpeningKind Kind;
            public Vec3[] Points = Array.Empty<Vec3>();
            /// 0 if the file does not say it.
            public double Width;
            /// From the hinge along the leaf, and where the leaf goes to. Null if it is not known.
            public (Vec2 Along, Vec2 To)? Leaf;

            public Hole Moved(double x, double y, double z) => new Hole { Kind = Kind, Width = Width, Leaf = Leaf, Points = Points.Select(p => new Vec3(p.X + x, p.Y + y, p.Z + z)).ToArray() };
        }

        IEnumerable<Hole> Holes()
        {
            var fills = new Dictionary<int, int>();
            foreach (var relation in file.All("IFCRELFILLSELEMENT").Select(i => file[i]))
                if (relation.Values.Count > 5 && relation.Values[4] is StepFile.Link hole && relation.Values[5] is StepFile.Link filling)
                    fills[filling.Id] = hole.Id;
            var swings = new Dictionary<int, string>();
            foreach (var relation in file.All("IFCRELDEFINESBYTYPE").Select(i => file[i]))
                if (relation.Values.Count > 5 && relation.Values[4] is IReadOnlyList<object?> parts && relation.Values[5] is StepFile.Link type && Swing(file[type.Id]) is { } swing)
                    foreach (var part in parts.OfType<StepFile.Link>())
                        swings[part.Id] = swing;

            foreach (var (type, kind) in new[] { ("IFCDOOR", OpeningKind.Door), ("IFCDOORSTANDARDCASE", OpeningKind.Door), ("IFCWINDOW", OpeningKind.Window), ("IFCWINDOWSTANDARDCASE", OpeningKind.Window) })
                foreach (var id in file.All(type))
                    if (Try(() => Filled(file[id], kind, fills.TryGetValue(id, out var hole) ? file[hole] : null, swings.TryGetValue(id, out var swing) ? swing : null)) is { } found)
                        yield return found;
            var filled = new HashSet<int>(fills.Values);
            foreach (var id in file.All("IFCOPENINGELEMENT").Where(i => !filled.Contains(i)))
                if (Try(() => new Hole { Kind = OpeningKind.Passage, Points = Above(Shape(file[id])) }) is { } passage && passage.Points.Length > 0)
                    yield return passage;

            static Hole? Try(Func<Hole> make)
            {
                try
                {
                    return make();
                }
                catch (FormatException)
                {
                    return null;
                }
            }
        }

        Hole Filled(StepFile.Entry part, OpeningKind kind, StepFile.Entry? hole, string? swing)
        {
            var (height, width) = (Optional(part, 8) * metre, Optional(part, 9) * metre);
            var place = PlaceOf(part);
            Vec3[] points;
            try
            {
                points = hole == null ? Array.Empty<Vec3>() : Above(Shape(hole));
            }
            catch (FormatException)
            {
                points = Array.Empty<Vec3>();
            }
            // By the rules of IFC it starts at its place and goes along x.
            if (points.Length == 0 && width > 0 && height > 0)
                points = Above(new List<Vec3[]> { new[] { place.Map(new Vec3(0, -0.2, 0)), place.Map(new Vec3(width, 0.2, height)), place.Map(new Vec3(0, 0.2, 0)), place.Map(new Vec3(width, -0.2, 0)) } });
            if (points.Length == 0)
                throw new FormatException("It has no size.");
            swing = Swing(part) ?? swing;
            var along = new Vec2(place.X.X, -place.X.Y);
            return new Hole
            {
                Kind = kind,
                Points = points,
                Width = width,
                // Seen along y, which is where the leaf goes to.
                Leaf = kind != OpeningKind.Door || swing == null ? ((Vec2, Vec2)?)null
                    : (swing.EndsWith("LEFT.", StringComparison.Ordinal) ? along : new Vec2(-along.X, -along.Y), new Vec2(place.Y.X, -place.Y.Y)),
            };
        }

        /// Only doors with one leaf.
        static string? Swing(StepFile.Entry part) => part.Values.OfType<string>().FirstOrDefault(v => v == ".SINGLE_SWING_LEFT." || v == ".SINGLE_SWING_RIGHT.");

        static Vec3[] Above(List<Vec3[]> faces) => faces.SelectMany(f => f).Select(p => new Vec3(p.X, p.Z, -p.Y)).ToArray();

        static Opening[] In(Room room, Wall wall, Hole[] holes, IReadOnlyList<Room> rooms)
        {
            var length = Tracing.Distance(wall.Start, wall.End);
            var (x, y) = ((wall.End.X - wall.Start.X) / length, (wall.End.Y - wall.Start.Y) / length);
            var openings = new List<Opening>();
            var middle = Tracing.At(wall, length / 2);
            var side = Tracing.Contains(room, new Vec2(middle.X - y * 0.02, middle.Y + x * 0.02)) ? 1 : -1;

            // Doors and windows first: what is around them is often a second hole.
            foreach (var hole in holes)
            {
                var along = hole.Points.Select(p => (p.X - wall.Start.X) * x + (p.Z - wall.Start.Y) * y).ToArray();
                var away = hole.Points.Select(p => (p.Z - wall.Start.Y) * x - (p.X - wall.Start.X) * y).ToArray();
                var (from, to, before, behind) = (along.Min(), along.Max(), away.Min(), away.Max());
                if (before > Near || behind < -Near)
                    continue;
                // Beside a corner it touches the other wall too, but there it is as wide as the wall is thick.
                var width = hole.Width > 0 ? hole.Width : Math.Max(to - from, behind - before);
                if (Math.Abs(to - from - width) > Math.Abs(behind - before - width))
                    continue;
                var (low, high) = (hole.Points.Min(p => p.Y) - room.Level, hole.Points.Max(p => p.Y) - room.Level);
                if (hole.Kind != OpeningKind.Window && (low > 0.3 || high < 1.8))
                    continue;
                Take(hole.Kind, from, to, hole.Kind == OpeningKind.Window ? low : 0, high, hole.Leaf);
            }

            // Where 2 spaces touch each other there is no wall.
            foreach (var other in rooms.Where(r => r.Id != room.Id && Math.Abs(r.Level - room.Level) < Storeys.Least).SelectMany(r => r.Walls.Select(w => (Room: r, Wall: w))))
            {
                var (first, second) = (Tracing.Beside(wall, other.Wall.Start), Tracing.Beside(wall, other.Wall.End));
                double Off(Vec2 p) => Math.Abs((p.Y - wall.Start.Y) * x - (p.X - wall.Start.X) * y);
                if (Off(other.Wall.Start) < 0.02 && Off(other.Wall.End) < 0.02 && Math.Min(length, Math.Max(first.Along, second.Along)) - Math.Max(0, Math.Min(first.Along, second.Along)) > 0.5)
                    Take(OpeningKind.Passage, Math.Min(first.Along, second.Along), Math.Max(first.Along, second.Along), 0, Math.Min(room.Height, other.Room.Level + other.Room.Height - room.Level), null);
            }
            return openings.OrderBy(o => o.Offset).ToArray();

            void Take(OpeningKind kind, double from, double to, double low, double high, (Vec2 Along, Vec2 To)? leaf)
            {
                (from, to) = (Math.Max(0, from), Math.Min(length, to));
                (low, high) = (low < 0.05 ? 0 : low, Math.Min(room.Height, high));
                if (to - from < Smallest || high - low < Smallest || openings.Any(o => o.Offset < to && o.Offset + o.Width > from))
                    return;
                openings.Add(new Opening
                {
                    Kind = kind,
                    Offset = from,
                    Width = to - from,
                    Sill = low,
                    Height = high - low,
                    Hinge = leaf == null ? Hinge.None : leaf.Value.Along.X * x + leaf.Value.Along.Y * y > 0 ? Hinge.Start : Hinge.End,
                    OpensInward = leaf != null && (leaf.Value.To.Y * x - leaf.Value.To.X * y) * side > 0,
                });
            }
        }

        static string Name(StepFile.Entry space)
        {
            var name = (space.Values.Count > 7 ? space.Values[7] as string : null) is { Length: > 0 } called ? called : space.Values.Count > 2 ? space.Values[2] as string ?? "" : "";
            return name.Trim().Length > 60 ? name.Trim().Substring(0, 60) : name.Trim();
        }

        /// Where the sun stands. Whole degrees, as everywhere.
        Daylight Day(Daylight usual)
        {
            var day = usual;
            foreach (var site in file.All("IFCSITE").Select(i => file[i]).Take(1))
                if (site.Values.Count > 10 && site.Values[9] is IReadOnlyList<object?> { Count: > 0 } north && north[0] is double latitude && site.Values[10] is IReadOnlyList<object?> { Count: > 0 } east && east[0] is double longitude
                    && Math.Abs(latitude) <= 66 && Math.Abs(longitude) <= 180)
                    day = day with { Latitude = (int)latitude, Longitude = (int)longitude, UtcOffset = Math.Round(longitude / 15) };
            foreach (var context in file.All("IFCGEOMETRICREPRESENTATIONCONTEXT").Select(i => file[i]))
                if (context.Values.Count > 5 && context.Values[1] as string == "Model" && context.Values[5] is StepFile.Link link && Numbers(file[link.Id], 0) is { Length: > 1 } up)
                    return day with { North = (Math.Round(Math.Atan2(up[0], up[1]) * 180 / Math.PI) + 360) % 360 };
            return day;
        }

        double Unit()
        {
            foreach (var units in file.All("IFCUNITASSIGNMENT").Select(i => file[i]))
                foreach (var link in (units.Values[0] as IReadOnlyList<object?> ?? Array.Empty<object?>()).OfType<StepFile.Link>())
                    if (file[link.Id] is var unit && unit.Values.Count > 3 && unit.Values[1] as string == ".LENGTHUNIT.")
                        return Metres(unit);
            return 1;

            double Metres(StepFile.Entry unit)
            {
                if (unit.Type == "IFCSIUNIT")
                    return unit.Values[2] switch { null => 1, ".MILLI." => 0.001, ".CENTI." => 0.01, ".DECI." => 0.1, ".KILO." => 1000, _ => throw new FormatException("An unusual unit.") };
                var measure = At(unit, 3);
                return measure.Values[0] is StepFile.Entry { Values: { Count: 1 } } value && value.Values[0] is double number && number > 0 ? number * Metres(At(measure, 1)) : throw new FormatException("An unusual unit.");
            }
        }

        // Shapes

        /// A place in another one.
        readonly struct Frame
        {
            public static readonly Frame None = new Frame(default, new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1));
            public Frame(Vec3 at, Vec3 x, Vec3 y, Vec3 z) => (At, X, Y, Z) = (at, x, y, z);
            public Vec3 At { get; }
            public Vec3 X { get; }
            public Vec3 Y { get; }
            public Vec3 Z { get; }
            public Vec3 Turn(Vec3 p) => new Vec3(X.X * p.X + Y.X * p.Y + Z.X * p.Z, X.Y * p.X + Y.Y * p.Y + Z.Y * p.Z, X.Z * p.X + Y.Z * p.Y + Z.Z * p.Z);
            public Vec3 Map(Vec3 p) => Add(Turn(p), At);
            public Frame Of(Frame inner) => new Frame(Map(inner.At), Turn(inner.X), Turn(inner.Y), Turn(inner.Z));
        }

        static Vec3 Add(Vec3 a, Vec3 b, double times = 1) => new Vec3(a.X + b.X * times, a.Y + b.Y * times, a.Z + b.Z * times);
        static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        static Vec3 Cross(Vec3 a, Vec3 b) => new Vec3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        static Vec3 Unit(Vec3 a) => Math.Sqrt(Dot(a, a)) is var length && length > 1e-9 ? new Vec3(a.X / length, a.Y / length, a.Z / length) : throw new FormatException("A direction without a length.");

        StepFile.Entry At(StepFile.Entry of, int index) => index < of.Values.Count && of.Values[index] is StepFile.Link link ? file[link.Id] : throw new FormatException($"{of.Type} is not complete.");
        StepFile.Entry? Maybe(StepFile.Entry of, int index) => index < of.Values.Count && of.Values[index] is StepFile.Link link ? file[link.Id] : null;
        IEnumerable<StepFile.Entry> Each(StepFile.Entry of, int index) => index < of.Values.Count && of.Values[index] is IReadOnlyList<object?> all ? all.OfType<StepFile.Link>().Select(l => file[l.Id]) : throw new FormatException($"{of.Type} is not complete.");
        static double Optional(StepFile.Entry of, int index) => index < of.Values.Count && of.Values[index] is double number ? number : 0;
        static double[] Numbers(StepFile.Entry of, int index) => index < of.Values.Count ? Numbers(of.Values[index]) : throw new FormatException($"{of.Type} is not complete.");
        static double[] Numbers(object? list) => list is IReadOnlyList<object?> all && all.All(v => v is double) ? all.Cast<double>().ToArray() : throw new FormatException("Not a list of numbers.");

        /// Lengths in metres.
        Vec3 Point(StepFile.Entry point) => point.Type == "IFCCARTESIANPOINT" ? Point(Numbers(point, 0)) : throw new FormatException("Not a point.");
        Vec3 Point(double[] p) => p.Length >= 2 ? new Vec3(p[0] * metre, p[1] * metre, p.Length > 2 ? p[2] * metre : 0) : throw new FormatException("Not a point.");
        static Vec3 Direction(StepFile.Entry direction) => Numbers(direction, 0) is { Length: >= 2 } d ? Unit(new Vec3(d[0], d[1], d.Length > 2 ? d[2] : 0)) : throw new FormatException("Not a direction.");

        T Deeper<T>(Func<T> read)
        {
            if (++depth > 100)
                throw new FormatException("Nested too deeply.");
            try
            {
                return read();
            }
            finally
            {
                depth--;
            }
        }

        Frame PlaceOf(StepFile.Entry part) => Maybe(part, 5) is { } place ? Placed(place) : Frame.None;

        Frame Placed(StepFile.Entry place) => Deeper(() =>
        {
            if (place.Type != "IFCLOCALPLACEMENT")
                throw new FormatException("An unusual placement.");
            var own = Axes(At(place, 1));
            return Maybe(place, 0) is { } outer ? Placed(outer).Of(own) : own;
        });

        Frame Axes(StepFile.Entry axes)
        {
            var isFlat = axes.Type == "IFCAXIS2PLACEMENT2D";
            var z = !isFlat && Maybe(axes, 1) is { } up ? Direction(up) : new Vec3(0, 0, 1);
            var ahead = Maybe(axes, isFlat ? 1 : 2) is { } right ? Direction(right) : Math.Abs(z.X) < 0.9 ? new Vec3(1, 0, 0) : new Vec3(0, 1, 0);
            var x = Unit(Add(ahead, z, -Dot(ahead, z)));
            return new Frame(Point(At(axes, 0)), x, Cross(z, x), z);
        }

        /// The faces of a part in the home. Of an extrusion only both ends.
        List<Vec3[]> Shape(StepFile.Entry part)
        {
            var place = PlaceOf(part);
            var faces = new List<Vec3[]>();
            foreach (var shape in Each(At(part, 6), 2).Where(s => s.Values.Count > 3 && (s.Values[1] == null || s.Values[1] as string == "Body")))
                foreach (var item in Each(shape, 3))
                    faces.AddRange(Item(item, place));
            return faces;
        }

        List<Vec3[]> Item(StepFile.Entry item, Frame place) => Deeper(() =>
        {
            var faces = new List<Vec3[]>();
            switch (item.Type)
            {
                case "IFCEXTRUDEDAREASOLID":
                    {
                        var own = Maybe(item, 1) is { } axes ? place.Of(Axes(axes)) : place;
                        var profile = Profile(At(item, 0));
                        var way = Direction(At(item, 2));
                        var far = Optional(item, 3) * metre;
                        foreach (var end in new[] { 0, far })
                            faces.Add(profile.Select(p => own.Map(Add(p, way, end))).ToArray());
                        break;
                    }
                // What is cut away is mostly the roof above.
                case "IFCBOOLEANCLIPPINGRESULT":
                case "IFCBOOLEANRESULT":
                    return Item(At(item, 1), place);
                case "IFCFACETEDBREP":
                case "IFCFACETEDBREPWITHVOIDS":
                case "IFCADVANCEDBREP":
                    Shell(At(item, 0));
                    break;
                case "IFCSHELLBASEDSURFACEMODEL":
                case "IFCFACEBASEDSURFACEMODEL":
                    foreach (var shell in Each(item, 0))
                        Shell(shell);
                    break;
                case "IFCPOLYGONALFACESET":
                    {
                        var points = List(At(item, 0));
                        foreach (var face in Each(item, 2))
                            faces.Add(Numbers(face, 0).Select(i => place.Map(Pick(points, i))).ToArray());
                        break;
                    }
                case "IFCTRIANGULATEDFACESET":
                    {
                        var points = List(At(item, 0));
                        foreach (var triangle in item.Values.Count > 3 && item.Values[3] is IReadOnlyList<object?> all ? all : throw new FormatException("There are no triangles."))
                            faces.Add(Numbers(triangle).Select(i => place.Map(Pick(points, i))).ToArray());
                        break;
                    }
                case "IFCMAPPEDITEM":
                    {
                        var source = At(item, 0);
                        var to = At(item, 1);
                        var x = Maybe(to, 0) is { } ahead ? Direction(ahead) : new Vec3(1, 0, 0);
                        var z = Maybe(to, 4) is { } up ? Direction(up) : new Vec3(0, 0, 1);
                        var y = Maybe(to, 1) is { } aside ? Direction(aside) : Cross(z, x);
                        var scale = Optional(to, 3) is var s && s > 0 ? s : 1;
                        static Vec3 Times(Vec3 a, double by) => new Vec3(a.X * by, a.Y * by, a.Z * by);
                        var moved = place.Of(new Frame(Point(At(to, 2)), Times(x, scale), Times(y, scale), Times(z, scale)));
                        // From the origin of the source, which is where it says it is.
                        var origin = Axes(At(source, 0));
                        var back = new Frame(new Vec3(-Dot(origin.At, origin.X), -Dot(origin.At, origin.Y), -Dot(origin.At, origin.Z)),
                            new Vec3(origin.X.X, origin.Y.X, origin.Z.X), new Vec3(origin.X.Y, origin.Y.Y, origin.Z.Y), new Vec3(origin.X.Z, origin.Y.Z, origin.Z.Z));
                        foreach (var part in Each(At(source, 1), 3))
                            faces.AddRange(Item(part, moved.Of(back)));
                        break;
                    }
                default:
                    throw new FormatException($"{item.Type} is not read.");
            }
            return faces;

            void Shell(StepFile.Entry shell)
            {
                foreach (var face in Each(shell, 0))
                {
                    var bounds = Each(face, 0).ToArray();
                    var outer = bounds.FirstOrDefault(b => b.Type == "IFCFACEOUTERBOUND") ?? bounds.FirstOrDefault() ?? throw new FormatException("A face without an edge.");
                    var loop = At(outer, 0);
                    var points = loop.Type == "IFCEDGELOOP" ? Each(loop, 0).Select(Start) : Each(loop, 0).Select(Point);
                    faces.Add(points.Select(place.Map).ToArray());
                }
            }

            // Edges are taken as straight.
            Vec3 Start(StepFile.Entry oriented) => Point(At(At(At(oriented, 2), oriented.Values.Count > 3 && oriented.Values[3] as string == ".F." ? 1 : 0), 0));
        });

        Vec3[] List(StepFile.Entry points) => points.Values.Count > 0 && points.Values[0] is IReadOnlyList<object?> all ? all.Select(p => Point(Numbers(p))).ToArray() : throw new FormatException("There are no points.");

        static Vec3 Pick(Vec3[] points, double index) => index >= 1 && index <= points.Length ? points[(int)index - 1] : throw new FormatException("There is no such point.");

        Vec3[] Profile(StepFile.Entry profile)
        {
            switch (profile.Type)
            {
                case "IFCRECTANGLEPROFILEDEF":
                    var (x, y) = (Optional(profile, 3) * metre / 2, Optional(profile, 4) * metre / 2);
                    var own = Maybe(profile, 2) is { } axes ? Axes(axes) : Frame.None;
                    return new[] { new Vec3(-x, -y, 0), new Vec3(x, -y, 0), new Vec3(x, y, 0), new Vec3(-x, y, 0) }.Select(own.Map).ToArray();
                case "IFCARBITRARYCLOSEDPROFILEDEF":
                case "IFCARBITRARYPROFILEDEFWITHVOIDS":
                    return Curve(At(profile, 2)).ToArray();
                default:
                    throw new FormatException($"{profile.Type} is not read.");
            }
        }

        List<Vec3> Curve(StepFile.Entry curve) => Deeper(() =>
        {
            switch (curve.Type)
            {
                case "IFCPOLYLINE":
                    return Each(curve, 0).Select(Point).ToList();
                case "IFCINDEXEDPOLYCURVE":
                    var points = List(At(curve, 0));
                    if (!(curve.Values.Count > 1 && curve.Values[1] is IReadOnlyList<object?> pieces))
                        return points.ToList();
                    // An arc becomes 2 straight pieces.
                    return pieces.OfType<StepFile.Entry>().SelectMany(p => Numbers(p, 0)).Select(i => Pick(points, i)).ToList();
                case "IFCCOMPOSITECURVE":
                    var all = new List<Vec3>();
                    foreach (var segment in Each(curve, 0))
                    {
                        var piece = Curve(At(segment, 2));
                        if (segment.Values[1] as string == ".F.")
                            piece.Reverse();
                        all.AddRange(piece);
                    }
                    return all;
                default:
                    throw new FormatException($"{curve.Type} is not read.");
            }
        });
    }
}
