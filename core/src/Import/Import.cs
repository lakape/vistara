using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Vistara.Core
{
    /// Turns a scan into rooms and furniture that can be edited at once.
    public static class Import
    {
        /// Photos and nothing else. The photo program has to make another scan from them first.
        public static bool IsOnlyPhotos(Scan scan) => scan.Loose != null || (!scan.HasMesh && scan.Rooms.Count == 0 && scan.Frames.Count > 0);

        /// A sensor measured the depth in the photos of a phone, so the surface can be built finer than the phone did.
        /// Rooms are found by phones only: where photos became the scan, there is nothing more to get.
        public static bool CanBeFiner(Scan scan) => scan.HasMesh && scan.Rooms.Count > 0 && scan.Frames.Any(f => f.Depth != null);

        /// Of each piece. A flat has dozens, and a headset draws them all.
        const int MostTriangles = 20_000;

        /// Writes the models to assets/ and returns everything as one step. The project does not change until the edit is applied.
        /// Rooms, materials and furniture get new ids, so a scan can be imported again next to the first result.
        /// Surface is a finer mesh.ply of the same scan, if there is one.
        public static Edit Run(ProjectFolder folder, string scanId, IProgress<double>? progress = null, CancellationToken cancel = default, string? surface = null)
        {
            var scan = folder.LoadScan(scanId);
            if (!scan.HasMesh)
                return Build(scan.Rooms, scan.Furniture.Select(Box).ToArray());

            var mesh = Ply.Read(surface ?? Path.Combine(folder.ScanFolder(scanId), Scan.Mesh));
            progress?.Report(0.1);
            var split = Splitter.Split(scan, mesh, new Within(progress, 0.1, 0.4), cancel);
            var coloring = scan.Frames.Count == 0 ? null
                : new Coloring(scan with { Rooms = split.Rooms }, folder.ScanFolder(scanId), mesh, new Within(progress, 0.4, 0.6), cancel);
            var furniture = new List<Furniture>();
            for (var i = 0; i < split.Pieces.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var found = i < scan.Furniture.Count ? scan.Furniture[i] : null;
                if (split.Pieces[i] is { } piece)
                {
                    furniture.Add(new Furniture
                    {
                        Id = Part.NewId(),
                        Category = found?.Category ?? "",
                        Source = FurnitureSource.Scanned,
                        Model = Model(folder, piece, coloring, cancel),
                        Position = piece.Position,
                        Rotation = piece.Rotation,
                        Size = piece.Size,
                        OriginalSize = piece.Size,
                    });
                }
                else if (found != null)
                    // The laser goes through glass, but the camera recognised it.
                    furniture.Add(Box(found));
                progress?.Report(0.6 + 0.2 * (i + 1) / split.Pieces.Count);
            }
            if (coloring == null)
                return Build(split.Rooms, furniture);
            var surfaces = coloring.Materials(split.Rooms, new Within(progress, 0.8, 1), cancel);
            foreach (var png in surfaces.Textures.Values)
                folder.AddAsset(new MemoryStream(png), "png");
            return Build(surfaces.Rooms, furniture, surfaces.Materials, coloring.Lights);
        }

        static string Model(ProjectFolder folder, Splitter.Piece piece, Coloring? coloring, CancellationToken cancel)
        {
            var light = Simplifier.Lighter(piece.Mesh, MostTriangles);
            var coloured = coloring?.Color(light, cancel: cancel);
            using var model = new MemoryStream();
            Glb.Write(model, Upright(coloured?.Mesh ?? light, piece), coloured?.Png);
            model.Position = 0;
            return folder.AddAsset(model, "glb");
        }

        /// The scans whose surface is there, the newest first.
        public static IReadOnlyList<string> Surfaces(ProjectFolder folder)
        {
            var scans = Path.Combine(folder.Path, "scans");
            return !Directory.Exists(scans) ? Array.Empty<string>()
                : Directory.GetDirectories(scans).Where(s => File.Exists(Path.Combine(s, Scan.Mesh)) && File.Exists(Path.Combine(s, "scan.json")))
                    .OrderByDescending(Directory.GetLastWriteTimeUtc).Select(s => Path.GetFileName(s)).Where(Rules.IsId).ToArray();
        }

        /// The user has put a piece where the scan shows one that was not recognised. It gets the shape and the colours of the scan,
        /// and pieces that this was a part of lose it. Null if the scan shows nothing there.
        public static Edit? Cut(ProjectFolder folder, string scanId, Project project, string furniture, IProgress<double>? progress = null, CancellationToken cancel = default, string? surface = null)
        {
            if (!(project.Furniture.FirstOrDefault(f => f.Id == furniture) is { } wanted))
                return null;
            var scan = folder.LoadScan(scanId);
            var mesh = Ply.Read(surface ?? Path.Combine(folder.ScanFolder(scanId), Scan.Mesh));
            var before = Splitter.Split(scan, mesh, new Within(progress, 0, 0.25), cancel);
            var (scale, lift) = Placed(before.Rooms, project, wanted);
            Vec3 ToScan(Vec3 p) => new Vec3(p.X / scale, (p.Y - lift) / scale, p.Z / scale);
            Vec3 FromScan(Vec3 p) => new Vec3(p.X * scale, p.Y * scale + lift, p.Z * scale);
            Vec3 Sized(Vec3 s) => new Vec3(s.X * scale, s.Y * scale, s.Z * scale);
            var box = new FoundFurniture { Id = "marked", Category = wanted.Category, Position = ToScan(wanted.Position), Rotation = wanted.Rotation, Size = new Vec3(wanted.Size.X / scale, wanted.Size.Y / scale, wanted.Size.Z / scale) };
            var marked = scan.Furniture.Count;
            var after = Splitter.Split(scan with { Rooms = before.Rooms, Furniture = scan.Furniture.Append(box).ToArray() }, mesh, new Within(progress, 0.25, 0.5), cancel, marked);
            if (!(after.Pieces[marked] is { } found))
                return null;

            // A triangle of the piece before says which piece of the project it is. Its size was not changed by hand: OriginalSize says so.
            var counts = new Dictionary<int, (int All, int Lost, Dictionary<int, int> Now)>();
            for (var t = 0; t < before.Owner.Length; t++)
                if (before.Owner[t] >= 0)
                {
                    var (all, lost, now) = counts.TryGetValue(before.Owner[t], out var known) ? known : (0, 0, new Dictionary<int, int>());
                    if (after.Owner[t] >= 0 && after.Owner[t] != marked)
                        now[after.Owner[t]] = now.TryGetValue(after.Owner[t], out var n) ? n + 1 : 1;
                    counts[before.Owner[t]] = (all + 1, lost + (after.Owner[t] == marked ? 1 : 0), now);
                }
            var coloring = scan.Frames.Count == 0 ? null : new Coloring(scan with { Rooms = before.Rooms }, folder.ScanFolder(scanId), mesh, new Within(progress, 0.5, 0.95), cancel);
            var changes = new List<Change>(Arranging.Replace(project, wanted, wanted with
            {
                Model = Model(folder, found, coloring, cancel),
                Photo = null,
                Position = FromScan(found.Position),
                Rotation = found.Rotation,
                Size = Sized(found.Size),
                OriginalSize = Sized(found.Size),
            }).Changes);
            foreach (var (index, (all, lost, now)) in counts.Select(c => (c.Key, c.Value)))
            {
                cancel.ThrowIfCancellationRequested();
                if (lost <= all * 0.03 || !(before.Pieces[index] is { } old) || !(Same(old) is { } piece))
                    continue;
                if (now.Count == 0 || lost > all * 0.7 || !(after.Pieces[now.OrderByDescending(n => n.Value).First().Key] is { } rest))
                {
                    changes.AddRange(Arranging.Delete(project, piece).Changes);
                    continue;
                }
                // It can have been moved, turned and resized since the scan.
                var (size, turn) = (Sized(rest.Size), Arranging.Times(piece.Rotation, Arranging.Inverse(old.Rotation)));
                Vec3 Grown(Vec3 v) => new Vec3(v.X * piece.Size.X / piece.OriginalSize.X, v.Y * piece.Size.Y / piece.OriginalSize.Y, v.Z * piece.Size.Z / piece.OriginalSize.Z);
                var away = Arranging.Turn(Arranging.Inverse(old.Rotation), Sized(Arranging.Add(rest.Position, old.Position, -1)));
                changes.Add(Change.Replace(piece, piece with
                {
                    Model = Model(folder, rest, coloring, cancel),
                    Position = Arranging.Add(piece.Position, Arranging.Turn(piece.Rotation, Grown(away))),
                    Rotation = Arranging.Times(turn, rest.Rotation),
                    Size = Grown(size),
                    OriginalSize = size,
                }));
            }
            progress?.Report(1);
            return new Edit { Changes = changes };

            Furniture? Same(Splitter.Piece old)
            {
                var size = Sized(old.Size);
                return project.Furniture.FirstOrDefault(f => f.Id != furniture && f.Source == FurnitureSource.Scanned && f.Model != null
                    && Math.Abs(f.OriginalSize.X - size.X) < 0.0005 && Math.Abs(f.OriginalSize.Y - size.Y) < 0.0005 && Math.Abs(f.OriginalSize.Z - size.Z) < 0.0005);
            }
        }

        /// What the scan has seen in the rooms and no piece got, in the home as it is now. A user can see there what was missed.
        public static Mesh Left(ProjectFolder folder, string scanId, Project project, CancellationToken cancel = default)
        {
            var scan = folder.LoadScan(scanId);
            var mesh = Ply.Read(Path.Combine(folder.ScanFolder(scanId), Scan.Mesh));
            var split = Splitter.Split(scan, mesh, null, cancel);
            var (scale, lift) = Placed(split.Rooms, project, null);
            var surface = Surface.Weld(mesh);
            var (group, count) = surface.Groups(split.Owner);
            var area = new float[count];
            for (var t = 0; t < group.Length; t++)
                area[group[t]] += surface.Areas[t];
            var rooms = new Shell(split.Rooms).FindRooms(surface);
            var known = new Dictionary<int, int>();
            var (positions, triangles) = (new List<float>(), new List<int>());
            for (var t = 0; t < group.Length; t++)
            {
                // Smaller than a hand is noise.
                if (split.Owner[t] != Splitter.Loose || rooms[t] < 0 || area[group[t]] < 0.01f)
                    continue;
                for (var k = 0; k < 3; k++)
                {
                    var v = surface.Corners[t * 3 + k];
                    if (!known.TryGetValue(v, out var own))
                    {
                        known[v] = own = positions.Count / 3;
                        var p = surface.Vertices[v];
                        positions.AddRange(new[] { (float)(p.X * scale), (float)(p.Y * scale + lift), (float)(p.Z * scale) });
                    }
                    triangles.Add(own);
                }
            }
            return new Mesh(positions.ToArray(), triangles.ToArray());
        }

        /// The home can have been scaled and its storeys moved since the scan. A room that has kept its shape shows how much.
        internal static (double Scale, double Lift) Placed(IReadOnlyList<Room> scanned, Project project, Furniture? wanted)
        {
            var spot = wanted == null ? default : new Vec2(wanted.Position.X, wanted.Position.Z);
            foreach (var room in project.Rooms.OrderBy(r => wanted == null || Tracing.Contains(r, spot) && Math.Abs(wanted.Position.Y - r.Level - r.Height / 2) < r.Height / 2 + 0.3 ? 0 : 1))
                foreach (var from in scanned.Where(s => s.Floor.Count == room.Floor.Count && s.Floor.Count > 0))
                {
                    double all = 0, both = 0;
                    for (var i = 0; i < from.Floor.Count; i++)
                    {
                        all += from.Floor[i].X * from.Floor[i].X + from.Floor[i].Y * from.Floor[i].Y;
                        both += from.Floor[i].X * room.Floor[i].X + from.Floor[i].Y * room.Floor[i].Y;
                    }
                    var scale = both / all;
                    if (scale > 0.01 && from.Floor.Select((c, i) => Tracing.Distance(new Vec2(c.X * scale, c.Y * scale), room.Floor[i])).Max() < 0.01)
                        return (scale, room.Level - from.Level * scale);
                }
            return (1, 0);
        }

        static Furniture Box(FoundFurniture found) => new Furniture
        {
            Id = Part.NewId(),
            Category = found.Category,
            Source = FurnitureSource.Scanned,
            Position = found.Position,
            Rotation = found.Rotation,
            Size = found.Size,
            OriginalSize = found.Size,
        };

        internal static readonly Material UsualWall = new Material { Color = "#f2f0ec" };
        internal static readonly Material UsualFloor = new Material { Color = "#b8a48c", Roughness = 0.6 };
        internal static readonly Material UsualCeiling = new Material { Color = "#ffffff" };

        /// Names stay empty: the app shows its own word for a wall or a category in the language of the user.
        static Edit Build(IReadOnlyList<Room> rooms, IReadOnlyList<Furniture> furniture, IReadOnlyList<Material>? materials = null, IReadOnlyList<Light>? lights = null)
        {
            var wall = UsualWall with { Id = Part.NewId() };
            var floor = UsualFloor with { Id = Part.NewId() };
            var ceiling = UsualCeiling with { Id = Part.NewId() };
            var parts = new List<Part>();
            // A surface no photo shows gets a usual colour, also when the scan names a material: it cannot bring one.
            var made = (materials ?? Array.Empty<Material>()).Select(m => m.Id).ToHashSet();
            string Of(string? id, Material usual) => id != null && made.Contains(id) ? id : usual.Id;
            var painted = rooms.Select(r => r with
            {
                Id = Part.NewId(),
                FloorMaterial = Of(r.FloorMaterial, floor),
                CeilingMaterial = Of(r.CeilingMaterial, ceiling),
                Walls = r.Walls.Select(w => w with { Material = Of(w.Material, wall) }).ToArray(),
            }).ToArray();
            var used = new HashSet<string?>(painted.SelectMany(r => r.Walls.Select(w => w.Material).Append(r.FloorMaterial).Append(r.CeilingMaterial)));
            parts.AddRange(new[] { wall, floor, ceiling }.Concat(materials ?? Array.Empty<Material>()).Where(m => used.Contains(m.Id)));
            parts.AddRange(painted);
            parts.AddRange(furniture);
            foreach (var light in lights ?? Array.Empty<Light>())
                parts.Add(light with { Furniture = furniture.Where(f => Holds(f, light.Position)).OrderBy(f => f.Size.X * f.Size.Y * f.Size.Z).FirstOrDefault()?.Id });
            return Edit.Of(parts.Select(Change.Add).ToArray());
        }

        /// A light inside a piece moves with it.
        static bool Holds(Furniture f, Vec3 p)
        {
            const double around = 0.05;
            double x = p.X - f.Position.X, z = p.Z - f.Position.Z;
            double sin = 2 * f.Rotation.Y * f.Rotation.W, cos = 1 - 2 * f.Rotation.Y * f.Rotation.Y;
            return Math.Abs(cos * x - sin * z) < f.Size.X / 2 + around && Math.Abs(p.Y - f.Position.Y) < f.Size.Y / 2 + around && Math.Abs(sin * x + cos * z) < f.Size.Z / 2 + around;
        }

        /// From the coordinates of the scan into those of the piece, where its box is upright and straight.
        static Mesh Upright(Mesh mesh, Splitter.Piece piece)
        {
            var (sin, cos) = (2 * piece.Rotation.Y * piece.Rotation.W, 1 - 2 * piece.Rotation.Y * piece.Rotation.Y);
            var positions = new float[mesh.Positions.Length];
            for (var i = 0; i < positions.Length; i += 3)
            {
                var (x, z) = (mesh.Positions[i] - piece.Position.X, mesh.Positions[i + 2] - piece.Position.Z);
                positions[i] = (float)(cos * x - sin * z);
                positions[i + 1] = (float)(mesh.Positions[i + 1] - piece.Position.Y);
                positions[i + 2] = (float)(sin * x + cos * z);
            }
            return new Mesh(positions, mesh.Triangles, mesh.Uvs, mesh.Classes);
        }

        /// The progress of a step within the whole.
        internal sealed class Within : IProgress<double>
        {
            readonly IProgress<double>? whole;
            readonly double from, to;

            public Within(IProgress<double>? whole, double from, double to) => (this.whole, this.from, this.to) = (whole, from, to);

            public void Report(double value) => whole?.Report(from + (to - from) * value);
        }
    }
}
