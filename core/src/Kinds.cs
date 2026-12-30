using System;
using System.Collections.Generic;
using System.Linq;

namespace Vistara.Core
{
    /// Furniture that a scan did not recognise and the user adds.
    public static class Kinds
    {
        /// The categories that a scan knows too, with usual measures, to begin with. Empty is anything else.
        public static readonly IReadOnlyList<(string Category, Vec3 Size)> All = new[]
        {
            ("sofa", new Vec3(2, 0.85, 0.95)), ("chair", new Vec3(0.5, 0.9, 0.55)), ("table", new Vec3(1.4, 0.75, 0.8)), ("bed", new Vec3(1.6, 0.6, 2.05)),
            ("storage", new Vec3(1, 1.9, 0.45)), ("lamp", new Vec3(0.4, 1.6, 0.4)), ("television", new Vec3(1.25, 0.72, 0.08)), ("refrigerator", new Vec3(0.6, 1.85, 0.65)),
            ("stove", new Vec3(0.6, 0.9, 0.6)), ("oven", new Vec3(0.6, 0.6, 0.55)), ("dishwasher", new Vec3(0.6, 0.85, 0.6)), ("washer", new Vec3(0.6, 0.85, 0.6)),
            ("sink", new Vec3(0.6, 0.85, 0.5)), ("toilet", new Vec3(0.4, 0.8, 0.65)), ("bathtub", new Vec3(1.7, 0.6, 0.75)), ("fireplace", new Vec3(1.2, 1.1, 0.4)),
            ("", new Vec3(0.5, 0.5, 0.5)),
        };

        /// Stands on the floor at a place of the home, with its back to a wall that is near. A television hangs where the place is.
        public static Furniture Missed(Project project, string category, Vec3 at)
        {
            var size = All.First(k => k.Category == category).Size;
            var room = Room(project, at);
            var (x, z, turn) = (at.X, at.Z, 0.0);
            var spot = new Vec2(at.X, at.Z);
            if (room?.Walls.Where(w => Tracing.Distance(w.Start, w.End) > 0.01).OrderBy(w => Tracing.Beside(w, spot).Away).FirstOrDefault() is { } wall && Tracing.Beside(wall, spot) is var (along, away) && away < size.Z / 2 + 0.4)
            {
                var length = Tracing.Distance(wall.Start, wall.End);
                // Not beyond the corners, if it fits between them.
                var half = Math.Min(size.X, length) / 2;
                var on = Tracing.At(wall, Math.Max(half, Math.Min(length - half, along)));
                var (inX, inZ) = (-(wall.End.Y - wall.Start.Y) / length, (wall.End.X - wall.Start.X) / length);
                if (!Tracing.Contains(room, new Vec2(on.X + inX * 0.05, on.Y + inZ * 0.05)))
                    (inX, inZ) = (-inX, -inZ);
                (x, z, turn) = (on.X + inX * (size.Z / 2 + 0.01), on.Y + inZ * (size.Z / 2 + 0.01), Math.Atan2(inX, inZ));
            }
            var floor = room?.Level ?? at.Y;
            var y = category == "television" && at.Y > floor + size.Y / 2 ? at.Y : floor + size.Y / 2;
            return new Furniture
            {
                Id = Part.NewId(),
                Category = category,
                Source = FurnitureSource.Scanned,
                Position = new Vec3(x, y, z),
                Rotation = new Rotation(0, Math.Sin(turn / 2), 0, Math.Cos(turn / 2)),
                Size = size,
                OriginalSize = size,
            };
        }

        /// The room around a place, or beside it if the place is in a wall.
        static Room? Room(Project project, Vec3 at) =>
            project.Rooms.Where(r => at.Y > r.Level - 0.3 && at.Y < r.Level + r.Height + 0.3).Select(r => (Room: r, Away: Away(r, new Vec2(at.X, at.Z))))
                .Where(r => r.Away < 0.3).OrderBy(r => r.Away).FirstOrDefault().Room;

        static double Away(Room room, Vec2 at) => Tracing.Contains(room, at) ? 0 : room.Walls.Where(w => Tracing.Distance(w.Start, w.End) > 0.01).Select(w => Tracing.Beside(w, at).Away).DefaultIfEmpty(double.MaxValue).Min();

        /// The furniture of each room, and at the end what is in none of them. The outside is no furniture of a room.
        public static IReadOnlyList<(Room? Room, IReadOnlyList<Furniture> Furniture)> ByRoom(Project project)
        {
            var all = project.Furniture.Where(f => f.Source != FurnitureSource.Outside).ToLookup(f => Room(project, f.Position)?.Id);
            return project.Rooms.Select(r => ((Room?)r, (IReadOnlyList<Furniture>)all[r.Id].ToArray()))
                .Append((null, all[null].ToArray())).Where(r => r.Item1 != null || r.Item2.Count > 0).ToArray();
        }
    }
}