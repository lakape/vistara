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
            Changes = project.Lights.Where(l => l.Furniture == furniture.Id).Cast<Part>().Concat(project.Notes.Where(n => n.Furniture == furniture.Id)).Append(furniture).Select(Change.Delete).ToArray(),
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

        /// A new note at a point of a piece, or of the room.
        public static Note Pin(Vec3 place, Furniture? piece)
        {
            var note = new Note { Id = Part.NewId(), Position = place };
            if (piece == null)
                return note;
            var local = Turn(Inverse(piece.Rotation), Add(place, piece.Position, -1));
            return note with { Furniture = piece.Id, Position = new Vec3(local.X / piece.Size.X, local.Y / piece.Size.Y, local.Z / piece.Size.Z) };
        }

        /// Where a note is in the home. Null if its piece is gone.
        public static Vec3? PlaceOf(Project project, Note note)
        {
            if (note.Furniture == null)
                return note.Position;
            if (!(project.Furniture.FirstOrDefault(f => f.Id == note.Furniture) is { } piece))
                return null;
            var local = new Vec3(note.Position.X * piece.Size.X, note.Position.Y * piece.Size.Y, note.Position.Z * piece.Size.Z);
            return Add(piece.Position, Turn(piece.Rotation, local));
        }

        /// Colours only what was asked for, also if it shares its material with other walls. Null if it has this colour already.
        public static Edit? Paint(Project project, Room room, PaintArea area, int wall, string color) =>
            // Paint covers a wallpaper, and a texture tinted with a colour would not show the colour that was picked. A pattern is made for it.
            Cover(project, room, area, wall, m => m.Pattern != null ? m with { Color = color } : m with { Color = color, Texture = null, TextureSize = null });

        /// Gives only what was asked for another look, also if it shares its material with other walls. Null if it looks like this already.
        public static Edit? Cover(Project project, Room room, PaintArea area, int wall, Func<Material, Material> look)
        {
            var old = area switch
            {
                PaintArea.Floor => room.FloorMaterial,
                PaintArea.Ceiling => room.CeilingMaterial,
                _ => room.Walls[wall].Material,
            };
            var like = project.Materials.FirstOrDefault(m => m.Id == old) ?? new Material();
            var wanted = look(like) with { Id = Part.NewId(), Name = "" };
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

        /// The whole home in another scale, for a scan that is a little off. Added furniture has its real size already and only moves along.
        /// The outside is another scan with its own scale.
        /// The level stays where it is.
        public static Edit Scale(Project project, double by, double level = 0)
        {
            var changes = new List<Change>();
            double Y(double y) => level + (y - level) * by;
            Vec3 At(Vec3 p) => new Vec3(p.X * by, Y(p.Y), p.Z * by);
            foreach (var room in project.Rooms)
                changes.Add(Change.Replace(room, room with
                {
                    Floor = room.Floor.Select(c => Times(c, by)).ToArray(),
                    Level = Y(room.Level),
                    Height = room.Height * by,
                    Walls = room.Walls.Select(w => Scale(w, room.Height, by)).ToArray(),
                }));
            foreach (var material in project.Materials)
                // The size of a tile was chosen, not scanned.
                if (material.Pattern == null && material.TextureSize is { } size)
                    changes.Add(Change.Replace(material, material with { TextureSize = Times(size, by) }));
            var moved = new Dictionary<string, (Furniture Before, Furniture After)>();
            foreach (var piece in project.Furniture)
            {
                var place = At(piece.Position);
                var after = piece.Source == FurnitureSource.Outside ? piece : piece.Source == FurnitureSource.Added && piece.Stairs == null
                    // What stands on the floor or on a table still does.
                    ? piece with { Position = new Vec3(place.X, Y(piece.Position.Y - piece.Size.Y / 2) + piece.Size.Y / 2, place.Z) }
                    : piece with { Position = place, Size = Add(default, piece.Size, by), OriginalSize = Add(default, piece.OriginalSize, by) };
                moved[piece.Id] = (piece, after);
                if (after != piece)
                    changes.Add(Change.Replace(piece, after));
            }
            foreach (var light in project.Lights)
            {
                var isAdded = false;
                var after = light with { Position = At(light.Position) };
                if (light.Furniture != null)
                {
                    var (before, now) = moved[light.Furniture];
                    (after, isAdded) = (Follow(light, before, now), before.Source == FurnitureSource.Added);
                }
                changes.Add(Change.Replace(light, isAdded || !(light.Area is { } area) ? after : after with { Area = Times(area, by) }));
            }
            foreach (var plan in project.Plans)
                changes.Add(Change.Replace(plan, plan with { Corner = Times(plan.Corner, by), Size = Times(plan.Size, by), Level = Y(plan.Level) }));
            foreach (var note in project.Notes.Where(n => n.Furniture == null))
                changes.Add(Change.Replace(note, note with { Position = At(note.Position) }));
            return new Edit { Changes = changes };
        }

        static Wall Scale(Wall wall, double height, double by)
        {
            // An opening may be measured a little beyond its wall. In a larger home that would be too much.
            const double Beyond = 0.049;
            var length = Math.Sqrt(Math.Pow(wall.End.X - wall.Start.X, 2) + Math.Pow(wall.End.Y - wall.Start.Y, 2));
            return wall with
            {
                Start = Times(wall.Start, by),
                End = Times(wall.End, by),
                Openings = wall.Openings.Select(o =>
                {
                    var (left, sill) = (Math.Max(-Beyond, o.Offset * by), Math.Max(-Beyond, o.Sill * by));
                    return o with
                    {
                        Offset = left,
                        Sill = sill,
                        Width = Math.Min(length * by + Beyond, (o.Offset + o.Width) * by) - left,
                        Height = Math.Min(height * by + Beyond, (o.Sill + o.Height) * by) - sill,
                    };
                }).ToArray(),
            };
        }

        static Vec2 Times(Vec2 a, double by) => new Vec2(a.X * by, a.Y * by);

        internal static IEnumerable<string?> Materials(Room room) => room.Walls.Select(w => w.Material).Append(room.FloorMaterial).Append(room.CeilingMaterial);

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

        internal static Vec3 Add(Vec3 a, Vec3 b, double times = 1) => new Vec3(a.X + b.X * times, a.Y + b.Y * times, a.Z + b.Z * times);

        internal static Rotation Inverse(Rotation r) => new Rotation(-r.X, -r.Y, -r.Z, r.W);

        internal static Vec3 Turn(Rotation r, Vec3 v)
        {
            var t = Times(Times(r, new Rotation(v.X, v.Y, v.Z, 0)), Inverse(r));
            return new Vec3(t.X, t.Y, t.Z);
        }

        internal static Rotation Times(Rotation a, Rotation b) => new Rotation(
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
