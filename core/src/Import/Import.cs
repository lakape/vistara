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
        /// Writes the models to assets/ and returns everything as one step. The project does not change until the edit is applied.
        /// Rooms, materials and furniture get new ids, so a scan can be imported again next to the first result.
        public static Edit Run(ProjectFolder folder, string scanId, IProgress<double>? progress = null, CancellationToken cancel = default)
        {
            var scan = folder.LoadScan(scanId);
            if (!scan.HasMesh)
                return Build(scan.Rooms, scan.Furniture.Select(Box));

            var mesh = Ply.Read(Path.Combine(folder.ScanFolder(scanId), Scan.Mesh));
            progress?.Report(0.1);
            var split = Splitter.Split(scan, mesh, new Within(progress, 0.1, 0.7), cancel);
            var furniture = new List<Furniture>();
            for (var i = 0; i < split.Pieces.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var found = i < scan.Furniture.Count ? scan.Furniture[i] : null;
                if (split.Pieces[i] is { } piece)
                {
                    var (coloured, texture) = Colour(piece.Mesh);
                    using var model = new MemoryStream();
                    Glb.Write(model, Upright(coloured, piece), texture);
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
                progress?.Report(0.7 + 0.3 * (i + 1) / split.Pieces.Count);
            }
            return Build(split.Rooms, furniture);
        }

        /// The place where a piece gets its colours. The mesh is still in the coordinates of the scan and its photos.
        static (Mesh mesh, byte[]? texture) Colour(Mesh piece) => (piece, null);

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

        /// Names stay empty: the app shows its own word for a wall or a category in the language of the user.
        static Edit Build(IReadOnlyList<Room> rooms, IEnumerable<Furniture> furniture)
        {
            var wall = new Material { Id = Part.NewId(), Color = "#f2f0ec" };
            var floor = new Material { Id = Part.NewId(), Color = "#b8a48c", Roughness = 0.6 };
            var ceiling = new Material { Id = Part.NewId(), Color = "#ffffff" };
            var parts = new List<Part>();
            if (rooms.Count > 0)
                parts.AddRange(new[] { wall, floor, ceiling });
            parts.AddRange(rooms.Select(r => r with
            {
                Id = Part.NewId(),
                FloorMaterial = floor.Id,
                CeilingMaterial = ceiling.Id,
                Walls = r.Walls.Select(w => w with { Material = wall.Id }).ToArray(),
            }));
            parts.AddRange(furniture);
            return Edit.Of(parts.Select(Change.Add).ToArray());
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
