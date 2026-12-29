using System;
using System.Collections.Generic;
using System.Linq;

namespace Vistara.Core
{
    /// Draws rooms from above, for example over the picture of a floor plan. Points are x and z.
    public static class Tracing
    {
        /// Corners nearer than this are the same corner.
        const double Same = 0.001;
        /// A wall between 2 rooms is not thicker.
        const double Thickest = 0.6;
        const double SmallestOpening = 0.2;

        // Points

        /// The corner within reach. Otherwise the point in line with corners within reach, which makes walls straight and rooms rectangular.
        public static Vec2 Snap(Vec2 at, double reach, IEnumerable<Vec2> corners)
        {
            var all = corners.ToArray();
            var near = all.Where(c => Distance(c, at) <= reach).OrderBy(c => Distance(c, at)).ToArray();
            if (near.Length > 0)
                return near[0];
            double Line(IEnumerable<double> lines, double value) =>
                lines.Where(l => Math.Abs(l - value) <= reach).OrderBy(l => Math.Abs(l - value)).DefaultIfEmpty(value).First();
            return new Vec2(Line(all.Select(c => c.X), at.X), Line(all.Select(c => c.Y), at.Y));
        }

        public static double Distance(Vec2 a, Vec2 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

        public static double Area(IReadOnlyList<Vec2> corners) =>
            Math.Abs(corners.Select((a, i) => (A: a, B: corners[(i + 1) % corners.Count])).Sum(e => e.A.X * e.B.Y - e.B.X * e.A.Y)) / 2;

        public static bool Contains(Room room, Vec2 at)
        {
            var inside = false;
            for (int i = 0, j = room.Floor.Count - 1; i < room.Floor.Count; j = i++)
            {
                var (a, b) = (room.Floor[j], room.Floor[i]);
                if (a.Y > at.Y != b.Y > at.Y && at.X < (b.X - a.X) * (at.Y - a.Y) / (b.Y - a.Y) + a.X)
                    inside = !inside;
            }
            return inside;
        }

        /// From the start of the wall to the place beside the point, and how far the point is from the wall.
        public static (double Along, double Away) Beside(Wall wall, Vec2 at)
        {
            var length = Distance(wall.Start, wall.End);
            var (x, y) = ((wall.End.X - wall.Start.X) / length, (wall.End.Y - wall.Start.Y) / length);
            var along = (at.X - wall.Start.X) * x + (at.Y - wall.Start.Y) * y;
            var on = Math.Max(0, Math.Min(length, along));
            return (along, Distance(at, At(wall, on)));
        }

        /// The place so far from the start of the wall.
        public static Vec2 At(Wall wall, double along)
        {
            var part = along / Distance(wall.Start, wall.End);
            return new Vec2(wall.Start.X + (wall.End.X - wall.Start.X) * part, wall.Start.Y + (wall.End.Y - wall.Start.Y) * part);
        }

        // Rooms

        /// Null if the corners do not make a room: too small, or its walls cross.
        public static Edit? AddRoom(Project project, IReadOnlyList<Vec2> corners, double level, double height)
        {
            var floor = corners.Where((c, i) => Distance(c, corners[(i + 1) % corners.Count]) > Same).ToArray();
            if (!IsRoom(floor))
                return null;
            var added = new List<Change>();
            var (wall, ground, ceiling) = (Usual(Import.UsualWall), Usual(Import.UsualFloor), Usual(Import.UsualCeiling));
            added.Add(Change.Add(new Room
            {
                Id = Part.NewId(),
                Floor = floor,
                Level = level,
                Height = height,
                FloorMaterial = ground,
                CeilingMaterial = ceiling,
                Walls = floor.Select((c, i) => new Wall { Start = c, End = floor[(i + 1) % floor.Length], Material = wall }).ToArray(),
            }));
            return new Edit { Changes = added };

            string Usual(Material usual)
            {
                if (project.Materials.FirstOrDefault(m => (m with { Id = "" }) == usual) is { } there)
                    return there.Id;
                var material = usual with { Id = Part.NewId() };
                added.Add(Change.Add(material));
                return material.Id;
            }
        }

        /// The corner in every room that has it. What is in the walls stays where it is, as far as it fits. Null if a room would not be one any more.
        public static Edit? MoveCorner(Project project, Vec2 from, Vec2 to, double level)
        {
            var changes = new List<Change>();
            foreach (var room in project.Rooms.Where(r => IsAt(r, level) && r.Floor.Any(c => Distance(c, from) <= Same)))
            {
                Vec2 Moved(Vec2 c) => Distance(c, from) <= Same ? to : c;
                var floor = room.Floor.Select(Moved).ToArray();
                if (!IsRoom(floor))
                    return null;
                changes.Add(Change.Replace(room, room with { Floor = floor, Walls = room.Walls.Select(w => Between(w, Moved(w.Start), Moved(w.End))).ToArray() }));
            }
            return changes.Count == 0 ? null : new Edit { Changes = changes };
        }

        /// The room with other corners. Its walls keep what is in them if there are as many as before. Null if it would not be a room.
        public static Room? Reshape(Room room, IReadOnlyList<Vec2> corners)
        {
            if (!IsRoom(corners))
                return null;
            var keeps = corners.Count == room.Floor.Count && room.Walls.Count == corners.Count;
            return room with
            {
                Floor = corners.ToArray(),
                Walls = corners.Select((c, i) => (Start: c, End: corners[(i + 1) % corners.Count])).Select((w, i) => keeps ? Between(room.Walls[i], w.Start, w.End)
                    : new Wall { Start = w.Start, End = w.End, Material = room.Walls.Count > 0 ? room.Walls[0].Material : null }).ToArray(),
            };
        }

        /// Moves a wall outwards, or inwards if by is negative. The walls of the rooms behind it move along, so the thickness between them stays. Null if a room would not be one any more.
        public static Edit? MoveWall(Project project, Room room, int wall, double by, bool withNeighbours)
        {
            var own = room.Walls[wall];
            var length = Distance(own.Start, own.End);
            var (x, y) = ((own.End.Y - own.Start.Y) / length * by, -(own.End.X - own.Start.X) / length * by);
            if (Contains(room, new Vec2((own.Start.X + own.End.X) / 2 + x / Math.Abs(by) * 0.01, (own.Start.Y + own.End.Y) / 2 + y / Math.Abs(by) * 0.01)) == by > 0)
                (x, y) = (-x, -y);
            var changes = new List<Change>();
            foreach (var other in project.Rooms.Where(r => r.Id == room.Id || (withNeighbours && IsAt(r, room.Level))))
            {
                var moved = new List<Vec2>();
                if (other.Id == room.Id)
                    moved.AddRange(new[] { own.Start, own.End });
                else
                    foreach (var w in other.Walls.Where(w => Runs(own, w)))
                    {
                        var (a, b) = (Beside(own, w.Start), Beside(own, w.End));
                        var shared = Math.Min(length, Math.Max(a.Along, b.Along)) - Math.Max(0, Math.Min(a.Along, b.Along));
                        if (shared > SmallestOpening && Beside(own, Middle(own, w.Start, w.End)).Away < Same && Away(w) <= Thickest)
                            moved.AddRange(new[] { w.Start, w.End });
                    }
                if (moved.Count == 0)
                    continue;
                bool Is(Vec2 c) => moved.Any(m => Distance(m, c) <= Same);
                // A wall that goes past the one on the other side turns the room inside out.
                if (!(Reshape(other, other.Floor.Select(c => Is(c) ? new Vec2(c.X + x, c.Y + y) : c).ToArray()) is { } after) || Signed(after.Floor) > 0 != Signed(other.Floor) > 0)
                    return null;
                changes.Add(Change.Replace(other, after));
            }
            return new Edit { Changes = changes };

            static double Signed(IReadOnlyList<Vec2> c) => c.Select((a, i) => (A: a, B: c[(i + 1) % c.Count])).Sum(s => s.A.X * s.B.Y - s.B.X * s.A.Y);
            // Between the lines of both walls.
            double Away(Wall w) => Math.Abs((w.Start.X - own.Start.X) * (own.End.Y - own.Start.Y) - (w.Start.Y - own.Start.Y) * (own.End.X - own.Start.X)) / length;
        }

        public static bool IsAt(Room room, double level) => Math.Abs(room.Level - level) < 0.5;

        /// Another height, and what is in the walls fits below it.
        public static Room WithHeight(Room room, double height) => room with
        {
            Height = height,
            Walls = room.Walls.Select(w => w with { Openings = w.Openings.Where(o => o.Sill < height - 0.1).Select(o => o with { Height = Math.Min(o.Height, height - o.Sill) }).ToArray() }).ToArray(),
        };

        /// The wall with other ends. A door stays at its place in the home, or its 2 sides would part when the other room measures from the other end.
        static Wall Between(Wall wall, Vec2 start, Vec2 end)
        {
            var length = Distance(start, end);
            return Fitted(wall with
            {
                Start = start,
                End = end,
                Openings = length < SmallestOpening ? wall.Openings : wall.Openings.Select(o =>
                {
                    var middle = At(wall, o.Offset + o.Width / 2);
                    return o with { Offset = ((middle.X - start.X) * (end.X - start.X) + (middle.Y - start.Y) * (end.Y - start.Y)) / length - o.Width / 2 };
                }).ToArray(),
            });
        }

        static Wall Fitted(Wall wall)
        {
            var length = Distance(wall.Start, wall.End);
            return wall with
            {
                Openings = length < SmallestOpening ? Array.Empty<Opening>() : wall.Openings.Select(o =>
                {
                    var width = Math.Min(o.Width, length);
                    return o with { Width = width, Offset = Math.Max(0, Math.Min(o.Offset, length - width)) };
                }).ToArray(),
            };
        }

        static bool IsRoom(IReadOnlyList<Vec2> floor)
        {
            if (floor.Count < 3 || Area(floor) < 0.1)
                return false;
            for (var i = 0; i < floor.Count; i++)
            {
                if (Distance(floor[i], floor[(i + 1) % floor.Count]) <= Same)
                    return false;
                for (var j = i + 2; j < floor.Count; j++)
                    if ((i != 0 || j != floor.Count - 1) && Touch(floor[i], floor[i + 1], floor[j], floor[(j + 1) % floor.Count]))
                        return false;
            }
            return true;
        }

        /// 2 walls that are no neighbours have a point in common.
        static bool Touch(Vec2 a, Vec2 b, Vec2 c, Vec2 d)
        {
            static double Side(Vec2 a, Vec2 b, Vec2 p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
            static bool Within(Vec2 a, Vec2 b, Vec2 p) => p.X >= Math.Min(a.X, b.X) && p.X <= Math.Max(a.X, b.X) && p.Y >= Math.Min(a.Y, b.Y) && p.Y <= Math.Max(a.Y, b.Y);
            double abc = Side(a, b, c), abd = Side(a, b, d), cda = Side(c, d, a), cdb = Side(c, d, b);
            return abc * abd < 0 && cda * cdb < 0
                || abc == 0 && Within(a, b, c) || abd == 0 && Within(a, b, d) || cda == 0 && Within(c, d, a) || cdb == 0 && Within(c, d, b);
        }

        // Doors, windows and passages

        /// Between 2 points beside a wall, and in the wall of the next room behind it. It takes the place of what is there.
        /// A door is fixed at the first point and swings into the room whose wall is nearest to it. Null if there is no wall.
        public static Edit? AddOpening(Project project, OpeningKind kind, Vec2 from, Vec2 to, double level)
        {
            var walls = project.Rooms.Where(r => IsAt(r, level)).SelectMany(r => r.Walls.Select((w, i) => (Room: r, Index: i, Wall: w))).ToArray();
            var near = walls.Select(w => (Wall: w, First: Beside(w.Wall, from), Second: Beside(w.Wall, to)))
                .Where(w => w.First.Away <= Thickest && w.Second.Away <= Thickest && Math.Abs(w.First.Along - w.Second.Along) >= SmallestOpening)
                .OrderBy(w => w.First.Away + w.Second.Away).ToArray();
            if (near.Length == 0)
                return null;
            var own = near[0].Wall;
            var changes = new List<Change>();
            if (!(In(own, true) is { } there))
                return null;
            changes.Add(there);
            var behind = walls.Where(w => w.Room.Id != own.Room.Id && Runs(own.Wall, w.Wall) && Beside(own.Wall, Middle(w.Wall, from, to)).Away <= Thickest)
                .OrderBy(w => Beside(own.Wall, Middle(w.Wall, from, to)).Away).Select(w => In(w, false)).FirstOrDefault(c => c != null);
            if (behind != null)
                changes.Add(behind);
            return new Edit { Changes = changes };

            Change? In((Room Room, int Index, Wall Wall) at, bool isOwn)
            {
                var length = Distance(at.Wall.Start, at.Wall.End);
                double first = Beside(at.Wall, from).Along, second = Beside(at.Wall, to).Along;
                double left = Math.Max(0, Math.Min(first, second)), right = Math.Min(length, Math.Max(first, second));
                if (right - left < SmallestOpening)
                    return null;
                var sill = kind != OpeningKind.Window ? 0 : at.Room.Height >= 2.3 ? 0.9 : at.Room.Height / 3;
                var opening = new Opening
                {
                    Kind = kind,
                    Offset = left,
                    Width = right - left,
                    Sill = sill,
                    Height = Math.Min(kind == OpeningKind.Window ? 1.3 : 2.05, at.Room.Height - sill),
                    Hinge = kind != OpeningKind.Door ? Hinge.None : first < second ? Hinge.Start : Hinge.End,
                    OpensInward = kind == OpeningKind.Door && isOwn,
                };
                var others = at.Wall.Openings.Where(o => o.Offset >= right || o.Offset + o.Width <= left);
                return Change.Replace(at.Room, With(at.Room, at.Index, others.Append(opening)));
            }
        }

        /// One opening changed on both sides of the wall, or deleted if change returns null.
        public static Edit ChangeOpening(Project project, Room room, int wall, int opening, Func<Opening, Opening?> change)
        {
            var own = room.Walls[wall];
            var changes = new List<Change> { Replace(room, wall, opening) };
            var middle = At(own, own.Openings[opening].Offset + own.Openings[opening].Width / 2);
            var other = project.Rooms.Where(r => r.Id != room.Id && IsAt(r, room.Level))
                .SelectMany(r => r.Walls.SelectMany((w, i) => w.Openings.Select((o, n) => (Room: r, Wall: i, Opening: n, Away: Distance(middle, At(w, o.Offset + o.Width / 2)), Is: Runs(own, w) && o.Kind == own.Openings[opening].Kind))))
                .Where(o => o.Is && o.Away <= Thickest).OrderBy(o => o.Away).ToArray();
            if (other.Length > 0)
                changes.Add(Replace(other[0].Room, other[0].Wall, other[0].Opening));
            return new Edit { Changes = changes };

            Change Replace(Room r, int w, int n)
            {
                var now = change(r.Walls[w].Openings[n]);
                return Change.Replace(r, With(r, w, r.Walls[w].Openings.SelectMany((o, i) => i != n ? new[] { o } : now != null ? new[] { now } : Array.Empty<Opening>())));
            }
        }

        static Room With(Room room, int wall, IEnumerable<Opening> openings) =>
            room with { Walls = room.Walls.Select((w, i) => i == wall ? w with { Openings = openings.ToArray() } : w).ToArray() };

        /// Both walls go the same way or exactly the other way, give or take 5 degrees.
        static bool Runs(Wall a, Wall b)
        {
            double ax = a.End.X - a.Start.X, ay = a.End.Y - a.Start.Y, bx = b.End.X - b.Start.X, by = b.End.Y - b.Start.Y;
            return Math.Abs(ax * by - ay * bx) < 0.09 * Math.Sqrt((ax * ax + ay * ay) * (bx * bx + by * by));
        }

        static Vec2 Middle(Wall wall, Vec2 from, Vec2 to)
        {
            var along = Beside(wall, new Vec2((from.X + to.X) / 2, (from.Y + to.Y) / 2)).Along;
            return At(wall, Math.Max(0, Math.Min(Distance(wall.Start, wall.End), along)));
        }
    }
}
