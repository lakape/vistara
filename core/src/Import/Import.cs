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
                    var light = Simplifier.Lighter(piece.Mesh, MostTriangles);
                    var coloured = coloring?.Color(light, cancel: cancel);
                    using var model = new MemoryStream();
                    Glb.Write(model, Upright(coloured?.Mesh ?? light, piece), coloured?.Png);
                    model.Position = 0;
                    furniture.Add(new Furniture
                    {
                        Id = Part.NewId(),
                        Category = found?.Category ?? "",
                        Source = FurnitureSource.Scanned,
                        Model = folder.AddAsset(model, "glb"),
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
        sealed class Within : IProgress<double>
        {
            readonly IProgress<double>? whole;
            readonly double from, to;

            public Within(IProgress<double>? whole, double from, double to) => (this.whole, this.from, this.to) = (whole, from, to);

            public void Report(double value) => whole?.Report(from + (to - from) * value);
        }
    }
}
