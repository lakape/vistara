using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;

namespace Vistara.Core
{
    /// Turns a scan of a house from outside into one piece, as nobody moves the garden without the house. It lies around the rooms as well as
    /// that can be known: its ground a little below their floor, its walls along their walls. Which of the 4 sides is the front stays open.
    public static class OutsideImport
    {
        const int MostTriangles = 100000, MostTexture = 4096;
        /// Metres around the cameras. Farther away there is only what they saw at the horizon.
        const float Around = 15;
        /// The colours are made for rooms: surfaces are divided into pieces of some centimetres. So the outside becomes as small as one.
        const float RoomSize = 12;
        /// Of the ground below the floor of the rooms.
        const double Step = 0.15;
        /// How much longer a house is than its rooms, for the walls at both ends.
        const double Walled = 0.6;

        /// Writes the model to assets/. The project does not change until the edit is applied. Encode turns width, height and rgb into a jpg or png.
        public static Edit Run(ProjectFolder folder, Project project, string scanId, Func<int, int, byte[], byte[]>? encode = null, IProgress<double>? progress = null, CancellationToken cancel = default)
        {
            var scan = folder.LoadScan(scanId);
            if (!scan.HasMesh)
                throw new FormatException("There is no surface.");
            var mesh = Simple(Cut(Ply.Read(Path.Combine(folder.ScanFolder(scanId), Scan.Mesh)), scan.Frames));
            var grown = (float)Grown(mesh, project);
            if (grown != 1)
                (mesh, scan) = (Times(mesh, grown), Times(scan, grown));
            progress?.Report(0.3);
            cancel.ThrowIfCancellationRequested();

            byte[]? picture = null;
            if (scan.Frames.Count > 0)
            {
                var (low, high) = Box(mesh);
                var by = Math.Min(1, RoomSize / Math.Max(high.X - low.X, high.Z - low.Z));
                // Depth ends where a drone begins, and it would have another scale.
                var small = Times(scan, by) with { Rooms = Array.Empty<Room>(), Furniture = Array.Empty<FoundFurniture>() };
                small = small with { Frames = small.Frames.Select(f => f with { Depth = null }).ToArray() };
                var model = Times(mesh, by);
                // The light of that day stays on it. Outside there is no lamp to take it from.
                var colored = new Coloring(small, folder.ScanFolder(scanId), model, null, cancel).Color(model, true, cancel: cancel, most: MostTexture, encode: encode);
                (mesh, picture) = (Times(colored.Mesh, 1 / by), colored.Png);
            }
            progress?.Report(0.9);
            using var glb = new MemoryStream();
            Glb.Write(glb, mesh, picture);
            glb.Position = 0;
            var piece = Lay(mesh, project) with { Id = Part.NewId(), Category = "outside", Source = FurnitureSource.Outside, Model = folder.AddAsset(glb, "glb") };
            return Edit.Of(Change.Add(piece));
        }

        /// Without what is far away and without crumbs.
        static Mesh Cut(Mesh mesh, IReadOnlyList<Frame> frames)
        {
            var surface = Surface.Weld(mesh);
            var keeps = new bool[surface.Count];
            var (left, right, back, front) = frames.Count == 0 ? (double.MinValue, double.MaxValue, double.MinValue, double.MaxValue)
                : (frames.Min(f => f.Position.X) - Around, frames.Max(f => f.Position.X) + Around, frames.Min(f => f.Position.Z) - Around, frames.Max(f => f.Position.Z) + Around);
            for (var t = 0; t < keeps.Length; t++)
                keeps[t] = surface.Centers[t] is var c && c.X > left && c.X < right && c.Z > back && c.Z < front;
            var (group, count) = surface.Groups(keeps.Select(k => k ? 1 : 0).ToArray());
            var areas = new double[count];
            for (var t = 0; t < keeps.Length; t++)
                areas[group[t]] += keeps[t] ? surface.Areas[t] : 0;
            var least = areas.DefaultIfEmpty(0).Max() * 0.005;
            if (least <= 0)
                throw new FormatException("There is no surface near the cameras.");
            return new Mesh(mesh.Positions, Enumerable.Range(0, keeps.Length).Where(t => areas[group[t]] >= least).SelectMany(t => new[] { surface.Corners[t * 3], surface.Corners[t * 3 + 1], surface.Corners[t * 3 + 2] }).ToArray());
        }

        static Mesh Simple(Mesh mesh)
        {
            var points = Surface.Points(mesh);
            var simple = new Simplifier(points, new Vector2[points.Length], mesh.Triangles, new int[mesh.Triangles.Length / 3]);
            simple.Run(MostTriangles);
            // Only the corners that are left.
            var numbers = new Dictionary<int, int>();
            var positions = new List<float>();
            var triangles = simple.Corners.Select(corner =>
            {
                if (!numbers.TryGetValue(simple.PointOf(corner), out var number))
                {
                    numbers[simple.PointOf(corner)] = number = numbers.Count;
                    var place = simple.PlaceOf(corner);
                    positions.AddRange(new[] { place.X, place.Y, place.Z });
                }
                return number;
            }).ToArray();
            return new Mesh(positions.ToArray(), triangles);
        }

        static Mesh Times(Mesh mesh, float by) => new Mesh(mesh.Positions.Select(p => p * by).ToArray(), mesh.Triangles, mesh.Uvs);

        static Scan Times(Scan scan, float by) => scan with { Frames = scan.Frames.Select(f => f with { Position = new Vec3(f.Position.X * by, f.Position.Y * by, f.Position.Z * by) }).ToArray() };

        /// Photos without places carry no scale, and it is guessed as if they showed a room. A house that is much shorter than its rooms is
        /// wrong for sure, so it gets so large that they fit in. How much larger it has to become, 1 if they do.
        static double Grown(Mesh mesh, Project project)
        {
            var (along, across) = Extent(project.Rooms);
            var (rooms, by) = ((Long: Math.Max(along, across) + Walled, Short: Math.Min(along, across) + Walled), 1.0);
            // What is ground and what is house shows better the nearer the size is.
            for (var i = 0; along > 0 && i < 4; i++)
            {
                var surface = Surface.Weld(Times(mesh, (float)by));
                var ground = Ground(surface);
                (along, across) = Extent(surface, House(surface, ground), Walls(surface, ground));
                var (length, depth) = (Math.Max(along, across), Math.Min(along, across));
                if (length <= 0 || (i == 0 && length > rooms.Long * 0.75))
                    return 1;
                // Less deep is only the front of a house.
                by *= Math.Max(rooms.Long / length, depth > length / 3 ? rooms.Short / depth : 0);
            }
            return by;
        }

        static (double Along, double Across) Extent(IReadOnlyCollection<Room> rooms) => Extent(rooms.SelectMany(r => r.Floor).Select(c => (c.X, c.Y)), Sides(rooms));

        static (double Along, double Across) Extent(Surface surface, int[] house, double? walls) => Extent(house.Select(t => ((double)surface.Centers[t].X, (double)surface.Centers[t].Z)), walls);

        /// Along a direction and across it, without the few points at the ends.
        static (double Along, double Across) Extent(IEnumerable<(double X, double Y)> points, double? direction)
        {
            var (sin, cos) = (Math.Sin(direction ?? 0), Math.Cos(direction ?? 0));
            var all = points.ToArray();
            double Side(Func<(double X, double Y), double> of)
            {
                var places = all.Select(of).OrderBy(p => p).ToArray();
                var few = places.Length / 100;
                return places.Length == 0 ? 0 : places[places.Length - 1 - few] - places[few];
            }
            return (Side(p => p.X * cos + p.Y * sin), Side(p => p.Y * cos - p.X * sin));
        }
        static double? Walls(Surface surface, float ground) => Direction(Enumerable.Range(0, surface.Count).Where(t => Math.Abs(surface.Normals[t].Y) < 0.3f && surface.Centers[t].Y > ground + 0.3f).Select(t => (Math.Atan2(surface.Normals[t].Z, surface.Normals[t].X), (double)surface.Areas[t])));

        static double? Sides(IEnumerable<Room> rooms) => Direction(rooms.SelectMany(r => r.Walls).Select(w => (Math.Atan2(w.End.Y - w.Start.Y, w.End.X - w.Start.X), Math.Sqrt(Math.Pow(w.End.X - w.Start.X, 2) + Math.Pow(w.End.Y - w.Start.Y, 2)))));

        static (Vector3 Low, Vector3 High) Box(Mesh mesh)
        {
            var points = Surface.Points(mesh);
            return (points.Aggregate(Vector3.Min), points.Aggregate(Vector3.Max));
        }

        /// The place, size and direction beside the rooms.
        static Furniture Lay(Mesh mesh, Project project)
        {
            var surface = Surface.Weld(mesh);
            var ground = Ground(surface);
            var house = House(surface, ground);
            double Middle(Func<Vector3, float> of) => house.Sum(t => (double)of(surface.Centers[t]) * surface.Areas[t]) / Math.Max(1e-9, house.Sum(t => (double)surface.Areas[t]));
            var walls = Walls(surface, ground);

            var level = Storeys.Of(project).OrderBy(Math.Abs).FirstOrDefault();
            var rooms = project.Rooms.Where(r => Math.Abs(r.Level - level) < Storeys.Least).ToArray();
            var corners = rooms.SelectMany(r => r.Floor).DefaultIfEmpty().ToArray();
            var sides = Sides(rooms);
            var turn = walls == null || sides == null ? 0 : walls.Value - sides.Value;
            var quarters = (int)Math.Round(turn / (Math.PI / 2));
            turn -= Math.PI / 2 * quarters;
            // The long side of the house lies along the long side of the rooms, if both have one.
            var (ofHouse, ofRooms) = (Extent(surface, house, walls), Extent(rooms));
            var (first, second) = (ofHouse.Along / Math.Max(1e-9, ofHouse.Across), ofRooms.Along / Math.Max(1e-9, ofRooms.Across));
            if (quarters % 2 != 0)
                first = 1 / Math.Max(1e-9, first);
            if (Math.Min(Math.Abs(Math.Log(Math.Max(1e-9, first))), Math.Abs(Math.Log(Math.Max(1e-9, second)))) > 0.15 && first > 1 != second > 1)
                turn -= Math.PI / 2 * (turn > 0 ? 1 : -1);

            var (low, high) = Box(mesh);
            var (x, z) = ((low.X + high.X) / 2 - Middle(p => p.X), (low.Z + high.Z) / 2 - Middle(p => p.Z));
            var (sin, cos) = (Math.Sin(turn), Math.Cos(turn));
            var size = new Vec3(Math.Max(0.01, high.X - low.X), Math.Max(0.01, high.Y - low.Y), Math.Max(0.01, high.Z - low.Z));
            return new Furniture
            {
                Position = new Vec3((corners.Min(c => c.X) + corners.Max(c => c.X)) / 2 + cos * x + sin * z, level - Step + (low.Y + high.Y) / 2 - ground, (corners.Min(c => c.Y) + corners.Max(c => c.Y)) / 2 - sin * x + cos * z),
                Rotation = new Rotation(0, Math.Sin(turn / 2), 0, Math.Cos(turn / 2)),
                Size = size,
                OriginalSize = size,
            };
        }

        /// The largest thing that stands there, seen from above. The others are trees and sheds.
        static int[] House(Surface surface, float ground)
        {
            var all = Enumerable.Range(0, surface.Count).ToArray();
            var high = all.Where(t => surface.Centers[t].Y > ground + 2).ToArray();
            const float Cell = 0.5f;
            var cells = high.GroupBy(t => ((int)Math.Floor(surface.Centers[t].X / Cell), (int)Math.Floor(surface.Centers[t].Z / Cell))).ToDictionary(c => c.Key, c => c.ToArray());
            var (best, most) = (Array.Empty<int>(), 0.0);
            var open = new Stack<(int X, int Z)>();
            while (cells.Count > 0)
            {
                var thing = new List<int>();
                open.Push(cells.Keys.First());
                while (open.Count > 0)
                {
                    var (x, z) = open.Pop();
                    if (!cells.Remove((x, z), out var here))
                        continue;
                    thing.AddRange(here);
                    for (var i = 0; i < 9; i++)
                        open.Push((x + i % 3 - 1, z + i / 3 - 1));
                }
                if (thing.Sum(t => (double)surface.Areas[t]) is var area && area > most)
                    (best, most) = (thing.ToArray(), area);
            }
            return best.Length == 0 ? all : best;
        }

        /// The height with the most that is level.
        static float Ground(Surface surface)
        {
            const float High = 0.25f;
            var areas = new Dictionary<int, double>();
            for (var t = 0; t < surface.Count; t++)
                if (surface.Normals[t].Y > 0.8f)
                {
                    var step = (int)Math.Floor(surface.Centers[t].Y / High);
                    areas[step] = (areas.TryGetValue(step, out var area) ? area : 0) + surface.Areas[t];
                }
            double Around(int step) => new[] { step - 1, step, step + 1 }.Sum(s => areas.TryGetValue(s, out var area) ? area : 0);
            if (areas.Count == 0)
                return surface.Vertices.Min(v => v.Y);
            var most = areas.Keys.OrderByDescending(Around).ThenBy(s => s).First();
            var flat = Enumerable.Range(0, surface.Count).Where(t => surface.Normals[t].Y > 0.8f && Math.Abs((int)Math.Floor(surface.Centers[t].Y / High) - most) <= 1).ToArray();
            return (float)(flat.Sum(t => (double)surface.Centers[t].Y * surface.Areas[t]) / flat.Sum(t => (double)surface.Areas[t]));
        }

        /// Of walls that meet at right angles, in radians. Null if they go everywhere.
        static double? Direction(IEnumerable<(double Angle, double Weight)> walls)
        {
            double x = 0, y = 0, all = 0;
            foreach (var (angle, weight) in walls)
                (x, y, all) = (x + weight * Math.Cos(4 * angle), y + weight * Math.Sin(4 * angle), all + weight);
            return Math.Sqrt(x * x + y * y) > all * 0.1 ? Math.Atan2(y, x) / 4 : (double?)null;
        }
    }
}