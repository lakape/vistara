using System;
using System.Collections.Generic;
using System.Linq;

namespace Vistara.Core
{
    public enum FindingKind { NarrowPassage, DoorHitsFurniture, Overlap }

    public sealed record Finding
    {
        public FindingKind Kind { get; init; }
        public string Furniture { get; init; } = "";
        /// The second piece. Without one it is the wall, or for a door the leaf. 2 pieces are in the order of the project.
        public string? Other { get; init; }
        /// The room, and the index of the wall and of the opening in it, where they matter.
        public string? Room { get; init; }
        public int? Wall { get; init; }
        public int? Opening { get; init; }
        /// The narrowest place or the point the door hits, both on the floor, or the middle of an overlap.
        public Vec3 Place { get; init; }
        /// Width of the passage, 0 if it is closed. Free width the door leaves. Depth of the overlap.
        public double Metres { get; init; }
        /// How far the door opens.
        public double? Degrees { get; init; }
    }

    /// Problems in the rooms. Fast enough to run while a piece is being dragged.
    public static class Checks
    {
        /// Below this width a passage is narrow.
        public const double Passage = 0.6;
        /// What stands closer together, or deeper in each other, is a measuring error.
        const double Touch = 0.02;
        /// A person steps over what is lower and walks below what is higher.
        const double StepOver = 0.1, Headroom = 2;
        /// Gap under a door leaf.
        const double Undercut = 0.02;
        /// A door that opens this far is open.
        const double Open = 85;
        /// A carpet: other pieces stand on it.
        const double Flat = 0.05;

        [ThreadStatic] static FloorPlan? plan;
        [ThreadStatic] static Box[]? pieces;

        public static IReadOnlyList<Finding> Find(Project project)
        {
            if (project.Furniture.Any(f => f.Source == FurnitureSource.Outside))
                project = project with { Furniture = project.Furniture.Where(f => f.Source != FurnitureSource.Outside).ToArray() };
            var found = new List<Finding>();
            var count = project.Furniture.Count;
            if (pieces == null || pieces.Length < count)
                pieces = new Box[count * 2];
            var boxes = pieces;
            for (var i = 0; i < count; i++)
                boxes[i] = Box.Of(project.Furniture[i]);
            plan ??= new FloorPlan();

            for (var i = 0; i < project.Rooms.Count; i++)
                plan.FindNarrow(project, i, boxes, StepOver, Headroom, found);
            FindDoors(project, boxes, plan, found);
            FindOverlaps(project, boxes, found);
            FindInWalls(project, boxes, found);
            return found;
        }

        static void FindDoors(Project project, Box[] boxes, FloorPlan plan, List<Finding> found)
        {
            for (var r = 0; r < project.Rooms.Count; r++)
            {
                var room = project.Rooms[r];
                for (var w = 0; w < room.Walls.Count; w++)
                {
                    for (var o = 0; o < room.Walls[w].Openings.Count; o++)
                    {
                        var door = room.Walls[w].Openings[o];
                        if (!Swings(door) || !door.OpensInward && OtherSideCounts(project, r, room.Walls[w], door))
                            continue;
                        var line = new WallLine(room, room.Walls[w]);
                        var atStart = door.Hinge == Hinge.Start;
                        var hinge = line.At(atStart ? door.Offset : door.Offset + door.Width);
                        var closed = atStart ? line.Along : new Vec2(-line.Along.X, -line.Along.Y);
                        var into = door.OpensInward ? line.Inward : new Vec2(-line.Inward.X, -line.Inward.Y);
                        var low = room.Level + door.Sill;

                        var angle = Open;
                        var piece = -1;
                        var place = hinge;
                        for (var i = 0; i < project.Furniture.Count; i++)
                        {
                            if (boxes[i].Low.X > hinge.X + door.Width || boxes[i].High.X < hinge.X - door.Width
                                || boxes[i].Low.Z > hinge.Y + door.Width || boxes[i].High.Z < hinge.Y - door.Width)
                                continue;
                            var stop = plan.StopsDoor(boxes[i], low + Undercut, low + door.Height, hinge, closed, into, door.Width - Touch, Touch, out var hit);
                            if (stop < angle)
                                (angle, piece, place) = (stop, i, hit);
                        }
                        if (piece >= 0)
                            found.Add(new Finding
                            {
                                Kind = FindingKind.DoorHitsFurniture,
                                Furniture = project.Furniture[piece].Id,
                                Room = room.Id,
                                Wall = w,
                                Opening = o,
                                Place = new Vec3(place.X, room.Level, place.Y),
                                Metres = door.Width * Math.Sin(angle * Math.PI / 180),
                                Degrees = angle,
                            });
                    }
                }
            }
        }

        static bool Swings(Opening o) => o.Kind == OpeningKind.Door && o.Hinge != Hinge.None;

        /// The same door in the wall of the next room is the one to check: it opens into that room, or it comes first.
        static bool OtherSideCounts(Project project, int room, Wall wall, Opening door)
        {
            var line = new WallLine(project.Rooms[room], wall);
            var middle = line.At(door.Offset + door.Width / 2);
            for (var r = 0; r < project.Rooms.Count; r++)
            {
                var other = project.Rooms[r];
                if (r == room || Math.Abs(other.Level - project.Rooms[room].Level) > 0.5)
                    continue;
                for (var w = 0; w < other.Walls.Count; w++)
                {
                    for (var o = 0; o < other.Walls[w].Openings.Count; o++)
                    {
                        var same = other.Walls[w].Openings[o];
                        if (!Swings(same) || !same.OpensInward && r > room)
                            continue;
                        var there = new WallLine(other, other.Walls[w]).At(same.Offset + same.Width / 2);
                        var (x, y) = (there.X - middle.X, there.Y - middle.Y);
                        // Next to it along the wall, and at most a thick wall behind it.
                        if (Math.Abs(x * line.Along.X + y * line.Along.Y) < 0.3 && Math.Abs(x * line.Inward.X + y * line.Inward.Y) < 0.7)
                            return true;
                    }
                }
            }
            return false;
        }

        static void FindOverlaps(Project project, Box[] boxes, List<Finding> found)
        {
            for (var i = 0; i < project.Furniture.Count; i++)
            {
                for (var j = i + 1; j < project.Furniture.Count; j++)
                {
                    var depth = Box.Depth(boxes[i], boxes[j]);
                    // There is room below the steps.
                    if (depth > Touch && (project.Furniture[i].Stairs != null || project.Furniture[j].Stairs != null))
                        depth = project.Furniture[i].Stairs != null ? DepthInSteps(project.Furniture[i], boxes[i], boxes[j]) : DepthInSteps(project.Furniture[j], boxes[j], boxes[i]);
                    if (depth <= Touch || BelongTogether(project.Furniture[i], boxes[i], project.Furniture[j], boxes[j]))
                        continue;
                    found.Add(new Finding
                    {
                        Kind = FindingKind.Overlap,
                        Furniture = project.Furniture[i].Id,
                        Other = project.Furniture[j].Id,
                        Place = Box.Middle(boxes[i], boxes[j]),
                        Metres = depth,
                    });
                }
            }
        }

        static double DepthInSteps(Furniture stairs, in Box box, in Box piece)
        {
            const double Thick = 0.25;
            var deepest = 0.0;
            foreach (var tile in Stairs.Tiles(stairs.Stairs!.Value, stairs.Size))
                deepest = Math.Max(deepest, Box.Depth(piece, box.Part(new Vec3(tile.Left, Math.Max(0, tile.Top - Thick) - box.Half.Y, tile.Back), new Vec3(tile.Right, tile.Top - box.Half.Y, tile.Front))));
            return deepest;
        }

        /// Only the bounding boxes meet: a carpet, a cushion on the seat, a vase in the shelf, a chair under the table.
        static bool BelongTogether(Furniture a, in Box boxA, Furniture b, in Box boxB) =>
            boxA.High.Y - boxA.Low.Y <= Flat || boxB.High.Y - boxB.Low.Y <= Flat
            || StandsOn(boxA, boxB) || StandsOn(boxB, boxA)
            || Under(a, boxA, b, boxB) || Under(b, boxB, a, boxA);

        static bool StandsOn(in Box piece, in Box below)
        {
            var at = below.Inside(piece.Center);
            return piece.Low.Y > below.Low.Y + Flat && Math.Abs(at.X) <= below.Half.X && Math.Abs(at.Z) <= below.Half.Z;
        }

        static bool Under(Furniture piece, in Box box, Furniture table, in Box top) =>
            (table.Category == "table" || table.Category == "desk")
            && (piece.Category == "chair" || piece.Category == "stool" || piece.Category == "bench" || box.High.Y < top.High.Y - Flat);

        static void FindInWalls(Project project, Box[] boxes, List<Finding> found)
        {
            for (var i = 0; i < project.Furniture.Count; i++)
            {
                // The next room has its own side of the wall, which a piece in this one does not touch.
                var home = -1;
                for (var r = 0; r < project.Rooms.Count && home < 0; r++)
                {
                    var (room, at) = (project.Rooms[r], boxes[i].Center);
                    if (at.Y > room.Level && at.Y < room.Level + room.Height && WallLine.Contains(room.Floor, at.X, at.Z))
                        home = r;
                }
                for (var r = home < 0 ? 0 : home; r < (home < 0 ? project.Rooms.Count : home + 1); r++)
                {
                    for (var w = 0; w < project.Rooms[r].Walls.Count; w++)
                    {
                        var depth = DepthInWall(boxes[i], project.Rooms[r], project.Rooms[r].Walls[w], out var place);
                        if (depth > Touch)
                            found.Add(new Finding
                            {
                                Kind = FindingKind.Overlap,
                                Furniture = project.Furniture[i].Id,
                                Room = project.Rooms[r].Id,
                                Wall = w,
                                Place = place,
                                Metres = depth,
                            });
                    }
                }
            }
        }

        static double DepthInWall(in Box piece, Room room, Wall wall, out Vec3 place)
        {
            place = default;
            // Most pieces are nowhere near this wall.
            if (piece.Low.X > Math.Max(wall.Start.X, wall.End.X) + 0.1 || piece.High.X < Math.Min(wall.Start.X, wall.End.X) - 0.1
                || piece.Low.Z > Math.Max(wall.Start.Y, wall.End.Y) + 0.1 || piece.High.Z < Math.Min(wall.Start.Y, wall.End.Y) - 0.1)
                return 0;
            var line = new WallLine(room, wall);
            if (Box.Depth(piece, line.Solid(0, line.Length, 0, room.Height)) <= Touch)
                return 0;

            // The wall around its openings.
            var deepest = 0.0;
            var at = 0.0;
            while (line.Next(at, true) is { } o)
            {
                Try(piece, line, at, o.Offset, 0, room.Height, ref deepest, ref place);
                Try(piece, line, o.Offset, o.Offset + o.Width, 0, o.Sill, ref deepest, ref place);
                Try(piece, line, o.Offset, o.Offset + o.Width, o.Sill + o.Height, room.Height, ref deepest, ref place);
                at = o.Offset + o.Width;
            }
            Try(piece, line, at, line.Length, 0, room.Height, ref deepest, ref place);
            return deepest;
        }

        static void Try(in Box piece, in WallLine line, double from, double to, double low, double high, ref double deepest, ref Vec3 place)
        {
            if (to - from <= 0 || high - low <= 0)
                return;
            var solid = line.Solid(from, to, low, high);
            var depth = Box.Depth(piece, solid);
            if (depth <= deepest)
                return;
            deepest = depth;
            place = Box.Middle(piece, solid);
        }
    }

    public sealed record Distance
    {
        public Vec3 From { get; init; }
        public Vec3 To { get; init; }
        public double Metres { get; init; }
    }

    /// The tape measure: the shortest way from surface to surface. 0 if they touch or stand in each other.
    public static class Measure
    {
        public static Distance Between(Furniture from, Furniture to) => Box.Between(Box.Of(from), Box.Of(to));

        /// The side of the wall in this room. Doors and windows count as closed.
        public static Distance Between(Furniture from, Room room, Wall to)
        {
            var line = new WallLine(room, to);
            return Box.Between(Box.Of(from), line.Solid(0, line.Length, 0, room.Height, 0));
        }
    }

    /// A wall seen from above.
    readonly struct WallLine
    {
        readonly Room room;
        readonly Wall wall;

        public WallLine(Room room, Wall wall)
        {
            (this.room, this.wall) = (room, wall);
            var (x, y) = (wall.End.X - wall.Start.X, wall.End.Y - wall.Start.Y);
            Length = Math.Sqrt(x * x + y * y);
            Along = new Vec2(x / Length, y / Length);
            // The floor may go around the room either way.
            var (midX, midY) = ((wall.Start.X + wall.End.X) / 2, (wall.Start.Y + wall.End.Y) / 2);
            var side = Contains(room.Floor, midX - Along.Y * 0.05, midY + Along.X * 0.05) ? 1 : -1;
            Inward = new Vec2(-Along.Y * side, Along.X * side);
        }

        public double Length { get; }
        public Vec2 Along { get; }
        public Vec2 Inward { get; }

        public Vec2 At(double along, double inward = 0) => new Vec2(
            wall.Start.X + Along.X * along + Inward.X * inward, wall.Start.Y + Along.Y * along + Inward.Y * inward);

        /// The first opening that ends behind this place.
        public Opening? Next(double at, bool windows)
        {
            Opening? next = null;
            for (var i = 0; i < wall.Openings.Count; i++)
            {
                var o = wall.Openings[i];
                if ((windows || o.Kind != OpeningKind.Window) && o.Offset + o.Width > at && (next == null || o.Offset < next.Offset))
                    next = o;
            }
            return next;
        }

        /// A part of the wall. Its real thickness is not known, only that it lies behind the line.
        public Box Solid(double from, double to, double low, double high, double thickness = 0.05)
        {
            var middle = At((from + to) / 2, -thickness / 2);
            return new Box(new Vec3(middle.X, room.Level + (low + high) / 2, middle.Y),
                new Vec3(Along.X, 0, Along.Y), new Vec3(0, 1, 0), new Vec3(Inward.X, 0, Inward.Y),
                new Vec3((to - from) / 2, (high - low) / 2, thickness / 2));
        }

        public static bool Contains(IReadOnlyList<Vec2> floor, double x, double y)
        {
            var inside = false;
            var before = floor[floor.Count - 1];
            for (var i = 0; i < floor.Count; i++)
            {
                var corner = floor[i];
                if (corner.Y > y != before.Y > y && x < (before.X - corner.X) * (y - corner.Y) / (before.Y - corner.Y) + corner.X)
                    inside = !inside;
                before = corner;
            }
            return inside;
        }
    }

    /// A box in any position. X, Y and Z are its own axes.
    readonly struct Box
    {
        public readonly Vec3 Center, X, Y, Z, Half;
        /// Bounds in the room.
        public readonly Vec3 Low, High;
        public readonly bool Upright;

        public Box(Vec3 center, Vec3 x, Vec3 y, Vec3 z, Vec3 half)
        {
            (Center, X, Y, Z, Half) = (center, x, y, z, half);
            var reach = new Vec3(
                Math.Abs(x.X) * half.X + Math.Abs(y.X) * half.Y + Math.Abs(z.X) * half.Z,
                Math.Abs(x.Y) * half.X + Math.Abs(y.Y) * half.Y + Math.Abs(z.Y) * half.Z,
                Math.Abs(x.Z) * half.X + Math.Abs(y.Z) * half.Y + Math.Abs(z.Z) * half.Z);
            Low = Add(center, reach, -1);
            High = Add(center, reach, 1);
            Upright = y.Y > 1 - 1e-6;
        }

        public static Box Of(Furniture f)
        {
            var r = f.Rotation;
            var n = 2 / (r.X * r.X + r.Y * r.Y + r.Z * r.Z + r.W * r.W);
            return new Box(f.Position,
                new Vec3(1 - n * (r.Y * r.Y + r.Z * r.Z), n * (r.X * r.Y + r.W * r.Z), n * (r.X * r.Z - r.W * r.Y)),
                new Vec3(n * (r.X * r.Y - r.W * r.Z), 1 - n * (r.X * r.X + r.Z * r.Z), n * (r.Y * r.Z + r.W * r.X)),
                new Vec3(n * (r.X * r.Z + r.W * r.Y), n * (r.Y * r.Z - r.W * r.X), 1 - n * (r.X * r.X + r.Y * r.Y)),
                new Vec3(f.Size.X / 2, f.Size.Y / 2, f.Size.Z / 2));
        }

        static Vec3 Add(Vec3 a, Vec3 b, double times) => new Vec3(a.X + b.X * times, a.Y + b.Y * times, a.Z + b.Z * times);
        static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        static Vec3 Cross(Vec3 a, Vec3 b) => new Vec3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        Vec3 Axis(int i) => i == 0 ? X : i == 1 ? Y : Z;
        double Reach(Vec3 axis) => Math.Abs(Dot(X, axis)) * Half.X + Math.Abs(Dot(Y, axis)) * Half.Y + Math.Abs(Dot(Z, axis)) * Half.Z;

        /// A point in the axes of the box, from its centre.
        public Vec3 Inside(Vec3 p)
        {
            var from = Add(p, Center, -1);
            return new Vec3(Dot(from, X), Dot(from, Y), Dot(from, Z));
        }

        /// A smaller box in this one, between 2 of its points.
        public Box Part(Vec3 low, Vec3 high) => new Box(Outside((low.X + high.X) / 2, (low.Y + high.Y) / 2, (low.Z + high.Z) / 2), X, Y, Z, new Vec3((high.X - low.X) / 2, (high.Y - low.Y) / 2, (high.Z - low.Z) / 2));

        Vec3 Outside(double x, double y, double z) => Add(Add(Add(Center, X, x), Y, y), Z, z);

        /// The bits of the number say on which side of X, Y and Z the corner lies.
        public Vec3 Corner(int i) => Outside((i & 1) == 0 ? -Half.X : Half.X, (i & 2) == 0 ? -Half.Y : Half.Y, (i & 4) == 0 ? -Half.Z : Half.Z);

        Vec3 Nearest(Vec3 p)
        {
            var at = Inside(p);
            return Outside(Clamp(at.X, Half.X), Clamp(at.Y, Half.Y), Clamp(at.Z, Half.Z));
        }

        static double Clamp(double n, double limit) => Math.Max(-limit, Math.Min(limit, n));

        /// How far one box has to move to leave the other, 0 if they do not meet.
        public static double Depth(in Box a, in Box b)
        {
            if (a.Low.X >= b.High.X || b.Low.X >= a.High.X || a.Low.Z >= b.High.Z || b.Low.Z >= a.High.Z || a.Low.Y >= b.High.Y || b.Low.Y >= a.High.Y)
                return 0;
            var apart = Add(b.Center, a.Center, -1);
            var depth = double.PositiveInfinity;
            // The boxes are apart if they are along one of these axes.
            for (var i = 0; i < 6 && depth > 0; i++)
            {
                var axis = i < 3 ? a.Axis(i) : b.Axis(i - 3);
                depth = Math.Min(depth, a.Reach(axis) + b.Reach(axis) - Math.Abs(Dot(apart, axis)));
            }
            for (var i = 0; i < 9 && depth > 0 && !(a.Upright && b.Upright); i++)
            {
                var axis = Cross(a.Axis(i / 3), b.Axis(i % 3));
                var length = Math.Sqrt(Dot(axis, axis));
                if (length > 1e-4)
                    depth = Math.Min(depth, (a.Reach(axis) + b.Reach(axis) - Math.Abs(Dot(apart, axis))) / length);
            }
            return Math.Max(0, depth);
        }

        /// The middle of what 2 boxes share: the mean of the edges of one that run through the other.
        public static Vec3 Middle(in Box a, in Box b)
        {
            var sum = default(Vec3);
            var count = 0;
            AddShared(a, b, ref sum, ref count);
            AddShared(b, a, ref sum, ref count);
            return count == 0 ? a.Center : Add(default, sum, 1.0 / count);
        }

        static void AddShared(in Box a, in Box b, ref Vec3 sum, ref int count)
        {
            for (var i = 0; i < 24; i++)
            {
                var (corner, bit) = (i / 3, 1 << i % 3);
                if ((corner & bit) != 0)
                    continue;
                var (p, q) = (b.Inside(a.Corner(corner)), b.Inside(a.Corner(corner | bit)));
                var (from, to) = (0.0, 1.0);
                Cut(p.X, q.X, b.Half.X, ref from, ref to);
                Cut(p.Y, q.Y, b.Half.Y, ref from, ref to);
                Cut(p.Z, q.Z, b.Half.Z, ref from, ref to);
                if (from > to)
                    continue;
                var middle = Add(p, Add(q, p, -1), (from + to) / 2);
                sum = Add(sum, b.Outside(middle.X, middle.Y, middle.Z), 1);
                count++;
            }
        }

        /// Shortens the way from p to q to the part between -limit and limit.
        static void Cut(double p, double q, double limit, ref double from, ref double to)
        {
            if (Math.Abs(q - p) < 1e-12)
            {
                if (Math.Abs(p) > limit)
                    from = double.PositiveInfinity;
                return;
            }
            var (a, b) = ((-limit - p) / (q - p), (limit - p) / (q - p));
            from = Math.Max(from, Math.Min(a, b));
            to = Math.Min(to, Math.Max(a, b));
        }

        public static Distance Between(in Box a, in Box b)
        {
            if (Depth(a, b) > 1e-9)
            {
                var middle = Middle(a, b);
                return new Distance { From = middle, To = middle };
            }
            // The shortest way starts or ends at a corner, or it joins 2 edges.
            var best = new Shortest { Metres = double.PositiveInfinity };
            for (var i = 0; i < 8; i++)
            {
                best.Try(a.Corner(i), b.Nearest(a.Corner(i)));
                best.Try(a.Nearest(b.Corner(i)), b.Corner(i));
            }
            for (var i = 0; i < 24; i++)
            {
                for (var j = 0; j < 24; j++)
                {
                    if ((i / 3 & 1 << i % 3) == 0 && (j / 3 & 1 << j % 3) == 0)
                        TryEdges(a.Corner(i / 3), a.Corner(i / 3 | 1 << i % 3), b.Corner(j / 3), b.Corner(j / 3 | 1 << j % 3), ref best);
                }
            }
            return new Distance { From = Add(default, best.From, 1.0 / best.Count), To = Add(default, best.To, 1.0 / best.Count), Metres = best.Metres };
        }

        static void TryEdges(Vec3 a, Vec3 aEnd, Vec3 b, Vec3 bEnd, ref Shortest best)
        {
            var (u, v, w) = (Add(aEnd, a, -1), Add(bEnd, b, -1), Add(a, b, -1));
            var (uu, uv, vv, uw, vw) = (Dot(u, u), Dot(u, v), Dot(v, v), Dot(u, w), Dot(v, w));
            var square = uu * vv - uv * uv;
            // Parallel edges, and ways that end at a corner, are covered by the corners.
            if (square <= 1e-9 * uu * vv)
                return;
            var (s, t) = ((uv * vw - vv * uw) / square, (uu * vw - uv * uw) / square);
            if (s > 0 && s < 1 && t > 0 && t < 1)
                best.Try(Add(a, u, s), Add(b, v, t));
        }

        /// Faces side by side have many shortest ways. Their mean is one too, and lies between their corners.
        struct Shortest
        {
            public double Metres;
            public Vec3 From, To;
            public int Count;

            public void Try(Vec3 from, Vec3 to)
            {
                var way = Add(to, from, -1);
                var metres = Math.Sqrt(Dot(way, way));
                if (metres > Metres + 1e-7)
                    return;
                if (metres < Metres - 1e-7)
                    (Metres, From, To, Count) = (metres, default, default, 0);
                From = Add(From, from, 1);
                To = Add(To, to, 1);
                Count++;
            }
        }
    }

    /// Rooms seen from above. Keeps its memory from one check to the next.
    ///
    /// Narrow passages: a gap counts when it is the widest way left between 2 parts of a room that a person of 0.6 m
    /// can stand in, or to a door. A niche or a gap that leads nowhere is never one.
    /// A grid finds which gap that is, the exact outlines then give its width.
    sealed class FloorPlan
    {
        const double Reach = Checks.Passage / 2;
        const double Cell = 0.05;
        const int MostCells = 100_000;
        /// A smaller part of the floor is a niche.
        const double Niche = 1;
        /// Nobody takes a narrower gap for a passage, unless a door or a large part of the room lies behind it.
        const double Squeeze = 0.3, Large = 4;
        /// A piece this close to a door along all of it stands in front of it.
        const double Blocked = 0.1;

        struct Edge
        {
            /// Start, direction and length. The shape lies to the left.
            public double X, Y, AlongX, AlongY, Length;
        }

        /// The convex outline of a piece, or a wall as a line there and back.
        struct Shape
        {
            public int First, Count;
            /// Index of the piece, or of the wall if Piece is -1.
            public int Piece, Wall;
        }

        struct Region
        {
            public int Parent;
            public bool Door;
            /// Cells to stand in: how many, and the sums of x, y, xx, yy and xy.
            public double Count, X, Y, XX, YY, XY;
            public double Area;

            /// The floor a person covers there. The spread of the cells gives length and width of a rectangle in any direction.
            public double Floor(double cell)
            {
                var (x, y) = (X / Count, Y / Count);
                var (xx, yy, xy) = (XX / Count - x * x, YY / Count - y * y, XY / Count - x * y);
                var (mean, apart) = ((xx + yy) / 2, Math.Sqrt((xx - yy) * (xx - yy) / 4 + xy * xy));
                return (Math.Sqrt(12 * (mean + apart)) * cell + 2 * Reach) * (Math.Sqrt(12 * Math.Max(0, mean - apart)) * cell + 2 * Reach);
            }
        }

        Edge[] edges = new Edge[256];
        Shape[] shapes = new Shape[64];
        Region[] regions = new Region[64];
        int edgeCount, shapeCount, regionCount;
        readonly Vec2[] points = new Vec2[32];
        readonly Vec2[] outline = new Vec2[64];

        const float Outside = float.MinValue;
        /// Distance from the centre of each cell to the next obstacle, up to Reach, and which one. Negative inside of it.
        float[] clear = new float[0];
        short[] nearest = new short[0];
        /// Region of each cell, 0 for none yet, -1 for a door that is waiting for its turn.
        int[] region = new int[0];
        int[] order = new int[0];
        double[] crossings = new double[16];
        const int Levels = 48;
        readonly int[] starts = new int[2 * Levels + 1];

        double left, top, cell;
        int columns, rows;

        Vec2 Center(int i) => new Vec2(left + (i % columns - 0.5) * cell, top + (i / columns - 0.5) * cell);

        public void FindNarrow(Project project, int index, Box[] boxes, double stepOver, double headroom, List<Finding> found)
        {
            var room = project.Rooms[index];
            var (right, bottom) = (double.MinValue, double.MinValue);
            (left, top) = (double.MaxValue, double.MaxValue);
            for (var i = 0; i < room.Floor.Count; i++)
            {
                (left, right) = (Math.Min(left, room.Floor[i].X), Math.Max(right, room.Floor[i].X));
                (top, bottom) = (Math.Min(top, room.Floor[i].Y), Math.Max(bottom, room.Floor[i].Y));
            }

            edgeCount = shapeCount = 0;
            for (var i = 0; i < project.Furniture.Count; i++)
            {
                if (boxes[i].Low.X < right + Reach && boxes[i].High.X > left - Reach && boxes[i].Low.Z < bottom + Reach && boxes[i].High.Z > top - Reach)
                    AddOutline(boxes[i], room.Level + stepOver, room.Level + headroom, i);
            }
            if (shapeCount == 0)
                return;
            for (var w = 0; w < room.Walls.Count; w++)
            {
                var line = new WallLine(room, room.Walls[w]);
                var at = 0.0;
                while (line.Next(at, false) is { } door)
                {
                    AddWall(line, at, door.Offset, w);
                    at = door.Offset + door.Width;
                }
                AddWall(line, at, line.Length, w);
            }

            // One cell of margin on every side, so that every cell of the room has 4 neighbours.
            cell = Math.Max(Cell, Math.Sqrt((right - left) * (bottom - top) / MostCells));
            columns = (int)Math.Ceiling((right - left) / cell) + 2;
            rows = (int)Math.Ceiling((bottom - top) / cell) + 2;
            FillFloor(room.Floor);
            for (var s = 0; s < shapeCount; s++)
                Paint(s);
            Connect(project, room, found);
        }

        void FillFloor(IReadOnlyList<Vec2> floor)
        {
            var cells = columns * rows;
            if (clear.Length < cells)
            {
                clear = new float[cells];
                nearest = new short[cells];
                region = new int[cells];
                order = new int[cells];
            }
            if (crossings.Length < floor.Count)
                crossings = new double[floor.Count * 2];
            Array.Fill(clear, Outside, 0, cells);
            for (var row = 1; row < rows - 1; row++)
            {
                var y = top + (row - 0.5) * cell;
                var count = 0;
                var before = floor[floor.Count - 1];
                for (var i = 0; i < floor.Count; i++)
                {
                    var corner = floor[i];
                    if (corner.Y > y != before.Y > y)
                        crossings[count++] = (before.X - corner.X) * (y - corner.Y) / (before.Y - corner.Y) + corner.X;
                    before = corner;
                }
                Array.Sort(crossings, 0, count);
                for (var i = 0; i + 1 < count; i += 2)
                {
                    var from = Math.Max(1, (int)Math.Ceiling((crossings[i] - left) / cell + 0.5));
                    var to = Math.Min(columns - 2, (int)Math.Floor((crossings[i + 1] - left) / cell + 0.5));
                    if (to >= from)
                        Array.Fill(clear, (float)Reach, row * columns + from, to - from + 1);
                }
            }
        }

        void Paint(int s)
        {
            ref var shape = ref shapes[s];
            var (minX, maxX, minY, maxY) = (double.MaxValue, double.MinValue, double.MaxValue, double.MinValue);
            for (var e = shape.First; e < shape.First + shape.Count; e++)
            {
                (minX, maxX) = (Math.Min(minX, edges[e].X), Math.Max(maxX, edges[e].X));
                (minY, maxY) = (Math.Min(minY, edges[e].Y), Math.Max(maxY, edges[e].Y));
            }
            var firstColumn = Math.Max(1, (int)((minX - Reach - left) / cell));
            var lastColumn = Math.Min(columns - 2, (int)((maxX + Reach - left) / cell) + 1);
            var lastRow = Math.Min(rows - 2, (int)((maxY + Reach - top) / cell) + 1);
            for (var row = Math.Max(1, (int)((minY - Reach - top) / cell)); row <= lastRow; row++)
            {
                var y = top + (row - 0.5) * cell;
                for (var column = firstColumn; column <= lastColumn; column++)
                {
                    var i = row * columns + column;
                    var now = clear[i];
                    if (now == Outside)
                        continue;
                    var distance = (float)DistanceTo(shape, left + (column - 0.5) * cell, y, now);
                    if (distance < now)
                        (clear[i], nearest[i]) = (distance, (short)s);
                }
            }
        }

        /// Negative inside. Stops at the limit.
        double DistanceTo(in Shape shape, double x, double y, double limit)
        {
            var inside = double.NegativeInfinity;
            var outside = double.PositiveInfinity;
            for (var i = shape.First; i < shape.First + shape.Count; i++)
            {
                ref var e = ref edges[i];
                var (dx, dy) = (x - e.X, y - e.Y);
                var off = dx * e.AlongY - dy * e.AlongX;
                if (off >= limit)
                    return limit;
                if (off < 0)
                {
                    inside = Math.Max(inside, off);
                    continue;
                }
                var along = dx * e.AlongX + dy * e.AlongY;
                var past = along < 0 ? along : along > e.Length ? along - e.Length : 0;
                outside = Math.Min(outside, off * off + past * past);
            }
            return double.IsPositiveInfinity(outside) ? inside : Math.Sqrt(outside);
        }

        /// Lets the water sink: first the floor a person can stand on, then the cells with less and less room.
        /// Where 2 parts meet lies the widest way between them.
        void Connect(Project project, Room room, List<Finding> found)
        {
            regionCount = 1;
            Array.Clear(starts, 0, starts.Length);
            Array.Clear(region, 0, columns * rows);
            for (var row = 1; row < rows - 1; row++)
            {
                for (var column = 1; column < columns - 1; column++)
                {
                    var i = row * columns + column;
                    if (clear[i] == Outside)
                        continue;
                    if (clear[i] < (float)Reach)
                    {
                        starts[Level(clear[i]) + 1]++;
                        continue;
                    }
                    var (before, above) = (region[i - 1], region[i - columns]);
                    var mine = before != 0 ? Root(before) : above != 0 ? Root(above) : AddRegion();
                    if (before != 0 && above != 0)
                        mine = Join(mine, Root(above));
                    region[i] = mine;
                    ref var r = ref regions[mine];
                    r.Count++;
                    r.X += column;
                    r.Y += row;
                    r.XX += column * column;
                    r.YY += row * row;
                    r.XY += column * row;
                }
            }

            var parts = MarkDoors(room);
            for (var i = 1; i < regionCount; i++)
            {
                ref var r = ref regions[i];
                if (r.Parent != i)
                    continue;
                r.Area = r.Floor(cell);
                if (Counts(r))
                    parts++;
            }
            if (parts < 2)
                return;

            for (var i = 1; i < starts.Length; i++)
                starts[i] += starts[i - 1];
            var narrow = starts[starts.Length - 1];
            for (var i = 0; i < columns * rows; i++)
            {
                if (clear[i] != Outside && clear[i] < (float)Reach)
                    order[starts[Level(clear[i])]++] = i;
            }
            for (var n = 0; n < narrow; n++)
            {
                var i = order[n];
                var mine = 0;
                if (region[i] < 0)
                {
                    mine = AddRegion();
                    regions[mine].Door = true;
                }
                for (var side = 0; side < 4; side++)
                {
                    var next = region[side == 0 ? i - 1 : side == 1 ? i + 1 : side == 2 ? i - columns : i + columns];
                    if (next <= 0)
                        continue;
                    next = Root(next);
                    if (mine != 0 && mine != next && Counts(regions[mine]) && Counts(regions[next]))
                    {
                        Report(project, room, i, regions[mine], regions[next], found);
                        if (--parts < 2)
                            return;
                    }
                    mine = mine == 0 ? next : Join(mine, next);
                }
                region[i] = mine == 0 ? AddRegion() : mine;
            }
        }

        /// 0 is almost wide enough. From the middle on, the cells lie inside of a piece.
        static int Level(float clear) => clear > 0
            ? Math.Min(Levels - 1, (int)((Reach - clear) / Reach * Levels))
            : Levels + Math.Min(Levels - 1, (int)(-clear * Levels));

        static bool Counts(in Region r) => r.Door || r.Area >= Niche;

        int AddRegion()
        {
            if (regionCount == regions.Length)
                Array.Resize(ref regions, regionCount * 2);
            regions[regionCount] = new Region { Parent = regionCount };
            return regionCount++;
        }

        int Root(int i)
        {
            while (regions[i].Parent != i)
                i = regions[i].Parent = regions[regions[i].Parent].Parent;
            return i;
        }

        int Join(int a, int b)
        {
            if (a == b)
                return a;
            if (a > b)
                (a, b) = (b, a);
            ref var into = ref regions[a];
            ref var from = ref regions[b];
            from.Parent = a;
            into.Count += from.Count;
            into.X += from.X;
            into.Y += from.Y;
            into.XX += from.XX;
            into.YY += from.YY;
            into.XY += from.XY;
            into.Door |= from.Door;
            // Many niches do not make a part of the room.
            into.Area = Math.Max(into.Area, from.Area);
            return a;
        }

        /// Each door starts at its widest place. Returns how many lie where nobody can stand.
        int MarkDoors(Room room)
        {
            var waiting = 0;
            for (var w = 0; w < room.Walls.Count; w++)
            {
                for (var o = 0; o < room.Walls[w].Openings.Count; o++)
                {
                    var door = room.Walls[w].Openings[o];
                    if (door.Kind == OpeningKind.Window)
                        continue;
                    var line = new WallLine(room, room.Walls[w]);
                    var best = -1;
                    // The first cells inside of the room. Floor and wall may be a little apart.
                    for (var inward = 0.5; inward < 4 && best < 0; inward++)
                    {
                        for (var along = door.Offset + cell / 2; along < door.Offset + door.Width; along += cell)
                        {
                            var at = line.At(along, inward * cell);
                            var (column, row) = ((int)Math.Floor((at.X - left) / cell) + 1, (int)Math.Floor((at.Y - top) / cell) + 1);
                            if (column < 1 || row < 1 || column > columns - 2 || row > rows - 2)
                                continue;
                            var i = row * columns + column;
                            if (clear[i] != Outside && (best < 0 || clear[i] > clear[best]))
                                best = i;
                        }
                    }
                    if (best < 0 || region[best] < 0)
                        continue;
                    if (region[best] > 0)
                    {
                        regions[Root(region[best])].Door = true;
                        continue;
                    }
                    region[best] = -1;
                    waiting++;
                }
            }
            return waiting;
        }

        void Report(Project project, Room room, int i, in Region a, in Region b, List<Finding> found)
        {
            var at = Center(i);
            var first = nearest[i];
            var second = Opposite(first, at);
            // Without a second side the piece itself closes the way, if it leaves next to nothing of it.
            if (second < 0 && (clear[i] > Blocked || shapes[first].Piece < 0))
                return;
            var width = 2.0 * Math.Max(0, clear[i]);
            var place = at;
            if (second >= 0)
            {
                // What the walls leave narrow is no question of furniture.
                if (shapes[first].Piece < 0 && shapes[second].Piece < 0)
                    return;
                var middle = at;
                var exact = Gap(shapes[first], shapes[second], ref middle);
                // Otherwise the narrowest place of these 2 lies elsewhere, not on this way.
                if (Math.Abs(exact - width) <= 2 * cell)
                    (width, place) = (exact, middle);
            }
            if (width > Checks.Passage - 0.001 || !LeadsSomewhere(a, width) || !LeadsSomewhere(b, width))
                return;

            var (piece, other) = (shapes[first].Piece, second < 0 ? -1 : shapes[second].Piece);
            var wall = piece < 0 ? shapes[first].Wall : second >= 0 && other < 0 ? shapes[second].Wall : (int?)null;
            // The order of the project, whichever is nearer: a finding stays the same while a piece moves.
            if (piece < 0 || other >= 0 && other < piece)
                (piece, other) = (other, piece);
            var finding = new Finding
            {
                Kind = FindingKind.NarrowPassage,
                Furniture = project.Furniture[piece].Id,
                Other = other < 0 ? null : project.Furniture[other].Id,
                Room = room.Id,
                Wall = wall,
                Place = new Vec3(place.X, room.Level, place.Y),
                Metres = width,
            };
            // A piece in an open doorway is in the way in both rooms.
            foreach (var f in found)
            {
                if (f.Furniture == finding.Furniture && f.Other == finding.Other && f.Room != finding.Room
                    && Math.Abs(f.Place.X - place.X) < 0.5 && Math.Abs(f.Place.Z - place.Y) < 0.5 && Math.Abs(f.Place.Y - room.Level) < 0.5)
                    return;
            }
            found.Add(finding);
        }

        static bool LeadsSomewhere(in Region r, double width) => r.Door || r.Area >= (width < Squeeze ? Large : Niche);

        /// The nearest shape on the other side of this place, or -1.
        int Opposite(int first, Vec2 at)
        {
            var away = Away(shapes[first], at);
            var best = -1;
            var distance = Checks.Passage;
            for (var s = 0; s < shapeCount; s++)
            {
                if (s == first)
                    continue;
                var d = DistanceTo(shapes[s], at.X, at.Y, distance);
                if (d >= distance)
                    continue;
                var other = Away(shapes[s], at);
                if (away.X * other.X + away.Y * other.Y < -0.25)
                    (best, distance) = (s, d);
            }
            return best;
        }

        /// The direction in which the distance grows.
        Vec2 Away(in Shape shape, Vec2 at)
        {
            const double Little = 0.001;
            return new Vec2(
                (DistanceTo(shape, at.X + Little, at.Y, 9) - DistanceTo(shape, at.X - Little, at.Y, 9)) / (2 * Little),
                (DistanceTo(shape, at.X, at.Y + Little, 9) - DistanceTo(shape, at.X, at.Y - Little, 9)) / (2 * Little));
        }

        /// Exact distance of 2 outlines, and the middle of the narrowest place. Leaves the place if they meet.
        double Gap(in Shape a, in Shape b, ref Vec2 place)
        {
            if (!Apart(a, b) && !Apart(b, a))
                return 0;
            var best = double.PositiveInfinity;
            var (x, y, count) = (0.0, 0.0, 0);
            for (var turn = 0; turn < 2; turn++)
            {
                var (corners, sides) = turn == 0 ? (a, b) : (b, a);
                for (var c = corners.First; c < corners.First + corners.Count; c++)
                {
                    for (var s = sides.First; s < sides.First + sides.Count; s++)
                    {
                        ref var e = ref edges[s];
                        var (cornerX, cornerY) = (edges[c].X, edges[c].Y);
                        var along = (cornerX - e.X) * e.AlongX + (cornerY - e.Y) * e.AlongY;
                        along = Math.Max(0, Math.Min(e.Length, along));
                        var (sideX, sideY) = (e.X + along * e.AlongX, e.Y + along * e.AlongY);
                        var distance = Math.Sqrt((sideX - cornerX) * (sideX - cornerX) + (sideY - cornerY) * (sideY - cornerY));
                        if (distance > best + 1e-7)
                            continue;
                        if (distance < best - 1e-7)
                            (best, x, y, count) = (distance, 0, 0, 0);
                        // As in Box.Between: sides next to each other are narrow all along, so take the mean.
                        (x, y, count) = (x + (cornerX + sideX) / 2, y + (cornerY + sideY) / 2, count + 1);
                    }
                }
            }
            place = new Vec2(x / count, y / count);
            return best;
        }

        bool Apart(in Shape a, in Shape b)
        {
            for (var i = a.First; i < a.First + a.Count; i++)
            {
                ref var e = ref edges[i];
                var apart = true;
                for (var j = b.First; j < b.First + b.Count && apart; j++)
                    apart = (edges[j].X - e.X) * e.AlongY - (edges[j].Y - e.Y) * e.AlongX > -1e-9;
                if (apart)
                    return true;
            }
            return false;
        }

        /// The angle in degrees at which the leaf meets the piece, 90 if it does not.
        public double StopsDoor(in Box box, double low, double high, Vec2 hinge, Vec2 closed, Vec2 into, double length, double slack, out Vec2 place)
        {
            var angle = 90.0;
            place = hinge;
            edgeCount = shapeCount = 0;
            if (!AddOutline(box, low, high, 0))
                return angle;
            if (DistanceTo(shapes[0], hinge.X + closed.X * slack, hinge.Y + closed.Y * slack, 9) < 0)
                return 0;
            for (var i = 0; i < edgeCount; i++)
            {
                ref var e = ref edges[i];
                // The edge as seen from the hinge: u along the closed leaf, v into the room.
                var u = (e.X - hinge.X) * closed.X + (e.Y - hinge.Y) * closed.Y;
                var v = (e.X - hinge.X) * into.X + (e.Y - hinge.Y) * into.Y;
                var du = e.AlongX * closed.X + e.AlongY * closed.Y;
                var dv = e.AlongX * into.X + e.AlongY * into.Y;
                // Its part within the quarter circle. The angle grows or shrinks along it, so the ends are enough.
                var middle = -(u * du + v * dv);
                var square = length * length - (u * u + v * v) + middle * middle;
                if (square <= 0)
                    continue;
                var (from, to) = (Math.Max(0, middle - Math.Sqrt(square)), Math.Min(e.Length, middle + Math.Sqrt(square)));
                Keep(u - slack, du, ref from, ref to);
                Keep(v, dv, ref from, ref to);
                if (from > to)
                    continue;
                for (var end = 0; end < 2; end++)
                {
                    var t = end == 0 ? from : to;
                    var at = Math.Atan2(Math.Max(0, v + t * dv), u + t * du) * 180 / Math.PI;
                    if (at < angle)
                        (angle, place) = (at, new Vec2(e.X + t * e.AlongX, e.Y + t * e.AlongY));
                }
            }
            return angle;
        }

        /// Shortens the way to the part where start + t * slope is not negative.
        static void Keep(double start, double slope, ref double from, ref double to)
        {
            if (Math.Abs(slope) < 1e-9)
            {
                if (start < -1e-9)
                    from = double.PositiveInfinity;
            }
            else if (slope > 0)
                from = Math.Max(from, -start / slope);
            else
                to = Math.Min(to, -start / slope);
        }

        void AddWall(in WallLine line, double from, double to, int wall)
        {
            if (to - from < 0.001)
                return;
            (outline[0], outline[1]) = (line.At(from), line.At(to));
            AddShape(2, -1, wall);
        }

        /// The outline of the part of a piece between 2 heights. False if there is none.
        bool AddOutline(in Box box, double low, double high, int piece)
        {
            if (box.High.Y <= low || box.Low.Y >= high)
                return false;
            if (box.Upright)
            {
                for (var i = 0; i < 4; i++)
                {
                    var corner = box.Corner(i == 0 ? 0 : i == 1 ? 1 : i == 2 ? 5 : 4);
                    outline[i] = new Vec2(corner.X, corner.Z);
                }
                AddShape(4, piece, -1);
                return true;
            }

            // A tilted piece: its edges, cut at both heights.
            var count = 0;
            for (var i = 0; i < 24; i++)
            {
                var (corner, bit) = (i / 3, 1 << i % 3);
                if ((corner & bit) != 0)
                    continue;
                var (p, q) = (box.Corner(corner), box.Corner(corner | bit));
                var (from, to) = (0.0, 1.0);
                Keep(p.Y - low, q.Y - p.Y, ref from, ref to);
                Keep(high - p.Y, p.Y - q.Y, ref from, ref to);
                if (from > to)
                    continue;
                points[count++] = new Vec2(p.X + from * (q.X - p.X), p.Z + from * (q.Z - p.Z));
                points[count++] = new Vec2(p.X + to * (q.X - p.X), p.Z + to * (q.Z - p.Z));
            }
            count = Hull(count);
            if (count < 3)
                return false;
            AddShape(count, piece, -1);
            return true;
        }

        static readonly IComparer<Vec2> ByPlace = Comparer<Vec2>.Create((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));

        /// The convex hull of the points as outline, by Andrew's monotone chain.
        int Hull(int count)
        {
            Array.Sort(points, 0, count, ByPlace);
            var n = 0;
            for (var turn = 0; turn < 2; turn++)
            {
                var start = n;
                for (var i = 0; i < count; i++)
                {
                    var p = points[turn == 0 ? i : count - 1 - i];
                    while (n >= start + 2 && Turn(outline[n - 2], outline[n - 1], p) <= 1e-9)
                        n--;
                    outline[n++] = p;
                }
                // The last point starts the way back.
                n--;
            }
            return n;
        }

        static double Turn(Vec2 a, Vec2 b, Vec2 c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

        void AddShape(int count, int piece, int wall)
        {
            if (edgeCount + count > edges.Length)
                Array.Resize(ref edges, edges.Length * 2);
            if (shapeCount == shapes.Length)
                Array.Resize(ref shapes, shapes.Length * 2);
            shapes[shapeCount++] = new Shape { First = edgeCount, Count = count, Piece = piece, Wall = wall };
            for (var i = 0; i < count; i++)
            {
                var (p, q) = (outline[i], outline[(i + 1) % count]);
                var length = Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y));
                edges[edgeCount++] = new Edge { X = p.X, Y = p.Y, AlongX = (q.X - p.X) / length, AlongY = (q.Y - p.Y) / length, Length = length };
            }
        }
    }
}
