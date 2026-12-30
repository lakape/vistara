using System;
using System.Collections.Generic;
using System.Linq;

namespace Vistara.Core
{
    /// The floors of a home, one above the other. They are not kept: every room and plan has a level, and what is near together is one storey.
    public static class Storeys
    {
        /// A step inside of a storey is lower.
        public const double Least = 0.5;
        /// From one floor to the next for a home that is not known yet, and what is between a ceiling and the floor above it.
        const double Usual = 2.8, Between = 0.3;

        /// The levels from the lowest to the highest.
        public static IReadOnlyList<double> Of(Project project)
        {
            var storeys = new List<double>();
            foreach (var level in project.Rooms.Select(r => r.Level).Concat(project.Plans.Select(p => p.Level)).OrderBy(l => l))
                if (storeys.Count == 0 || level - storeys[storeys.Count - 1] >= Least)
                    storeys.Add(level);
            return storeys;
        }

        /// The storey something at this height belongs to, as a place in the list. What lies on a floor can be a little below it.
        public static int At(IReadOnlyList<double> storeys, double height)
        {
            var at = 0;
            while (at + 1 < storeys.Count && storeys[at + 1] <= height + 0.1)
                at++;
            return at;
        }

        /// The room above whose floor somebody stands. Not the one above the ceiling.
        public static Room? RoomAt(Project project, Vec3 feet) =>
            project.Rooms.Where(r => Math.Abs(r.Level - feet.Y) < 1.5 && Tracing.Contains(r, new Vec2(feet.X, feet.Z))).OrderBy(r => Math.Abs(r.Level - feet.Y)).FirstOrDefault();

        /// The level for a storey on top of all others.
        public static double Above(Project project) =>
            Math.Round(project.Rooms.Select(r => r.Level + r.Height + Between).Concat(project.Plans.Select(p => p.Level + Usual)).DefaultIfEmpty(0).Max(), 2);

        public static double Below(Project project) => Math.Round(Of(project).DefaultIfEmpty(Usual).First() - Usual, 2);

        /// Only what is on these storeys, so without the outside. The materials are those that nothing else uses.
        public static Project Only(Project project, Func<int, bool> storey)
        {
            var storeys = Of(project);
            bool Is(double height) => storey(At(storeys, height));
            var furniture = project.Furniture.Where(f => f.Source != FurnitureSource.Outside && Is(f.Position.Y)).ToArray();
            var ids = new HashSet<string>(furniture.Select(f => f.Id));
            var rooms = project.Rooms.Where(r => Is(r.Level)).ToArray();
            var others = new HashSet<string?>(project.Rooms.Except(rooms).SelectMany(Arranging.Materials));
            return project with
            {
                Rooms = rooms,
                Furniture = furniture,
                Materials = project.Materials.Where(m => !others.Contains(m.Id)).ToArray(),
                Lights = project.Lights.Where(l => l.Furniture != null ? ids.Contains(l.Furniture) : Is(l.Position.Y)).ToArray(),
                Plans = project.Plans.Where(p => Is(p.Level)).ToArray(),
                Notes = project.Notes.Where(n => n.Furniture != null ? ids.Contains(n.Furniture) : Is(n.Position.Y)).ToArray(),
            };
        }

        /// A storey and everything above it, higher or lower. Null if it would be too near to the one below.
        public static Edit? Lift(Project project, int storey, double by)
        {
            var storeys = Of(project);
            if (storey > 0 && storeys[storey] + by - storeys[storey - 1] < 1)
                return null;
            var moved = Only(project, s => s >= storey);
            Vec3 Up(Vec3 p) => new Vec3(p.X, p.Y + by, p.Z);
            var changes = moved.Rooms.Select(r => Change.Replace(r, r with { Level = r.Level + by }))
                .Concat(moved.Plans.Select(p => Change.Replace(p, p with { Level = p.Level + by })))
                .Concat(moved.Furniture.Select(f => Change.Replace(f, f with { Position = Up(f.Position) })))
                // The stairs from below still end on this storey.
                .Concat(project.Furniture.Where(f => f.Stairs != null && !moved.Furniture.Contains(f) && storey > 0 && Math.Abs(Stairs.Top(f) - storeys[storey]) <= Stairs.Step && f.Size.Y + by > 0.1)
                    .Select(f => Change.Replace(f, f.Resize(new Vec3(f.Size.X, f.Size.Y + by, f.Size.Z)).SetSizeAsOriginal())))
                .Concat(moved.Lights.Select(l => Change.Replace(l, l with { Position = Up(l.Position) })))
                .Concat(moved.Notes.Where(n => n.Furniture == null).Select(n => Change.Replace(n, n with { Position = Up(n.Position) }))).ToArray();
            return changes.Length == 0 || by == 0 ? null : new Edit { Changes = changes };
        }
    }
}
