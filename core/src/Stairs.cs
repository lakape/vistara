using System;
using System.Collections.Generic;
using System.Linq;

namespace Vistara.Core
{
    /// The way up, as somebody sees it who stands in front of the first step.
    public enum StairsShape { Straight, Left, Right, BackLeft, BackRight }

    /// Stairs are a piece of furniture without a model: every app draws the same steps in its box.
    /// The first step is at the front, the last one is level with the upper floor.
    public static class Stairs
    {
        /// Usual measures of a step, and of the stairs across the way up.
        const double Rise = 0.18, Tread = 0.26, Width = 0.9;
        /// Somebody on the stairs needs so much room above the head. Where there is less, the floor above is open.
        const double Headroom = 2;
        /// Ceiling and floor above it, where the opening goes through.
        const double Slab = 0.3;
        /// Somebody walks onto what is not higher, and does not step off what is not lower.
        public const double Step = 0.5;

        /// A step or a landing, in the axes of the piece from its middle. Top is above its lower side.
        public readonly struct Tile
        {
            public Tile(double left, double back, double right, double front, double top) => (Left, Back, Right, Front, Top) = (left, back, right, front, top);
            public double Left { get; }
            public double Back { get; }
            public double Right { get; }
            public double Front { get; }
            public double Top { get; }
            public bool Contains(double x, double z) => x >= Left && x <= Right && z >= Back && z <= Front;
        }

        public static int Count(double height) => Math.Max(2, (int)Math.Round(height / Rise));

        /// Comfortable steps up to this height.
        public static Vec3 Usual(StairsShape shape, double height)
        {
            var treads = Count(height) * Tread;
            return shape switch
            {
                StairsShape.Straight => new Vec3(Width, height, Round(treads)),
                // The landing is one of the steps.
                StairsShape.Left or StairsShape.Right => new Vec3(Round(Width + (treads - Tread) / 2), height, Round(Width + (treads - Tread) / 2)),
                _ => new Vec3(2 * Width, height, Round(Width + (treads - Tread) / 2)),
            };
            static double Round(double metres) => Math.Round(metres, 2);
        }

        /// From the lowest to the highest.
        public static IReadOnlyList<Tile> Tiles(StairsShape shape, Vec3 size)
        {
            var (x, z, count) = (size.X / 2, size.Z / 2, Count(size.Y));
            var tiles = new List<Tile>();
            double Top() => size.Y * (tiles.Count + 1) / count;
            // From the front to the back, or the other way.
            void Along(int steps, double left, double right, double from, double to)
            {
                for (var i = 0; i < steps; i++)
                {
                    var (a, b) = (from + (to - from) * i / steps, from + (to - from) * (i + 1) / steps);
                    tiles.Add(new Tile(left, Math.Min(a, b), right, Math.Max(a, b), Top()));
                }
            }

            if (shape == StairsShape.Straight || count < 4)
            {
                Along(count, -x, x, z, -z);
                return tiles;
            }
            // Drawn for the turn to the left: up on the right side.
            if (shape == StairsShape.Left || shape == StairsShape.Right)
            {
                var wide = Math.Min(Width, 0.45 * Math.Min(size.X, size.Z));
                var (ahead, aside) = (size.Z - wide, size.X - wide);
                var first = Math.Max(1, Math.Min(count - 2, (int)Math.Round((count - 1) * ahead / (ahead + aside))));
                Along(first, x - wide, x, z, -z + wide);
                tiles.Add(new Tile(x - wide, -z, x, -z + wide, Top()));
                var rest = count - tiles.Count;
                for (var i = 0; i < rest; i++)
                    tiles.Add(new Tile(x - wide - aside * (i + 1) / rest, -z, x - wide - aside * i / rest, -z + wide, Top()));
            }
            else
            {
                var deep = Math.Min(x, 0.45 * size.Z);
                Along((count - 1) / 2, 0, x, z, -z + deep);
                tiles.Add(new Tile(-x, -z, x, -z + deep, Top()));
                Along(count - tiles.Count, -x, 0, -z + deep, z);
            }
            return shape == StairsShape.Right || shape == StairsShape.BackRight ? tiles.Select(t => new Tile(-t.Right, t.Back, -t.Left, t.Front, t.Top)).ToArray() : tiles;
        }

        public static double Foot(Furniture stairs) => stairs.Position.Y - stairs.Size.Y / 2;
        public static double Top(Furniture stairs) => stairs.Position.Y + stairs.Size.Y / 2;

        /// The part of the steps that is open above, as few boxes as possible.
        public static IReadOnlyList<Tile> Open(StairsShape shape, Vec3 size)
        {
            var open = new List<Tile>();
            foreach (var tile in Tiles(shape, size).Where(t => t.Top + Headroom > size.Y - Slab))
            {
                var last = open.Count - 1;
                var before = last < 0 ? default : open[last];
                bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;
                if (last >= 0 && (Near(before.Left, tile.Left) && Near(before.Right, tile.Right) && (Near(before.Back, tile.Front) || Near(before.Front, tile.Back))
                    || Near(before.Back, tile.Back) && Near(before.Front, tile.Front) && (Near(before.Left, tile.Right) || Near(before.Right, tile.Left))))
                    open[last] = new Tile(Math.Min(before.Left, tile.Left), Math.Min(before.Back, tile.Back), Math.Max(before.Right, tile.Right), Math.Max(before.Front, tile.Front), tile.Top);
                else
                    open.Add(tile);
            }
            return open;
        }

        /// An opening in a floor or a ceiling, convex. Low is the ceiling below.
        public readonly struct Hole
        {
            public Hole(Vec2[] outline, double low) => (Outline, Low) = (outline, low);
            public Vec2[] Outline { get; }
            public double Low { get; }
        }

        /// What the stairs cut out of the floor of this room, or out of its ceiling.
        public static IReadOnlyList<Hole> Holes(Project project, Room room, bool ceiling)
        {
            var holes = new List<Hole>();
            foreach (var stairs in project.Furniture)
            {
                if (!(stairs.Stairs is { } shape))
                    continue;
                var (foot, top) = (Foot(stairs), Top(stairs));
                var level = ceiling ? room.Level + room.Height : room.Level;
                // The floor may be a small step higher or lower. The ceiling is anywhere on the way, but not that of the storey above.
                if (ceiling ? level < foot + 1 || level > top + 0.05 || Math.Abs(room.Level - foot) > Step : Math.Abs(level - top) > Step)
                    continue;
                var low = project.Rooms.Where(r => Math.Abs(r.Level - foot) <= Step && Tracing.Contains(r, new Vec2(stairs.Position.X, stairs.Position.Z))).Select(r => r.Level + r.Height).DefaultIfEmpty(top - Slab).First();
                foreach (var tile in Open(shape, stairs.Size))
                    holes.Add(new Hole(Outline(stairs, tile), low));
            }
            return holes;
        }

        /// Around a step, seen from above.
        public static Vec2[] Outline(Furniture stairs, Tile tile) =>
            new[] { Out(stairs, tile.Left, tile.Back), Out(stairs, tile.Right, tile.Back), Out(stairs, tile.Right, tile.Front), Out(stairs, tile.Left, tile.Front) };

        /// A convex shape without a convex hole, in convex parts.
        public static IEnumerable<Vec2[]> Cut(Vec2[] shape, Vec2[] hole)
        {
            var parts = new List<Vec2[]>();
            var turn = Math.Sign(Area(hole));
            var rest = shape;
            for (var i = 0; i < hole.Length; i++)
            {
                var (a, b) = (hole[i], hole[(i + 1) % hole.Length]);
                double Inside(Vec2 p) => ((b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X)) * turn;
                var outer = Half(rest, p => -Inside(p));
                rest = Half(rest, Inside);
                if (IsSomething(outer))
                    parts.Add(outer);
                if (!IsSomething(rest))
                    // They do not meet, so the shape stays in one part.
                    return new[] { shape };
            }
            return parts;

            static bool IsSomething(Vec2[] part) => part.Length > 2 && Math.Abs(Area(part)) > 1e-7;
            static double Area(Vec2[] all) => all.Select((p, i) => (P: p, Q: all[(i + 1) % all.Length])).Sum(e => e.P.X * e.Q.Y - e.Q.X * e.P.Y) / 2;
            static Vec2[] Half(Vec2[] all, Func<Vec2, double> side)
            {
                var kept = new List<Vec2>();
                for (var i = 0; i < all.Length; i++)
                {
                    var (p, q) = (all[i], all[(i + 1) % all.Length]);
                    var (from, to) = (side(p), side(q));
                    if (from >= 0)
                        kept.Add(p);
                    if (from > 0 && to < 0 || from < 0 && to > 0)
                        kept.Add(new Vec2(p.X + (q.X - p.X) * from / (from - to), p.Y + (q.Y - p.Y) * from / (from - to)));
                }
                return kept.ToArray();
            }
        }

        /// The height on which somebody stands who goes from one place to another: a step or a floor. The height of the second place does not matter.
        /// Null where nobody can go: into or off the side of the stairs, into the hole beside them, or below them where there is no room for the head.
        /// Outside of all rooms it stays as it is.
        public static double? Ground(Project project, Vec3 from, Vec3 to)
        {
            double? near = null;
            void Try(double height)
            {
                if (near == null || Math.Abs(height - from.Y) < Math.Abs(near.Value - from.Y))
                    near = height;
            }
            // Over the steps, over a hole in the floor, and on a step until now.
            var (isOver, isOpen, climbs) = (false, false, false);
            foreach (var stairs in project.Furniture)
            {
                if (!(stairs.Stairs is { } shape))
                    continue;
                var (foot, tiles) = (Foot(stairs), Tiles(shape, stairs.Size));
                var (beforeX, beforeZ) = In(stairs, from);
                climbs |= tiles.Any(t => t.Contains(beforeX, beforeZ) && Math.Abs(foot + t.Top - from.Y) < 0.05);
                var (x, z) = In(stairs, to);
                foreach (var tile in tiles.Where(t => t.Contains(x, z)))
                {
                    var above = foot + tile.Top - from.Y;
                    if (above > Step && above < Headroom)
                        return null;
                    isOver |= above <= Step;
                    if (Math.Abs(above) <= Step)
                        Try(from.Y + above);
                }
                isOpen |= Math.Abs(Top(stairs) - from.Y) <= Step && Open(shape, stairs.Size).Any(t => t.Contains(x, z));
            }
            // A step covers the floor below it.
            if (near == null && Storeys.RoomAt(project, new Vec3(to.X, from.Y, to.Z)) is { } room && Math.Abs(room.Level - from.Y) is var away && !(away <= Step ? isOpen : climbs))
                Try(room.Level);
            return near ?? (isOver || isOpen || climbs ? (double?)null : from.Y);
        }
        /// New stairs from this room to the storey above, or null if there is none. Along a wall, where they are least in the way.
        public static Furniture? Suggest(Project project, Room room)
        {
            const double Gap = 0.02, Free = 0.6;
            var storeys = Storeys.Of(project);
            var next = Storeys.At(storeys, room.Level) + 1;
            if (next >= storeys.Count || storeys[next] - room.Level < Step)
                return null;
            var height = storeys[next] - room.Level;
            var before = Checks.Find(project).Count;
            var (best, least) = ((Furniture?)null, int.MaxValue);
            foreach (var shape in new[] { StairsShape.Straight, StairsShape.BackLeft, StairsShape.BackRight, StairsShape.Left, StairsShape.Right })
            {
                var size = Usual(shape, height);
                foreach (var wall in room.Walls)
                {
                    var length = Tracing.Distance(wall.Start, wall.End);
                    if (length < size.Z + 2 * Gap)
                        continue;
                    var (x, z) = ((wall.End.X - wall.Start.X) / length, (wall.End.Y - wall.Start.Y) / length);
                    var middle = Tracing.At(wall, length / 2);
                    var side = Tracing.Contains(room, new Vec2(middle.X - z * 0.05, middle.Y + x * 0.05)) ? size.X / 2 + Gap : -size.X / 2 - Gap;
                    foreach (var share in new[] { 0, 1, 0.5 })
                        foreach (var way in new[] { 1, -1 })
                        {
                            var at = Tracing.At(wall, size.Z / 2 + Gap + (length - size.Z - 2 * Gap) * share);
                            var half = Math.Atan2(x * way, z * way) / 2;
                            var piece = new Furniture
                            {
                                Id = Part.NewId(),
                                Category = "stairs",
                                Source = FurnitureSource.Added,
                                Stairs = shape,
                                Size = size,
                                OriginalSize = size,
                                Position = new Vec3(Math.Round(at.X - z * side, 3), room.Level + height / 2, Math.Round(at.Y + x * side, 3)),
                                Rotation = new Rotation(0, Math.Sin(half), 0, Math.Cos(half)),
                            };
                            // Each problem that comes with it, and nobody gets on or off.
                            var bad = Math.Max(0, Checks.Find(project with { Furniture = project.Furniture.Append(piece).ToArray() }).Count - before);
                            var tiles = Tiles(shape, size);
                            var corners = Outline(piece, new Tile(-size.X / 2, -size.Z / 2, size.X / 2, size.Z / 2, 0));
                            bad += 3 * corners.Count(c => !Tracing.Contains(room, c));
                            bad += Tracing.Contains(room, Beyond(piece, tiles[1], tiles[0])) ? 0 : 3;
                            var last = Beyond(piece, tiles[tiles.Count - 2], tiles[tiles.Count - 1]);
                            bad += project.Rooms.Any(r => Math.Abs(r.Level - storeys[next]) <= Step && Tracing.Contains(r, last) && Tracing.Contains(r, new Vec2(at.X - z * side, at.Y + x * side))) ? 0 : 3;
                            // Not in front of a window, if there is another place.
                            var along = Tracing.Beside(wall, at).Along;
                            bad += wall.Openings.Any(o => o.Offset < along + size.Z / 2 && o.Offset + o.Width > along - size.Z / 2) ? 1 : 0;
                            if (bad < least)
                                (best, least) = (piece, bad);
                        }
                }
                if (least == 0)
                    break;
            }
            return best;

            // A step on from one tile over the next.
            static Vec2 Beyond(Furniture piece, Tile from, Tile over)
            {
                var (x, z) = ((over.Left + over.Right - from.Left - from.Right) / 2, (over.Front + over.Back - from.Front - from.Back) / 2);
                var length = Math.Sqrt(x * x + z * z);
                return Out(piece, (over.Left + over.Right) / 2 + x / length * Free, (over.Front + over.Back) / 2 + z / length * Free);
            }
        }

        // Upright pieces only turn around the vertical axis. A tilted one is taken as if it stood.

        static (double Sin, double Cos) Turn(Rotation r)
        {
            var (x, z) = (2 * (r.X * r.Z + r.W * r.Y), 1 - 2 * (r.X * r.X + r.Y * r.Y));
            var length = Math.Sqrt(x * x + z * z);
            return length < 1e-9 ? (0, 1) : (x / length, z / length);
        }

        static Vec2 Out(Furniture piece, double x, double z)
        {
            var (sin, cos) = Turn(piece.Rotation);
            return new Vec2(piece.Position.X + x * cos + z * sin, piece.Position.Z - x * sin + z * cos);
        }

        static (double X, double Z) In(Furniture piece, Vec3 at)
        {
            var (sin, cos) = Turn(piece.Rotation);
            var (x, z) = (at.X - piece.Position.X, at.Z - piece.Position.Z);
            return (x * cos - z * sin, x * sin + z * cos);
        }
    }
}
