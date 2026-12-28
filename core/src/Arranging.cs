using System;
using System.Collections.Generic;
using System.Linq;

namespace Vistara.Core
{
    /// What a colour is put on.
    public enum PaintArea { Wall, Walls, Floor, Ceiling }

    /// The steps a user makes in a room, each with everything that belongs to it.
    public static class Arranging
    {
        /// A piece after moving, turning or resizing. Its lights go with it.
        public static Edit Replace(Project project, Furniture before, Furniture after)
        {
            var changes = new List<Change> { Change.Replace(before, after) };
            foreach (var light in project.Lights.Where(l => l.Furniture == before.Id))
                changes.Add(Change.Replace(light, Follow(light, before, after)));
            return new Edit { Changes = changes };
        }

        public static Edit Delete(Project project, Furniture furniture) => new Edit
        {
            Changes = project.Lights.Where(l => l.Furniture == furniture.Id).Cast<Part>().Append(furniture).Select(Change.Delete).ToArray(),
        };

        /// The copy stands beside the piece. Returns its id too, to select it.
        public static (Edit Edit, string Id) Duplicate(Project project, Furniture furniture)
        {
            var aside = Turn(furniture.Rotation, new Vec3(furniture.Size.X + 0.1, 0, 0));
            var copy = furniture with { Id = Part.NewId(), Position = Add(furniture.Position, aside) };
            var parts = new List<Part> { copy };
            foreach (var light in project.Lights.Where(l => l.Furniture == furniture.Id))
                parts.Add(light with { Id = Part.NewId(), Furniture = copy.Id, Position = Add(light.Position, aside) });
            return (new Edit { Changes = parts.Select(Change.Add).ToArray() }, copy.Id);
        }

        /// Colours only what was asked for, also if it shares its material with other walls. Null if it has this colour already.
        public static Edit? Paint(Project project, Room room, PaintArea area, int wall, string color)
        {
            var old = area switch
            {
                PaintArea.Floor => room.FloorMaterial,
                PaintArea.Ceiling => room.CeilingMaterial,
                _ => room.Walls[wall].Material,
            };
            var like = project.Materials.FirstOrDefault(m => m.Id == old) ?? new Material();
            // Paint covers a wallpaper, and a texture tinted with a colour would not show the colour that was picked.
            var wanted = like with { Id = Part.NewId(), Name = "", Color = color, Texture = null, TextureSize = null };
            var same = project.Materials.FirstOrDefault(m => (m with { Id = "", Name = "" }) == (wanted with { Id = "" }));
            var material = same ?? wanted;
            var after = area switch
            {
                PaintArea.Floor => room with { FloorMaterial = material.Id },
                PaintArea.Ceiling => room with { CeilingMaterial = material.Id },
                _ => room with { Walls = room.Walls.Select((w, i) => area == PaintArea.Walls || i == wall ? w with { Material = material.Id } : w).ToArray() },
            };
            if (Editing.Same(room, after))
                return null;

            var changes = new List<Change>();
            if (same == null)
                changes.Add(Change.Add(material));
            changes.Add(Change.Replace(room, after));
            // Otherwise every colour that was tried would stay in the project.
            var used = new HashSet<string?>(project.Rooms.Where(r => r.Id != room.Id).Append(after).SelectMany(Materials));
            changes.AddRange(project.Materials.Where(m => Materials(room).Contains(m.Id) && !used.Contains(m.Id)).Select(Change.Delete));
            return new Edit { Changes = changes };
        }

        static IEnumerable<string?> Materials(Room room) => room.Walls.Select(w => w.Material).Append(room.FloorMaterial).Append(room.CeilingMaterial);

        static Light Follow(Light light, Furniture before, Furniture after)
        {
            var local = Turn(Inverse(before.Rotation), Add(light.Position, before.Position, -1));
            local = new Vec3(local.X * after.Size.X / before.Size.X, local.Y * after.Size.Y / before.Size.Y, local.Z * after.Size.Z / before.Size.Z);
            return light with
            {
                Position = Add(after.Position, Turn(after.Rotation, local)),
                Rotation = Unit(Times(Times(after.Rotation, Inverse(before.Rotation)), light.Rotation)),
            };
        }

        static Vec3 Add(Vec3 a, Vec3 b, double times = 1) => new Vec3(a.X + b.X * times, a.Y + b.Y * times, a.Z + b.Z * times);

        static Rotation Inverse(Rotation r) => new Rotation(-r.X, -r.Y, -r.Z, r.W);

        static Vec3 Turn(Rotation r, Vec3 v)
        {
            var t = Times(Times(r, new Rotation(v.X, v.Y, v.Z, 0)), Inverse(r));
            return new Vec3(t.X, t.Y, t.Z);
        }

        static Rotation Times(Rotation a, Rotation b) => new Rotation(
            a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
            a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
            a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
            a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);

        // Rounding must not add up over many moves.
        static Rotation Unit(Rotation r)
        {
            var length = Math.Sqrt(r.X * r.X + r.Y * r.Y + r.Z * r.Z + r.W * r.W);
            return new Rotation(r.X / length, r.Y / length, r.Z / length, r.W / length);
        }
    }
}
