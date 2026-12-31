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

        /// Where a corner of a room lands if it is dropped near a place: on another corner, or where the walls beside it go straight on or meet at right angles.
        /// The rooms of a scan are turned a little, so their own walls say what is straight.
        public static Vec2 Snap(Room room, Vec2 corner, Vec2 to, double reach)
        {
            var near = Corners(room).Where(c => !Is(c, corner) && Distance(c, to) <= reach).OrderBy(c => Distance(c, to)).ToArray();
            if (near.Length > 0)
                return near[0];
            var at = Index(room.Floor, corner);
            if (at < 0 || room.Floor.Count < 4)
                return to;
            var lines = new List<Wall>();
            foreach (var side in new[] { -1, 1 })
            {
                var (first, next) = (Around(room.Floor, at + 2 * side), Around(room.Floor, at + side));
                var length = Distance(first, next);
                if (length <= Same)
                    continue;
                var (x, y) = ((next.X - first.X) / length, (next.Y - first.Y) / length);
                lines.Add(new Wall { Start = next, End = new Vec2(next.X + x, next.Y + y) });
                lines.Add(new Wall { Start = next, End = new Vec2(next.X - y, next.Y + x) });
            }
            Vec2 On(Wall line, Vec2 p) => At(line, Beside(line, p).Along);
            var found = lines.Where(l => Distance(On(l, to), to) <= reach).OrderBy(l => Distance(On(l, to), to)).ToArray();
            if (found.Length == 0)
                return to;
            // Both walls at once, where their lines cross.
            foreach (var other in found.Skip(1).Where(l => Sine(found[0], l) > 0.1))
            {
                double x1 = found[0].End.X - found[0].Start.X, y1 = found[0].End.Y - found[0].Start.Y, x2 = other.End.X - other.Start.X, y2 = other.End.Y - other.Start.Y;
                var cross = At(found[0], ((other.Start.X - found[0].Start.X) * y2 - (other.Start.Y - found[0].Start.Y) * x2) / (x1 * y2 - y1 * x2));
                if (Distance(cross, to) <= 2 * reach)
                    return cross;
            }
            return On(found[0], to);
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

        /// Those of the floor, and the ends of walls that stand in the middle of the room.
        public static IEnumerable<Vec2> Corners(Room room) => room.Floor.Concat(room.Walls.SelectMany(w => new[] { w.Start, w.End }));

        /// Whether a wall goes around the room. The others stand in it.
        public static bool IsSide(Room room, Wall wall) => Side(room.Floor, wall.Start, wall.End) >= 0;

        /// The corner in every room that has it. What is in the walls stays where it is, as far as it fits. On the next corner both become one.
        /// Null if a room would not be one any more.
        public static Edit? MoveCorner(Project project, Vec2 from, Vec2 to, double level)
        {
            Vec2 Moved(Vec2 c) => Is(c, from) ? to : c;
            return Each(project, from, level, room => Reform(room, room.Floor.Select(Moved), Moved));
        }

        /// Its walls become one that goes straight on. A wall that stands in the room and ends there goes. Null if a room needs the corner.
        public static Edit? RemoveCorner(Project project, Vec2 corner, double level) => Each(project, corner, level, room =>
        {
            var at = Index(room.Floor, corner);
            if (at < 0)
                return room with { Walls = room.Walls.Where(w => !Is(w.Start, corner) && !Is(w.End, corner)).ToArray() };
            var straight = new Wall { Start = Around(room.Floor, at - 1), End = Around(room.Floor, at + 1) };
            return Is(straight.Start, straight.End) ? null : Reform(room, room.Floor.Where(c => !Is(c, corner)), c => Is(c, corner) ? Middle(straight, c, c) : c);
        });

        /// A corner in a side of the room, to bend it there. Null if there is no place for one.
        public static Edit? AddCorner(Room room, int wall, Vec2 at)
        {
            const double least = 0.1;
            var (own, length) = (room.Walls[wall], Distance(room.Walls[wall].Start, room.Walls[wall].End));
            var side = Side(room.Floor, own.Start, own.End);
            if (side < 0 || length < 2 * least)
                return null;
            var corner = At(own, Math.Max(least, Math.Min(length - least, Beside(own, at).Along)));
            return Replaced(room, Reform(room, room.Floor.Take(side + 1).Append(corner).Concat(room.Floor.Skip(side + 1)), c => c));
        }

        /// The room with other corners. Its walls keep what is in them, as far as they are still there. Null if it would not be a room.
        public static Room? Reshape(Room room, IReadOnlyList<Vec2> corners)
        {
            if (!IsRoom(corners))
                return null;
            var isMoved = corners.Count == room.Floor.Count;
            return Reform(room, corners, c => isMoved && Index(room.Floor, c) is >= 0 and var at ? corners[at] : c);
        }

        /// Moves a wall outwards, or inwards if by is negative. The walls of the rooms behind it move along, so the thickness between them stays. Null if a room would not be one any more.
        public static Edit? MoveWall(Project project, Room room, int wall, double by, bool withNeighbours)
        {
            var own = room.Walls[wall];
            var length = Distance(own.Start, own.End);
            var (x, y) = ((own.End.Y - own.Start.Y) / length, -(own.End.X - own.Start.X) / length);
            if (Contains(room, new Vec2((own.Start.X + own.End.X) / 2 + x * 0.01, (own.Start.Y + own.End.Y) / 2 + y * 0.01)))
                (x, y) = (-x, -y);
            return MoveWall(project, room, wall, new Vec2(x * by, y * by), withNeighbours);
        }

        public static Edit? MoveWall(Project project, Room room, int wall, Vec2 by, bool withNeighbours)
        {
            var own = room.Walls[wall];
            var length = Distance(own.Start, own.End);
            var changes = new List<Change>();
            foreach (var other in project.Rooms.Where(r => r.Id == room.Id || (withNeighbours && IsAt(r, room.Level) && IsSide(room, own))))
            {
                var moved = new List<Vec2>();
                if (other.Id == room.Id)
                {
                    moved.AddRange(new[] { own.Start, own.End });
                    // Walls in the room that end at this one stay at it.
                    moved.AddRange(room.Walls.Where(w => !IsSide(room, w)).SelectMany(w => new[] { w.Start, w.End }).Where(c => Index(room.Floor, c) < 0 && Beside(own, c).Away <= 0.05));
                }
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
                Vec2 Moved(Vec2 c) => moved.Any(m => Is(m, c)) ? new Vec2(c.X + by.X, c.Y + by.Y) : c;
                // A wall that goes past the one on the other side turns the room inside out.
                if (!(Reform(other, other.Floor.Select(Moved), Moved) is { } after) || IsTurned(other, after))
                    return null;
                changes.Add(Change.Replace(other, after));
            }
            return new Edit { Changes = changes };

            // Between the lines of both walls.
            double Away(Wall w) => Math.Abs((w.Start.X - own.Start.X) * (own.End.Y - own.Start.Y) - (w.Start.Y - own.Start.Y) * (own.End.X - own.Start.X)) / length;
        }

        /// Takes a wall from one place to another, only to the side. It stops in line with corners within reach, those of its own room first.
        public static Edit? SlideWall(Project project, Room room, int wall, Vec2 from, Vec2 to, double reach)
        {
            var own = room.Walls[wall];
            var length = Distance(own.Start, own.End);
            var (x, y) = ((own.End.Y - own.Start.Y) / length, -(own.End.X - own.Start.X) / length);
            double Off(Vec2 a, Vec2 b) => (b.X - a.X) * x + (b.Y - a.Y) * y;
            var far = Off(from, to);
            var stops = project.Rooms.Where(r => IsAt(r, room.Level)).SelectMany(r => Corners(r).Select(c => (Off: Off(own.Start, c), Reach: r.Id == room.Id ? reach : reach / 2)))
                .Where(c => Math.Abs(c.Off) > Same && Math.Abs(c.Off - far) <= c.Reach).OrderBy(c => Math.Abs(c.Off - far)).ToArray();
            if (stops.Length > 0)
                far = stops[0].Off;
            return MoveWall(project, room, wall, new Vec2(x * far, y * far), true);
        }

        /// One end of the wall moves until it is so long. At a side of the room the next wall moves along, so their angle stays. Null if a room would not be one any more.
        public static Edit? SetLength(Project project, Room room, int wall, double length, bool movesEnd)
        {
            var own = room.Walls[wall];
            var (stays, moves) = movesEnd ? (own.Start, own.End) : (own.End, own.Start);
            var share = (length - Distance(stays, moves)) / Distance(stays, moves);
            var by = new Vec2((moves.X - stays.X) * share, (moves.Y - stays.Y) * share);
            var to = new Vec2(moves.X + by.X, moves.Y + by.Y);
            if (!IsSide(room, own))
                return length <= Same ? null : Replaced(room, room with { Walls = room.Walls.Select((w, i) => i == wall ? movesEnd ? Between(w, w.Start, to) : Between(w, to, w.End) : w).ToArray() });
            for (var i = 0; i < room.Walls.Count; i++)
                if (i != wall && room.Walls[i] is var next && IsSide(room, next) && (Is(next.Start, moves) || Is(next.End, moves)) && Sine(own, next) > 0.7)
                    return MoveWall(project, room, i, by, true);
            return MoveCorner(project, moves, to, room.Level);
        }

        /// The walls beside it go on until they meet. If they run beside each other, the shorter one comes into line with the longer one, and at the end of
        /// a niche the niche gets as short as its shorter side, or goes. A wall that stands in the room just goes. Null if the room needs the wall.
        public static Edit? RemoveWall(Room room, int wall)
        {
            var own = room.Walls[wall];
            var side = Side(room.Floor, own.Start, own.End);
            if (side < 0)
                return Replaced(room, room with { Walls = room.Walls.Where((_, i) => i != wall).ToArray() });
            if (room.Floor.Count < 4)
                return null;
            var (before, start, end, after) = (Around(room.Floor, side - 1), room.Floor[side], Around(room.Floor, side + 1), Around(room.Floor, side + 2));
            var (first, last) = (new Wall { Start = before, End = start }, new Wall { Start = end, End = after });
            double firstLong = Distance(before, start), lastLong = Distance(end, after);
            double x1 = (start.X - before.X) / firstLong, y1 = (start.Y - before.Y) / firstLong, x2 = (after.X - end.X) / lastLong, y2 = (after.Y - end.Y) / lastLong;
            var cross = x1 * y2 - y1 * x2;
            var (floor, moves) = (room.Floor.Where(c => !Is(c, start) && !Is(c, end)), new List<(Vec2 From, Vec2 To)>());
            if (Math.Abs(cross) > 0.26)
            {
                var along = ((after.X - before.X) * y2 - (after.Y - before.Y) * x2) / cross;
                var meet = new Vec2(before.X + x1 * along, before.Y + y1 * along);
                moves.AddRange(new[] { (start, meet), (end, meet) });
                floor = room.Floor;
            }
            else if (x1 * x2 + y1 * y2 > 0)
            {
                var (line, moved) = firstLong >= lastLong ? (first, after) : (last, before);
                foreach (var c in new[] { moved, start, end })
                    moves.Add((c, At(line, Beside(line, c).Along)));
            }
            else if (Math.Abs(firstLong - lastLong) > 0.05)
            {
                moves.AddRange(firstLong > lastLong ? new[] { (start, At(first, Beside(first, after).Along)), (end, after) } : new[] { (start, before), (end, At(last, Beside(last, before).Along)) });
                floor = room.Floor;
            }
            Vec2 Moved(Vec2 c) => moves.Where(m => Is(m.From, c)).Select(m => m.To).DefaultIfEmpty(c).First();
            var result = Reform(room, floor.Select(Moved), Moved);
            return result == null || IsTurned(room, result) || Area(result.Floor) < Area(room.Floor) / 4 ? null : Replaced(room, result);
        }

        static bool Is(Vec2 a, Vec2 b) => Distance(a, b) <= Same;

        static int Index(IReadOnlyList<Vec2> floor, Vec2 corner)
        {
            for (var i = 0; i < floor.Count; i++)
                if (Is(floor[i], corner))
                    return i;
            return -1;
        }

        static Vec2 Around(IReadOnlyList<Vec2> floor, int index) => floor[(index + floor.Count) % floor.Count];

        /// The corner after which the floor goes along these 2 points, in any direction. Less than 0 if it does not.
        static int Side(IReadOnlyList<Vec2> floor, Vec2 a, Vec2 b)
        {
            for (var i = 0; i < floor.Count; i++)
                if (Is(floor[i], a) && Is(Around(floor, i + 1), b) || Is(floor[i], b) && Is(Around(floor, i + 1), a))
                    return i;
            return -1;
        }

        static double Sine(Wall a, Wall b) => Math.Abs((a.End.X - a.Start.X) * (b.End.Y - b.Start.Y) - (a.End.Y - a.Start.Y) * (b.End.X - b.Start.X)) / Distance(a.Start, a.End) / Distance(b.Start, b.End);

        static bool IsTurned(Room before, Room after)
        {
            static double Signed(IReadOnlyList<Vec2> c) => c.Select((a, i) => (A: a, B: c[(i + 1) % c.Count])).Sum(s => s.A.X * s.B.Y - s.B.X * s.A.Y);
            return Signed(before.Floor) > 0 != Signed(after.Floor) > 0;
        }

        static Edit? Replaced(Room before, Room? after) => after == null ? null : Edit.Of(Change.Replace(before, after));

        /// Changes every room that has the corner. Null if one of them cannot be changed like this.
        static Edit? Each(Project project, Vec2 corner, double level, Func<Room, Room?> change)
        {
            var changes = new List<Change>();
            foreach (var room in project.Rooms.Where(r => IsAt(r, level) && Corners(r).Any(c => Is(c, corner))))
            {
                if (!(change(room) is { } after))
                    return null;
                changes.Add(Change.Replace(room, after));
            }
            return changes.Count == 0 ? null : new Edit { Changes = changes };
        }

        /// The room with another floor. Move says where a corner has gone. The walls of a scan come in any order, some stand in the room, and a side can have none,
        /// so each wall is found by its ends. Where the floor has a new side, a wall takes in what was in those that are gone.
        /// Null if it would not be a room. One that was none before, because its walls cross, can be put right step by step.
        static Room? Reform(Room room, IEnumerable<Vec2> corners, Func<Vec2, Vec2> move)
        {
            var floor = corners.ToList();
            for (var i = floor.Count - 1; i >= 0 && floor.Count > 1; i--)
                if (Is(floor[i], floor[(i + 1) % floor.Count]))
                    floor.RemoveAt(i);
            if (floor.Count < 3 || Area(floor) < 0.1 || (!IsRoom(floor) && IsRoom(room.Floor)))
                return null;
            var open = room.Floor.Select((c, i) => (A: c, B: Around(room.Floor, i + 1))).Where(s => !room.Walls.Any(w => Is(w.Start, s.A) && Is(w.End, s.B) || Is(w.Start, s.B) && Is(w.End, s.A)))
                .Select(s => new[] { move(s.A), move(s.B) }).ToArray();
            var (walls, gone) = (new List<Wall>(), new List<Wall>());
            foreach (var wall in room.Walls)
            {
                var (start, end) = (move(wall.Start), move(wall.End));
                if (Is(start, end) || (IsSide(room, wall) && Side(floor, start, end) < 0))
                    gone.Add(wall);
                else
                    walls.Add(Between(wall, start, end));
            }
            gone = gone.Where(w => !Is(w.Start, w.End)).OrderByDescending(w => Distance(w.Start, w.End)).ToList();
            for (var i = 0; i < floor.Count && gone.Count > 0; i++)
            {
                var (a, b) = (floor[i], floor[(i + 1) % floor.Count]);
                if (walls.Any(w => Is(w.Start, a) && Is(w.End, b) || Is(w.Start, b) && Is(w.End, a)) || open.Any(s => Is(s[0], a) && Is(s[1], b) || Is(s[0], b) && Is(s[1], a)))
                    continue;
                var wall = new Wall { Start = a, End = b, Material = gone[0].Material };
                var (length, openings) = (Distance(a, b), new List<Opening>());
                foreach (var old in gone)
                    foreach (var opening in old.Openings)
                    {
                        var (along, away) = Beside(wall, At(old, opening.Offset + opening.Width / 2));
                        var start = along - opening.Width / 2;
                        if (away > Thickest || along < 0 || along >= length || openings.Any(o => o.Offset < start + opening.Width && start < o.Offset + o.Width))
                            continue;
                        var isTurned = (old.End.X - old.Start.X) * (b.X - a.X) + (old.End.Y - old.Start.Y) * (b.Y - a.Y) < 0;
                        openings.Add(opening with { Offset = start, Hinge = !isTurned ? opening.Hinge : opening.Hinge switch { Hinge.Start => Hinge.End, Hinge.End => Hinge.Start, _ => opening.Hinge } });
                    }
                walls.Add(Fitted(wall with { Openings = openings.ToArray() }));
            }
            return room with { Floor = floor.ToArray(), Walls = walls.ToArray() };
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
