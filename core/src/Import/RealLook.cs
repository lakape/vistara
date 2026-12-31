using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Vistara.Core
{
    /// A scan the way it really looks: its whole surface with the photos on it, and the light of that day. Only to look at, so it lies in the cache
    /// and is made again if it is gone.
    public static class RealLook
    {
        const int MostTriangles = 300_000, MostTexture = 4096;
        const double Texel = 0.003;
        /// Metres. Each square of the home gets a picture of its own, so a large home is as sharp as a small one.
        const float Square = 6;

        static string Place(ProjectFolder folder, string scan) => Path.Combine(folder.Cache, "real", scan);

        /// The models of a scan. Null until they are made.
        public static IReadOnlyList<string>? Models(ProjectFolder folder, string scan) =>
            Directory.Exists(Place(folder, scan)) ? Directory.GetFiles(Place(folder, scan), "*.glb").OrderBy(f => f, StringComparer.Ordinal).ToArray() : null;

        /// The scans of the rooms that have photos. That of a house from outside is none: nobody took a photo in the rooms.
        public static IReadOnlyList<string> Scans(ProjectFolder folder, Project project)
        {
            var corners = project.Rooms.SelectMany(r => r.Floor).ToArray();
            if (corners.Length == 0)
                return Array.Empty<string>();
            bool IsIn(Frame f) => f.Position.X > corners.Min(c => c.X) - 1 && f.Position.X < corners.Max(c => c.X) + 1 && f.Position.Z > corners.Min(c => c.Y) - 1 && f.Position.Z < corners.Max(c => c.Y) + 1;
            return Import.Surfaces(folder).Where(id =>
            {
                try
                {
                    var scan = folder.LoadScan(id);
                    return scan.Frames.Count > 0 && (scan.Rooms.Count > 0 || scan.Frames.Count(IsIn) > scan.Frames.Count / 2);
                }
                catch (Exception e) when (e is IOException || e is FormatException || e is NewerFormatException || e is UnauthorizedAccessException)
                {
                    return false;
                }
            }).ToArray();
        }

        /// How much larger the home is than the scan by now, and how much higher it lies.
        public static (double Scale, double Lift) Moved(ProjectFolder folder, string scan, Project project) => Import.Placed(folder.LoadScan(scan).Rooms, project, null);

        /// Surface is a finer mesh.ply of the same scan, if there is one. Encode turns width, height and rgb into a jpg or png.
        public static void Make(ProjectFolder folder, string scanId, Func<int, int, byte[], byte[]>? encode = null, IProgress<double>? progress = null, CancellationToken cancel = default, string? surface = null)
        {
            var scan = folder.LoadScan(scanId);
            var mesh = Ply.Read(surface ?? Path.Combine(folder.ScanFolder(scanId), Scan.Mesh));
            if (mesh.Triangles.Length == 0)
                throw new FormatException("There is no surface.");
            var coloring = new Coloring(scan, folder.ScanFolder(scanId), mesh, new Import.Within(progress, 0, 0.6), cancel);
            var squares = Squares(Simplifier.Lighter(mesh, MostTriangles));
            var (into, part) = (Place(folder, scanId), Place(folder, scanId) + ".part");
            if (Directory.Exists(part))
                Directory.Delete(part, true);
            Directory.CreateDirectory(part);
            for (var i = 0; i < squares.Count; i++)
            {
                var colored = coloring.Color(squares[i], true, Texel, cancel, MostTexture, encode);
                using (var glb = File.Create(Path.Combine(part, $"{i:000}.glb")))
                    Glb.Write(glb, colored.Mesh, colored.Png, true);
                progress?.Report(0.6 + 0.4 * (i + 1) / squares.Count);
            }
            if (Directory.Exists(into))
                Directory.Delete(into, true);
            Directory.Move(part, into);
        }

        /// Each with its own vertices.
        static List<Mesh> Squares(Mesh mesh)
        {
            var (p, all) = (mesh.Positions, new SortedDictionary<(int, int), List<int>>());
            for (var t = 0; t < mesh.Triangles.Length; t += 3)
            {
                float Middle(int axis) => (p[mesh.Triangles[t] * 3 + axis] + p[mesh.Triangles[t + 1] * 3 + axis] + p[mesh.Triangles[t + 2] * 3 + axis]) / 3;
                var at = ((int)Math.Floor(Middle(0) / Square), (int)Math.Floor(Middle(2) / Square));
                if (!all.TryGetValue(at, out var square))
                    all[at] = square = new List<int>();
                square.Add(t);
            }
            return all.Values.Select(square =>
            {
                var (known, positions, triangles) = (new Dictionary<int, int>(), new List<float>(), new List<int>());
                foreach (var v in square.SelectMany(t => new[] { mesh.Triangles[t], mesh.Triangles[t + 1], mesh.Triangles[t + 2] }))
                {
                    if (!known.TryGetValue(v, out var own))
                    {
                        known[v] = own = known.Count;
                        positions.AddRange(new[] { p[v * 3], p[v * 3 + 1], p[v * 3 + 2] });
                    }
                    triangles.Add(own);
                }
                return new Mesh(positions.ToArray(), triangles.ToArray());
            }).ToList();
        }
    }
}