using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Vistara.Core
{
    /// What must hold in every file and after every edit, wherever it came from.
    public static class Rules
    {
        // The file name is the hash of its content. This also keeps a received project from naming a path outside its folder.
        static readonly Regex Asset = new Regex(@"^[0-9a-f]{64}\.(glb|png|jpg)\z");
        static readonly Regex Color = new Regex(@"^#[0-9a-f]{6}\z");
        static readonly Regex Id = new Regex(@"^[0-9a-z-]{1,64}\z");
        static readonly Regex Photo = new Regex(@"^photos/[0-9a-z-]{1,64}\.jpg\z");
        static readonly Regex Depth = new Regex(@"^depth/[0-9a-z-]{1,64}\.png\z");

        public const int LongestNote = 1000;

        public static bool IsAsset(string name) => Asset.IsMatch(name);
        public static bool IsId(string id) => Id.IsMatch(id);

        /// A file of a scan, relative to its folder.
        public static bool IsScanFile(string name) => name == "scan.json" || name == Scan.Mesh || Photo.IsMatch(name) || Depth.IsMatch(name);

        public static void Check(Project project)
        {
            CheckFormat(project.Format, Project.CurrentFormat);
            var ids = new HashSet<string>();
            foreach (var part in Parts(project))
                Require(IsId(part.Id) && ids.Add(part.Id), part, "id is missing, malformed or used twice");

            var materials = new HashSet<string>(project.Materials.Select(m => m.Id));
            var furniture = new HashSet<string>(project.Furniture.Select(f => f.Id));

            foreach (var room in project.Rooms)
            {
                CheckRoom(room);
                foreach (var material in room.Walls.Select(w => w.Material).Append(room.FloorMaterial).Append(room.CeilingMaterial))
                    Require(material == null || materials.Contains(material), room, "material does not exist");
            }
            foreach (var m in project.Materials)
            {
                Require(Color.IsMatch(m.Color), m, "colour is not #rrggbb");
                Require(m.Texture == null || IsAsset(m.Texture), m, "texture is not an asset");
                Require(m.Pattern == null || (m.Texture == null && m.TextureSize != null && Enum.IsDefined(typeof(Pattern), m.Pattern)), m, "pattern is unknown, has no size or is beside a texture");
                Require(m.TextureSize == null || Positive(m.TextureSize.Value.X, m.TextureSize.Value.Y), m, "texture size is not positive");
                Require(Between(m.Roughness, 0, 1) && Between(m.Metallic, 0, 1), m, "roughness or metallic is not between 0 and 1");
            }
            foreach (var f in project.Furniture)
            {
                CheckBox(f, f.Position, f.Rotation, f.Size);
                Require(Positive(f.OriginalSize.X, f.OriginalSize.Y, f.OriginalSize.Z), f, "original size is not positive");
                Require(f.Model == null || IsAsset(f.Model), f, "model is not an asset");
                Require(f.Photo == null || IsAsset(f.Photo), f, "photo is not an asset");
                Require(f.Stairs == null || (f.Model == null && f.Size.Y < 30 && Enum.IsDefined(typeof(StairsShape), f.Stairs)), f, "stairs are unknown, too high or have a model");
            }
            foreach (var l in project.Lights)
            {
                Require(Finite(l.Position.X, l.Position.Y, l.Position.Z) && Unit(l.Rotation), l, "position or rotation is not valid");
                Require(Finite(l.Lumen) && l.Lumen >= 0, l, "brightness is negative");
                Require(Between(l.Kelvin, 1000, 20000), l, "colour temperature is not between 1000 and 20000");
                Require(Between(l.Angle, 1, 179), l, "angle is not between 1 and 179");
                Require(l.Area == null || Positive(l.Area.Value.X, l.Area.Value.Y), l, "area is not positive");
                Require(l.Furniture == null || furniture.Contains(l.Furniture), l, "furniture does not exist");
            }
            foreach (var p in project.Plans)
            {
                Require(IsAsset(p.Image) && !p.Image.EndsWith(".glb"), p, "image is not a picture");
                Require(Finite(p.Corner.X, p.Corner.Y, p.Level) && Positive(p.Size.X, p.Size.Y), p, "place or size is not valid");
            }
            foreach (var n in project.Notes)
            {
                Require(Finite(n.Position.X, n.Position.Y, n.Position.Z), n, "position is not valid");
                Require(n.Text.Length <= LongestNote, n, "text is too long");
                Require(n.Furniture == null || IsId(n.Furniture), n, "furniture is not an id");
            }
            var day = project.Daylight;
            Require(DateTime.TryParseExact(day.Time, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _), day, "time is not yyyy-MM-ddTHH:mm");
            Require(Between(day.Latitude, -90, 90) && Between(day.Longitude, -180, 180), day, "place is not on earth");
            Require(Between(day.UtcOffset, -12, 14) && Between(day.North, -360, 360), day, "time zone or north is out of range");
        }

        public static void Check(Scan scan)
        {
            CheckFormat(scan.Format, Scan.CurrentFormat);
            Require(IsId(scan.Id), "scan", "id is missing or malformed");
            var ids = new HashSet<string>();
            foreach (var part in scan.Rooms.Cast<Part>().Concat(scan.Furniture))
                Require(IsId(part.Id) && ids.Add(part.Id), part, "id is missing, malformed or used twice");
            foreach (var room in scan.Rooms)
                CheckRoom(room);
            foreach (var f in scan.Furniture)
            {
                CheckBox(f, f.Position, f.Rotation, f.Size);
                Require(Between(f.Confidence, 0, 1), f, "confidence is not between 0 and 1");
            }
            var photos = new HashSet<string>();
            foreach (var photo in scan.Loose ?? Array.Empty<string>())
                Require(Photo.IsMatch(photo) && photos.Add(photo), "photo", "name is malformed or used twice");
            foreach (var f in scan.Frames)
            {
                Require(Photo.IsMatch(f.Photo) && photos.Add(f.Photo), "frame", "photo is malformed or used twice");
                Require(f.Depth == null || Depth.IsMatch(f.Depth), f.Photo, "depth is malformed");
                Require(Finite(f.Position.X, f.Position.Y, f.Position.Z) && Unit(f.Rotation), f.Photo, "position or rotation is not valid");
                Require(f.Width > 0 && f.Height > 0 && Positive(f.Focal.X, f.Focal.Y) && Finite(f.Center.X, f.Center.Y), f.Photo, "camera is not valid");
            }
        }

        internal static IEnumerable<Part> Parts(Project p) =>
            p.Rooms.Cast<Part>().Concat(p.Materials).Concat(p.Furniture).Concat(p.Lights).Concat(p.Plans).Concat(p.Notes).Append(p.Daylight);

        static void CheckFormat(int format, int current)
        {
            if (format > current)
                throw new NewerFormatException();
            Require(format == current, "format", "unknown");
        }

        static void CheckRoom(Room room)
        {
            Require(room.Floor.Count >= 3 && room.Floor.All(c => Finite(c.X, c.Y)), room, "floor needs 3 corners");
            Require(Finite(room.Level) && Positive(room.Height), room, "height is not positive");
            foreach (var wall in room.Walls)
            {
                var length = Math.Sqrt(Math.Pow(wall.End.X - wall.Start.X, 2) + Math.Pow(wall.End.Y - wall.Start.Y, 2));
                Require(Positive(length), room, "wall has no length");
                foreach (var o in wall.Openings)
                    Require(Positive(o.Width, o.Height) && Finite(o.Offset, o.Sill) && o.Offset >= -Slack && o.Sill >= -Slack
                        && o.Offset + o.Width <= length + Slack && o.Sill + o.Height <= room.Height + Slack, room, "opening is outside its wall");
            }
        }

        /// A scan measures a door a little higher than its wall now and then.
        const double Slack = 0.05;

        static void CheckBox(Part part, Vec3 position, Rotation rotation, Vec3 size)
        {
            Require(Finite(position.X, position.Y, position.Z) && Unit(rotation), part, "position or rotation is not valid");
            Require(Positive(size.X, size.Y, size.Z), part, "size is not positive");
        }

        static bool Finite(params double[] numbers) => numbers.All(n => !double.IsNaN(n) && !double.IsInfinity(n));
        static bool Positive(params double[] numbers) => Finite(numbers) && numbers.All(n => n > 0);
        static bool Between(double n, double low, double high) => n >= low && n <= high;
        static bool Unit(Rotation r) => Math.Abs(r.X * r.X + r.Y * r.Y + r.Z * r.Z + r.W * r.W - 1) < 0.001;

        /// The text is only made when it is needed: this runs for every part of a home in every picture while something moves.
        static void Require(bool holds, Part part, string problem)
        {
            if (!holds)
                Require(false, $"{part.GetType().Name} {part.Id}", problem);
        }

        static void Require(bool holds, string where, string problem)
        {
            if (!holds)
                throw new FormatException($"{where}: {problem}");
        }
    }

    /// The file was written by a newer version of the app.
    public sealed class NewerFormatException : Exception
    {
        public NewerFormatException() : base("Written by a newer version.") { }
    }
}
