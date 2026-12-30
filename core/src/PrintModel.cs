using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Vistara.Core
{
    public enum PrintFormat { ThreeMf, Stl }

    /// How a home, a scan or a piece of furniture is turned into a 3D printable file.
    public sealed record PrintOptions
    {
        public PrintFormat Format { get; init; } = PrintFormat.ThreeMf;
        /// Scale denominator, e.g. 50 for 1:50. 0 fits the longest side into FitMillimetres.
        public double Scale { get; init; }
        /// Longest side in millimetres when Scale is 0. Fits entry-level printers by default.
        public double FitMillimetres { get; init; } = 180;
        public bool IncludeFurniture { get; init; } = true;
        /// Off by default so the inside of the rooms stays visible and needs no supports.
        public bool IncludeCeiling { get; init; }
        /// One storey by index, or null for all storeys.
        public int? Storey { get; init; }
        /// Export one piece of furniture on its own.
        public string? FurnitureId { get; init; }
        /// Minimum wall thickness at print scale in mm (4 perimeters on a 0.4 mm nozzle).
        public double MinWallMillimetres { get; init; } = 1.6;
        /// Minimum floor slab thickness at print scale in mm so the print sits flat and sturdy.
        public double MinFloorMillimetres { get; init; } = 2.0;
    }

    /// One named solid in slicer coordinates: right-handed, Z up, millimetres, resting on Z = 0.
    public sealed class PrintPart
    {
        public PrintPart(string name, float[] positions, int[] triangles) =>
            (Name, Positions, Triangles) = (name, positions, triangles);

        public string Name { get; }
        public float[] Positions { get; }
        public int[] Triangles { get; }
    }

    /// Ready-to-write 3D printable model with its resolved scale and dimensions in millimetres.
    public sealed class PrintBuild
    {
        public PrintBuild(IReadOnlyList<PrintPart> parts, double scale, double widthMm, double depthMm, double heightMm)
        {
            Parts = parts;
            Scale = scale;
            WidthMm = widthMm;
            DepthMm = depthMm;
            HeightMm = heightMm;
            Triangles = parts.Sum(p => p.Triangles.Length / 3);
        }

        public IReadOnlyList<PrintPart> Parts { get; }
        public double Scale { get; }
        public double WidthMm { get; }
        public double DepthMm { get; }
        public double HeightMm { get; }
        public int Triangles { get; }
        public bool IsEmpty => Triangles == 0;

        public void Write(Stream stream, PrintFormat format)
        {
            if (IsEmpty)
                throw new InvalidOperationException("Nothing to print.");
            if (format == PrintFormat.ThreeMf)
                WriteThreeMf(stream);
            else
                WriteStl(stream);
        }

        public byte[] ToBytes(PrintFormat format)
        {
            using var memory = new MemoryStream();
            Write(memory, format);
            return memory.ToArray();
        }

        /// Writes atomically through a temporary file so a failed write leaves no half file.
        public void Save(string path, PrintFormat format)
        {
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder))
                Directory.CreateDirectory(folder);
            var temporary = path + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    Write(stream, format);
                    stream.Flush(true);
                }
                if (File.Exists(path))
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
            }
            catch
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
                throw;
            }
        }

        void WriteStl(Stream stream)
        {
            var header = new byte[80];
            var title = Encoding.ASCII.GetBytes("Vistara 3D print (mm)");
            Array.Copy(title, header, title.Length);
            stream.Write(header, 0, header.Length);

            using var writer = new BinaryWriter(stream, Encoding.ASCII, true);
            writer.Write((uint)Triangles);
            foreach (var part in Parts)
            {
                var p = part.Positions;
                var t = part.Triangles;
                for (var i = 0; i < t.Length; i += 3)
                {
                    var (ia, ib, ic) = (t[i] * 3, t[i + 1] * 3, t[i + 2] * 3);
                    var a = new Vector3(p[ia], p[ia + 1], p[ia + 2]);
                    var b = new Vector3(p[ib], p[ib + 1], p[ib + 2]);
                    var c = new Vector3(p[ic], p[ic + 1], p[ic + 2]);
                    var n = Surface.Unit(Vector3.Cross(b - a, c - a));
                    writer.Write(n.X);
                    writer.Write(n.Y);
                    writer.Write(n.Z);
                    writer.Write(a.X);
                    writer.Write(a.Y);
                    writer.Write(a.Z);
                    writer.Write(b.X);
                    writer.Write(b.Y);
                    writer.Write(b.Z);
                    writer.Write(c.X);
                    writer.Write(c.Y);
                    writer.Write(c.Z);
                    writer.Write((ushort)0);
                }
            }
        }

        void WriteThreeMf(Stream stream)
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create, true);
            WriteEntry(archive, "[Content_Types].xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">\n" +
                "  <Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\" />\n" +
                "  <Default Extension=\"model\" ContentType=\"application/vnd.ms-package.3dmanufacturing-3dmodel+xml\" />\n" +
                "</Types>\n");
            WriteEntry(archive, "_rels/.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">\n" +
                "  <Relationship Target=\"/3D/3dmodel.model\" Id=\"rel0\" Type=\"http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel\" />\n" +
                "</Relationships>\n");

            var entry = archive.CreateEntry("3D/3dmodel.model", CompressionLevel.Optimal);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
            writer.Write("<model unit=\"millimeter\" xml:lang=\"en-US\" xmlns=\"http://schemas.microsoft.com/3dmanufacturing/core/2015/02\">\n");
            writer.Write("  <metadata name=\"Application\">Vistara</metadata>\n");
            writer.Write("  <resources>\n");
            var ids = new List<int>();
            var inv = CultureInfo.InvariantCulture;
            for (var i = 0; i < Parts.Count; i++)
            {
                var part = Parts[i];
                if (part.Triangles.Length == 0)
                    continue;
                var id = i + 1;
                ids.Add(id);
                writer.Write($"    <object id=\"{id}\" name=\"{EscapeXml(part.Name)}\" type=\"model\">\n");
                writer.Write("      <mesh>\n");
                writer.Write("        <vertices>\n");
                var p = part.Positions;
                for (var v = 0; v < p.Length; v += 3)
                    writer.Write(string.Format(inv, "          <vertex x=\"{0:0.####}\" y=\"{1:0.####}\" z=\"{2:0.####}\" />\n", p[v], p[v + 1], p[v + 2]));
                writer.Write("        </vertices>\n");
                writer.Write("        <triangles>\n");
                var t = part.Triangles;
                for (var f = 0; f < t.Length; f += 3)
                    writer.Write(string.Format(inv, "          <triangle v1=\"{0}\" v2=\"{1}\" v3=\"{2}\" />\n", t[f], t[f + 1], t[f + 2]));
                writer.Write("        </triangles>\n");
                writer.Write("      </mesh>\n");
                writer.Write("    </object>\n");
            }
            writer.Write("  </resources>\n");
            writer.Write("  <build>\n");
            foreach (var id in ids)
                writer.Write($"    <item objectid=\"{id}\" />\n");
            writer.Write("  </build>\n");
            writer.Write("</model>\n");
        }

        static void WriteEntry(ZipArchive archive, string name, string content)
        {
            var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(content);
        }

        static string EscapeXml(string value) =>
            value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&apos;");
    }

    /// Turns a Vistara project, room, piece of furniture or raw LiDAR scan into a watertight 3D printable model (STL / 3MF).
    public static class PrintModel
    {
        const double RealWall = 0.15;
        const double RealFloor = 0.15;
        const byte CeilingClass = 3;

        public static string Extension(PrintFormat format) => format == PrintFormat.ThreeMf ? ".3mf" : ".stl";

        public static string MimeType(PrintFormat format) => format == PrintFormat.ThreeMf ? "model/3mf" : "model/stl";

        public static string SafeFileName(string? name, PrintFormat format)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var raw = string.IsNullOrWhiteSpace(name) ? "vistara" : name.Trim();
            var builder = new StringBuilder(raw.Length);
            foreach (var ch in raw)
            {
                if (ch == '/' || ch == '\\' || Array.IndexOf(invalid, ch) >= 0)
                    builder.Append('-');
                else if (char.IsWhiteSpace(ch))
                    builder.Append('-');
                else
                    builder.Append(ch);
            }
            var clean = builder.ToString().Trim('-', '.');
            if (clean.Length == 0)
                clean = "vistara";
            if (clean.Length > 64)
                clean = clean.Substring(0, 64).TrimEnd('-', '.');
            return clean + Extension(format);
        }

        /// Builds a printable model from a project (whole home, one storey, or a single piece of furniture).
        public static PrintBuild Build(Project project, string? assetsFolder, PrintOptions? options = null)
        {
            var opt = options ?? new PrintOptions();
            if (opt.FurnitureId != null)
            {
                var piece = project.Furniture.FirstOrDefault(f => f.Id == opt.FurnitureId);
                if (piece == null)
                    return Empty(opt);
                var raw = new List<(string Name, Solid Solid)>();
                var solid = BuildFurniture(piece, assetsFolder, true);
                if (!solid.Empty)
                    raw.Add((LabelOf(piece), solid));
                return Finalize(raw, opt, 0);
            }

            var scope = opt.Storey is { } storey ? Storeys.Only(project, s => s == storey) : project;
            var rooms = scope.Rooms;
            var pieces = opt.IncludeFurniture
                ? scope.Furniture.Where(f => f.Source != FurnitureSource.Outside).ToArray()
                : Array.Empty<Furniture>();
            if (rooms.Count == 0 && pieces.Length == 0)
                return Empty(opt);

            var scale = ResolveScale(RawBounds(rooms, pieces), opt, rooms.Count > 0 ? opt.MinWallMillimetres * 2 : 0);
            var mmPerMetre = 1000.0 / scale;
            var wallThick = Math.Max(RealWall, Math.Max(0.4, opt.MinWallMillimetres) / mmPerMetre);
            var floorThick = Math.Max(RealFloor, Math.Max(0.4, opt.MinFloorMillimetres) / mmPerMetre);
            var lowestLevel = rooms.Count > 0 ? rooms.Min(r => r.Level) : 0;

            var parts = new List<(string Name, Solid Solid)>();
            for (var i = 0; i < rooms.Count; i++)
            {
                var room = rooms[i];
                var floorHoles = opt.Storey == null && room.Level > lowestLevel + 0.1
                    ? Stairs.Holes(project, room, false)
                    : Array.Empty<Stairs.Hole>();
                var ceilingHoles = opt.IncludeCeiling
                    ? Stairs.Holes(project, room, true)
                    : Array.Empty<Stairs.Hole>();
                var solid = BuildRoom(room, wallThick, floorThick, opt.IncludeCeiling, floorHoles, ceilingHoles);
                if (!solid.Empty)
                    parts.Add((string.IsNullOrWhiteSpace(room.Name) ? $"Room {i + 1}" : room.Name, solid));
            }
            foreach (var piece in pieces)
            {
                var solid = BuildFurniture(piece, assetsFolder, false);
                if (!solid.Empty)
                    parts.Add((LabelOf(piece), solid));
            }
            return Finalize(parts, opt, scale);
        }

        /// Builds a printable model directly from a scan without needing a Studio project.
        public static PrintBuild BuildScan(Scan scan, Mesh? surface, PrintOptions? options = null, bool useSurface = false)
        {
            var opt = options ?? new PrintOptions();
            if (!useSurface && scan.Rooms.Count > 0)
            {
                var project = new Project
                {
                    Name = scan.Id,
                    Rooms = scan.Rooms,
                    Furniture = scan.Furniture.Select(f => new Furniture
                    {
                        Id = f.Id,
                        Name = f.Category,
                        Category = f.Category,
                        Source = FurnitureSource.Scanned,
                        Position = f.Position,
                        Rotation = f.Rotation,
                        Size = f.Size,
                        OriginalSize = f.Size,
                    }).ToArray(),
                };
                return Build(project, null, opt);
            }
            if (surface == null || surface.Triangles.Length == 0)
                return Empty(opt);

            var filtered = FilterSurface(surface, opt.IncludeCeiling);
            if (filtered.Triangles.Length == 0)
                return Empty(opt);

            var bounds = MeshBounds(filtered);
            var scale = ResolveScale(bounds, opt, opt.MinWallMillimetres * 2);
            var mmPerMetre = 1000.0 / scale;
            var thickness = Math.Max(0.02, Math.Max(0.4, opt.MinWallMillimetres) / mmPerMetre);
            var solid = ThickenSurface(filtered, (float)thickness);
            return Finalize(new List<(string, Solid)> { ("Scan", solid) }, opt, scale);
        }

        static PrintBuild Empty(PrintOptions opt) => new PrintBuild(Array.Empty<PrintPart>(), opt.Scale > 0 ? opt.Scale : 1, 0, 0, 0);

        static string LabelOf(Furniture piece) =>
            !string.IsNullOrWhiteSpace(piece.Name) ? piece.Name : !string.IsNullOrWhiteSpace(piece.Category) ? piece.Category : "Furniture";

        // Room solid builder

        static Solid BuildRoom(Room room, double wallThick, double floorThick, bool includeCeiling, IReadOnlyList<Stairs.Hole> floorHoles, IReadOnlyList<Stairs.Hole> ceilingHoles)
        {
            var solid = new Solid();
            if (room.Floor.Count >= 3)
            {
                AddSlab(solid, room.Floor, room.Level - floorThick, room.Level, floorHoles);
                if (includeCeiling)
                    AddSlab(solid, room.Floor, room.Level + room.Height, room.Level + room.Height + floorThick, ceilingHoles);
            }

            var wallFrames = new List<(Vec2 Start, Vec2 End, Vec2 Along, Vec2 Outward, double Length)>();
            foreach (var wall in room.Walls)
            {
                var dx = wall.End.X - wall.Start.X;
                var dz = wall.End.Y - wall.Start.Y;
                var length = Math.Sqrt(dx * dx + dz * dz);
                if (length < 1e-4)
                    continue;
                var along = new Vec2(dx / length, dz / length);
                var normal = new Vec2(-along.Y, along.X);
                var mid = new Vec2((wall.Start.X + wall.End.X) / 2, (wall.Start.Y + wall.End.Y) / 2);
                var probe = new Vec2(mid.X + normal.X * 0.05, mid.Y + normal.Y * 0.05);
                var outward = Tracing.Contains(room, probe) ? new Vec2(-normal.X, -normal.Y) : normal;
                wallFrames.Add((wall.Start, wall.End, along, outward, length));

                // Continuous threshold under the whole wall so outer walls sit flat on the print bed.
                AddWallBox(solid, wall.Start, along, outward, 0, length, room.Level - floorThick, room.Level, wallThick);

                var holes = WallHoles(wall, length, room.Height);
                foreach (var (left, bottom, right, top) in Around(holes, 0, length, 0, room.Height))
                    AddWallBox(solid, wall.Start, along, outward, left, right, room.Level + bottom, room.Level + top, wallThick);
            }

            // Fill convex exterior corners where two adjacent walls meet so the outer corner is seamless.
            for (var i = 0; i < wallFrames.Count; i++)
            {
                var first = wallFrames[i];
                for (var j = 0; j < wallFrames.Count; j++)
                {
                    if (i == j)
                        continue;
                    var next = wallFrames[j];
                    if (Tracing.Distance(first.End, next.Start) > 0.02)
                        continue;
                    // Convex outside corner when first wall's direction points toward next wall's outward side.
                    if (first.Along.X * next.Outward.X + first.Along.Y * next.Outward.Y <= 0.05)
                        continue;
                    var c = first.End;
                    var p1 = new Vec2(c.X + first.Outward.X * wallThick, c.Y + first.Outward.Y * wallThick);
                    var p2 = new Vec2(c.X + (first.Outward.X + next.Outward.X) * wallThick, c.Y + (first.Outward.Y + next.Outward.Y) * wallThick);
                    var p3 = new Vec2(c.X + next.Outward.X * wallThick, c.Y + next.Outward.Y * wallThick);
                    AddPrism(solid, new[] { c, p1, p2, p3 }, room.Level - floorThick, room.Level + room.Height);
                }
            }
            return solid;
        }

        static void AddWallBox(Solid solid, Vec2 start, Vec2 along, Vec2 outward, double left, double right, double low, double high, double thick)
        {
            if (right - left < 1e-4 || high - low < 1e-4 || thick < 1e-4)
                return;
            var a = new Vec2(start.X + along.X * left, start.Y + along.Y * left);
            var b = new Vec2(start.X + along.X * right, start.Y + along.Y * right);
            var c = new Vec2(b.X + outward.X * thick, b.Y + outward.Y * thick);
            var d = new Vec2(a.X + outward.X * thick, a.Y + outward.Y * thick);
            AddPrism(solid, new[] { a, b, c, d }, low, high);
        }

        static void AddSlab(Solid solid, IReadOnlyList<Vec2> floor, double low, double high, IReadOnlyList<Stairs.Hole> holes)
        {
            if (holes.Count == 0)
            {
                AddPrism(solid, floor, low, high);
                return;
            }
            foreach (var (ia, ib, ic) in Triangulate(floor))
            {
                IEnumerable<Vec2[]> parts = new[] { new[] { floor[ia], floor[ib], floor[ic] } };
                foreach (var hole in holes)
                    parts = parts.SelectMany(p => Stairs.Cut(p, hole.Outline)).ToArray();
                foreach (var part in parts)
                    if (part.Length >= 3 && Tracing.Area(part) > 1e-6)
                        AddPrism(solid, part, low, high);
            }
        }

        /// Watertight upright prism over a 2D (x, z) polygon from y = low to y = high.
        static void AddPrism(Solid solid, IReadOnlyList<Vec2> polygon, double low, double high)
        {
            if (polygon.Count < 3 || high - low < 1e-5)
                return;
            var corners = polygon.ToArray();
            // Signed area < 0 means counter-clockwise viewed from +Y in right-handed Y-up (x right, z down).
            var area2 = SignedArea2(corners);
            if (Math.Abs(area2) < 1e-8)
                return;
            if (area2 > 0)
                Array.Reverse(corners);

            var tris = Triangulate(corners);
            var (yLow, yHigh) = ((float)low, (float)high);
            foreach (var (a, b, c) in tris)
            {
                var (pa, pb, pc) = (corners[a], corners[b], corners[c]);
                // Top (+Y normal)
                solid.AddTriangle(new Vector3((float)pa.X, yHigh, (float)pa.Y), new Vector3((float)pb.X, yHigh, (float)pb.Y), new Vector3((float)pc.X, yHigh, (float)pc.Y));
                // Bottom (-Y normal)
                solid.AddTriangle(new Vector3((float)pa.X, yLow, (float)pa.Y), new Vector3((float)pc.X, yLow, (float)pc.Y), new Vector3((float)pb.X, yLow, (float)pb.Y));
            }
            for (var i = 0; i < corners.Length; i++)
            {
                var a = corners[i];
                var b = corners[(i + 1) % corners.Length];
                var aLow = new Vector3((float)a.X, yLow, (float)a.Y);
                var bLow = new Vector3((float)b.X, yLow, (float)b.Y);
                var bHigh = new Vector3((float)b.X, yHigh, (float)b.Y);
                var aHigh = new Vector3((float)a.X, yHigh, (float)a.Y);
                // Outward normal for CCW polygon viewed from +Y: (bLow - aLow) x (aHigh - aLow) points outward.
                solid.AddTriangle(aLow, bLow, bHigh);
                solid.AddTriangle(aLow, bHigh, aHigh);
            }
        }

        static (double Left, double Low, double Right, double High)[] WallHoles(Wall wall, double length, double height) =>
            wall.Openings
                .Select(o => (Left: Math.Max(0, o.Offset), Low: Math.Max(0, o.Sill), Right: Math.Min(length, o.Offset + o.Width), High: Math.Min(height, o.Sill + o.Height)))
                .Where(h => h.Right - h.Left > 1e-4 && h.High - h.Low > 1e-4)
                .ToArray();

        static IEnumerable<(double Left, double Low, double Right, double High)> Around((double Left, double Low, double Right, double High)[] holes, double start, double end, double low, double high)
        {
            var cuts = holes.SelectMany(h => new[] { h.Left, h.Right }).Concat(new[] { start, end }).Distinct().OrderBy(x => x).ToArray();
            for (var i = 0; i + 1 < cuts.Length; i++)
            {
                var (left, right, from) = (cuts[i], cuts[i + 1], low);
                foreach (var hole in holes.Where(h => h.Left < right - 1e-5 && h.Right > left + 1e-5).OrderBy(h => h.Low))
                {
                    if (hole.Low > from + 1e-5)
                        yield return (left, from, right, hole.Low);
                    from = Math.Max(from, hole.High);
                }
                if (from < high - 1e-5)
                    yield return (left, from, right, high);
            }
        }

        static double SignedArea2(IReadOnlyList<Vec2> corners)
        {
            var sum = 0.0;
            for (var i = 0; i < corners.Count; i++)
            {
                var a = corners[i];
                var b = corners[(i + 1) % corners.Count];
                sum += a.X * b.Y - b.X * a.Y;
            }
            return sum;
        }

        /// Ear clipping for a simple 2D polygon oriented with negative signed area (CCW from +Y).
        static List<(int, int, int)> Triangulate(IReadOnlyList<Vec2> corners)
        {
            var result = new List<(int, int, int)>();
            var left = Enumerable.Range(0, corners.Count).ToList();
            if (SignedArea2(corners) > 0)
                left.Reverse();
            // For negative signed area, convex ear (a, b, c) has 2D cross (b-a)x(c-a) < 0.
            static double Cross(Vec2 a, Vec2 b, Vec2 c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            while (left.Count > 3)
            {
                var ear = -1;
                for (var i = 0; i < left.Count; i++)
                {
                    var a = left[(i + left.Count - 1) % left.Count];
                    var b = left[i];
                    var c = left[(i + 1) % left.Count];
                    if (Cross(corners[a], corners[b], corners[c]) >= -1e-9)
                        continue;
                    var clear = true;
                    for (var k = 0; k < left.Count; k++)
                    {
                        var p = left[k];
                        if (p == a || p == b || p == c)
                            continue;
                        if (Cross(corners[a], corners[b], corners[p]) <= 1e-9
                            && Cross(corners[b], corners[c], corners[p]) <= 1e-9
                            && Cross(corners[c], corners[a], corners[p]) <= 1e-9)
                        {
                            clear = false;
                            break;
                        }
                    }
                    if (clear)
                    {
                        ear = i;
                        break;
                    }
                }
                if (ear < 0)
                    ear = 0;
                result.Add((left[(ear + left.Count - 1) % left.Count], left[ear], left[(ear + 1) % left.Count]));
                left.RemoveAt(ear);
            }
            if (left.Count == 3)
                result.Add((left[0], left[1], left[2]));
            return result;
        }

        // Furniture builder

        static Solid BuildFurniture(Furniture piece, string? assetsFolder, bool standalone)
        {
            var solid = new Solid();
            var rotation = standalone
                ? Quaternion.Identity
                : Quaternion.Normalize(new Quaternion((float)piece.Rotation.X, (float)piece.Rotation.Y, (float)piece.Rotation.Z, (float)piece.Rotation.W));
            var center = standalone
                ? Vector3.Zero
                : new Vector3((float)piece.Position.X, (float)piece.Position.Y, (float)piece.Position.Z);

            if (piece.Stairs is { } shape)
            {
                var bottom = -piece.Size.Y / 2;
                foreach (var tile in Stairs.Tiles(shape, piece.Size))
                {
                    var top = bottom + tile.Top;
                    // Solid step column down to the bottom of the stairs so it prints cleanly with no supports.
                    AddOrientedBox(solid,
                        new Vector3((float)((tile.Left + tile.Right) / 2), (float)((bottom + top) / 2), (float)((tile.Back + tile.Front) / 2)),
                        new Vector3((float)(tile.Right - tile.Left), (float)(top - bottom), (float)(tile.Front - tile.Back)),
                        rotation, center);
                }
                return solid;
            }

            if (piece.Model != null && assetsFolder != null && Rules.IsAsset(piece.Model))
            {
                var file = Path.Combine(assetsFolder, piece.Model);
                if (File.Exists(file))
                {
                    try
                    {
                        var model = new ModelFile(File.ReadAllBytes(file));
                        if (model.DracoMeshes.Count == 0)
                        {
                            var (positions, triangles) = model.Read().Geometry;
                            if (positions.Length > 0 && triangles.Length >= 3)
                            {
                                var low = new Vector3(float.MaxValue);
                                var high = new Vector3(float.MinValue);
                                foreach (var p in positions)
                                    (low, high) = (Vector3.Min(low, p), Vector3.Max(high, p));
                                var mid = (low + high) / 2;
                                var span = high - low;
                                var scale = new Vector3(
                                    span.X > 1e-6f ? (float)piece.Size.X / span.X : 1f,
                                    span.Y > 1e-6f ? (float)piece.Size.Y / span.Y : 1f,
                                    span.Z > 1e-6f ? (float)piece.Size.Z / span.Z : 1f);
                                var mapped = new Vector3[positions.Length];
                                for (var i = 0; i < positions.Length; i++)
                                    mapped[i] = Vector3.Transform((positions[i] - mid) * scale, rotation) + center;
                                for (var i = 0; i < triangles.Length; i += 3)
                                    solid.AddTriangle(mapped[triangles[i]], mapped[triangles[i + 1]], mapped[triangles[i + 2]]);
                                return solid;
                            }
                        }
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException)
                    {
                        // Fall back to the bounding box below if the asset cannot be read.
                    }
                }
            }

            AddOrientedBox(solid, Vector3.Zero, new Vector3((float)piece.Size.X, (float)piece.Size.Y, (float)piece.Size.Z), rotation, center);
            return solid;
        }

        static void AddOrientedBox(Solid solid, Vector3 localCenter, Vector3 size, Quaternion rotation, Vector3 worldOrigin)
        {
            var half = size / 2;
            if (half.X <= 1e-5f || half.Y <= 1e-5f || half.Z <= 1e-5f)
                return;
            Vector3 At(float sx, float sy, float sz) =>
                Vector3.Transform(localCenter + new Vector3(sx * half.X, sy * half.Y, sz * half.Z), rotation) + worldOrigin;
            var p000 = At(-1, -1, -1);
            var p100 = At(1, -1, -1);
            var p110 = At(1, 1, -1);
            var p010 = At(-1, 1, -1);
            var p001 = At(-1, -1, 1);
            var p101 = At(1, -1, 1);
            var p111 = At(1, 1, 1);
            var p011 = At(-1, 1, 1);
            // All 6 faces wound counter-clockwise when viewed from outside.
            solid.AddQuad(p001, p101, p111, p011); // +Z
            solid.AddQuad(p100, p000, p010, p110); // -Z
            solid.AddQuad(p101, p100, p110, p111); // +X
            solid.AddQuad(p000, p001, p011, p010); // -X
            solid.AddQuad(p011, p111, p110, p010); // +Y
            solid.AddQuad(p000, p100, p101, p001); // -Y
        }

        // Raw scan surface solidification

        static Mesh FilterSurface(Mesh mesh, bool includeCeiling)
        {
            var positions = mesh.Positions;
            var triangles = mesh.Triangles;
            var classes = mesh.Classes;
            var kept = new List<int>(triangles.Length);
            for (var i = 0; i < triangles.Length; i += 3)
            {
                if (!includeCeiling && classes != null && i / 3 < classes.Length && classes[i / 3] == CeilingClass)
                    continue;
                var (ia, ib, ic) = (triangles[i], triangles[i + 1], triangles[i + 2]);
                if (ia == ib || ib == ic || ic == ia)
                    continue;
                var a = new Vector3(positions[ia * 3], positions[ia * 3 + 1], positions[ia * 3 + 2]);
                var b = new Vector3(positions[ib * 3], positions[ib * 3 + 1], positions[ib * 3 + 2]);
                var c = new Vector3(positions[ic * 3], positions[ic * 3 + 1], positions[ic * 3 + 2]);
                if (Vector3.Cross(b - a, c - a).LengthSquared() < 1e-12f)
                    continue;
                kept.Add(ia);
                kept.Add(ib);
                kept.Add(ic);
            }
            return new Mesh(positions, kept.ToArray());
        }

        static Solid ThickenSurface(Mesh mesh, float thickness)
        {
            var surface = Surface.Weld(mesh);
            var corners = surface.Corners;
            var vertices = surface.Vertices;
            var twins = surface.Twins;

            // If every edge has a twin, the surface is already closed.
            var hasBoundary = false;
            for (var h = 0; h < twins.Length; h++)
                if (twins[h] < 0)
                {
                    hasBoundary = true;
                    break;
                }

            var solid = new Solid();
            if (!hasBoundary)
            {
                for (var i = 0; i < corners.Length; i += 3)
                    solid.AddTriangle(vertices[corners[i]], vertices[corners[i + 1]], vertices[corners[i + 2]]);
                return solid;
            }

            var vertexNormals = new Vector3[vertices.Length];
            for (var t = 0; t < surface.Count; t++)
            {
                var weighted = surface.Normals[t] * surface.Areas[t];
                for (var k = 0; k < 3; k++)
                    vertexNormals[corners[t * 3 + k]] += weighted;
            }
            var back = new Vector3[vertices.Length];
            for (var v = 0; v < vertices.Length; v++)
            {
                var n = Surface.Unit(vertexNormals[v]);
                if (n == Vector3.Zero)
                    n = Vector3.UnitY;
                back[v] = vertices[v] - n * thickness;
            }

            for (var i = 0; i < corners.Length; i += 3)
            {
                var (a, b, c) = (corners[i], corners[i + 1], corners[i + 2]);
                // Front face keeps original winding; back face reverses winding.
                solid.AddTriangle(vertices[a], vertices[b], vertices[c]);
                solid.AddTriangle(back[a], back[c], back[b]);
            }
            // Stitch every open boundary edge with an outward-facing quad.
            for (var h = 0; h < twins.Length; h++)
            {
                if (twins[h] >= 0)
                    continue;
                var u = corners[h];
                var v = corners[Surface.Next(h)];
                solid.AddTriangle(vertices[u], back[u], back[v]);
                solid.AddTriangle(vertices[u], back[v], vertices[v]);
            }
            return solid;
        }

        // Bounds, scaling and coordinate conversion (Vistara Y-up metres -> Slicer Z-up mm)

        static (Vector3 Low, Vector3 High) RawBounds(IReadOnlyList<Room> rooms, IReadOnlyList<Furniture> furniture)
        {
            var low = new Vector3(float.MaxValue);
            var high = new Vector3(float.MinValue);
            foreach (var room in rooms)
                foreach (var c in room.Floor)
                {
                    low = Vector3.Min(low, new Vector3((float)c.X, (float)room.Level, (float)c.Y));
                    high = Vector3.Max(high, new Vector3((float)c.X, (float)(room.Level + room.Height), (float)c.Y));
                }
            foreach (var piece in furniture)
            {
                var radius = (float)(Math.Sqrt(piece.Size.X * piece.Size.X + piece.Size.Y * piece.Size.Y + piece.Size.Z * piece.Size.Z) / 2);
                var p = new Vector3((float)piece.Position.X, (float)piece.Position.Y, (float)piece.Position.Z);
                low = Vector3.Min(low, p - new Vector3(radius));
                high = Vector3.Max(high, p + new Vector3(radius));
            }
            return (low, high);
        }

        static (Vector3 Low, Vector3 High) MeshBounds(Mesh mesh)
        {
            var low = new Vector3(float.MaxValue);
            var high = new Vector3(float.MinValue);
            var p = mesh.Positions;
            for (var i = 0; i < mesh.Triangles.Length; i++)
            {
                var v = mesh.Triangles[i] * 3;
                var point = new Vector3(p[v], p[v + 1], p[v + 2]);
                low = Vector3.Min(low, point);
                high = Vector3.Max(high, point);
            }
            return (low, high);
        }

        static double ResolveScale((Vector3 Low, Vector3 High) bounds, PrintOptions opt, double marginMm)
        {
            if (opt.Scale > 0)
                return opt.Scale;
            var span = bounds.High - bounds.Low;
            var longest = Math.Max(span.X, Math.Max(span.Y, span.Z));
            if (!(longest > 1e-6))
                return 1;
            var targetMm = Math.Max(10.0, opt.FitMillimetres - marginMm);
            return Math.Max(1.0, Math.Ceiling(longest * 1000.0 / targetMm));
        }

        static PrintBuild Finalize(List<(string Name, Solid Solid)> raw, PrintOptions opt, double resolvedScale)
        {
            if (raw.Count == 0 || raw.All(r => r.Solid.Empty))
                return Empty(opt);

            var low = new Vector3(float.MaxValue);
            var high = new Vector3(float.MinValue);
            foreach (var (_, solid) in raw)
                foreach (var p in solid.Vertices)
                {
                    low = Vector3.Min(low, p);
                    high = Vector3.Max(high, p);
                }

            var scale = resolvedScale > 0 ? resolvedScale : ResolveScale((low, high), opt, 0);
            var mmPerMetre = (float)(1000.0 / scale);

            // Transform to slicer Z-up mm: (x, y, z) -> (x, -z, y) * mmPerMetre.
            // Determinant is +1, preserving right-handedness and outward triangle winding.
            var minSlicer = new Vector3(float.MaxValue);
            var maxSlicer = new Vector3(float.MinValue);
            foreach (var (_, solid) in raw)
                foreach (var p in solid.Vertices)
                {
                    var s = ToSlicer(p, mmPerMetre);
                    minSlicer = Vector3.Min(minSlicer, s);
                    maxSlicer = Vector3.Max(maxSlicer, s);
                }

            var shift = new Vector3((minSlicer.X + maxSlicer.X) / 2, (minSlicer.Y + maxSlicer.Y) / 2, minSlicer.Z);
            var parts = new List<PrintPart>(raw.Count);
            foreach (var (name, solid) in raw)
            {
                if (solid.Empty)
                    continue;
                var positions = new float[solid.Vertices.Count * 3];
                for (var i = 0; i < solid.Vertices.Count; i++)
                {
                    var s = ToSlicer(solid.Vertices[i], mmPerMetre) - shift;
                    positions[i * 3] = s.X;
                    positions[i * 3 + 1] = s.Y;
                    positions[i * 3 + 2] = s.Z;
                }
                parts.Add(new PrintPart(name, positions, solid.Triangles.ToArray()));
            }
            var size = maxSlicer - minSlicer;
            return new PrintBuild(parts, scale, size.X, size.Y, size.Z);
        }

        static Vector3 ToSlicer(Vector3 p, float mmPerMetre) => new Vector3(p.X * mmPerMetre, -p.Z * mmPerMetre, p.Y * mmPerMetre);

        sealed class Solid
        {
            public readonly List<Vector3> Vertices = new List<Vector3>();
            public readonly List<int> Triangles = new List<int>();
            readonly Dictionary<(int, int, int), int> index = new Dictionary<(int, int, int), int>();

            public bool Empty => Triangles.Count == 0;

            int Vertex(Vector3 p)
            {
                // Quantise to 0.01 mm in metres (1e-5 m) so shared corners weld cleanly without merging distinct geometry.
                var key = ((int)Math.Round(p.X * 100000), (int)Math.Round(p.Y * 100000), (int)Math.Round(p.Z * 100000));
                if (!index.TryGetValue(key, out var at))
                {
                    at = Vertices.Count;
                    Vertices.Add(p);
                    index[key] = at;
                }
                return at;
            }

            public void AddTriangle(Vector3 a, Vector3 b, Vector3 c)
            {
                if (Vector3.Cross(b - a, c - a).LengthSquared() < 1e-14f)
                    return;
                var (ia, ib, ic) = (Vertex(a), Vertex(b), Vertex(c));
                if (ia == ib || ib == ic || ic == ia)
                    return;
                Triangles.Add(ia);
                Triangles.Add(ib);
                Triangles.Add(ic);
            }

            public void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
            {
                AddTriangle(a, b, c);
                AddTriangle(a, c, d);
            }
        }
    }
}
