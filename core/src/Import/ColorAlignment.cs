using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;

namespace Vistara.Core
{
    /// Corrects where the photos were taken. A phone is wrong by about a centimetre and half a degree, which breaks a joint in the
    /// floor where one photo ends and the next one begins. Each photo is moved until it shows the same as the others do.
    static class ColorAlignment
    {
        /// How far a phone may be wrong, in metres and radians.
        const float Distance = 0.012f, Turn = 0.01f;
        /// Neighbouring points say nearly the same, so many of them do not count as many times as much.
        const float Doubt = 0.05f * 0.05f * 25;

        public static void Run(ColorSurfaces surfaces, IReadOnlyList<ColorView> views, ParallelOptions parallel)
        {
            var points = Points(surfaces, 120_000);
            var seen = new int[views.Count][];
            Parallel.For(0, views.Count, parallel, v =>
            {
                var all = new List<int>();
                for (var p = 0; p < points.Count; p++)
                    if (views[v].Score(points[p].Position, points[p].Normal, out _, out _) > 0.05f)
                        all.Add(p);
                seen[v] = all.ToArray();
            });

            // Blurred at first, so that photos find each other over 2 centimetres.
            foreach (var blur in new[] { 4, 4, 4, 2, 2, 2, 1, 1, 1, 0, 0, 0 })
            {
                var pictures = new float[views.Count][];
                var values = new float[views.Count][];
                Parallel.For(0, views.Count, parallel, v =>
                {
                    pictures[v] = views[v].Brightness(blur);
                    values[v] = new float[seen[v].Length];
                    for (var i = 0; i < values[v].Length; i++)
                        values[v][i] = views[v].Project(points[seen[v][i]].Position, out var x, out var y, out _) ? views[v].Read(pictures[v], x, y, out _, out _) : float.NaN;
                });
                var (sums, counts) = (new float[points.Count], new int[points.Count]);
                for (var v = 0; v < views.Count; v++)
                    for (var i = 0; i < seen[v].Length; i++)
                        if (!float.IsNaN(values[v][i]))
                            (sums[seen[v][i]], counts[seen[v][i]]) = (sums[seen[v][i]] + values[v][i], counts[seen[v][i]] + 1);
                Parallel.For(0, views.Count, parallel, v => Move(views[v], pictures[v], points, seen[v], values[v], sums, counts));
            }
        }

        static List<(Vector3 Position, Vector3 Normal)> Points(ColorSurfaces surfaces, int most)
        {
            var all = new List<(Vector3, Vector3)>();
            const int side = 4;
            var every = Math.Max(1, (surfaces.Position.Count * side * side + most - 1) / most);
            for (var i = 0; i < surfaces.Position.Count * side * side; i += every)
            {
                Vector3 position = surfaces.Position[i / (side * side)], normal = surfaces.Normal[i / (side * side)];
                var u = Vector3.Normalize(Vector3.Cross(Math.Abs(normal.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX, normal));
                var v = Vector3.Cross(normal, u);
                all.Add((position + 0.03f * ((i % side - 1.5f) * u + (i / side % side - 1.5f) * v), normal));
            }
            return all;
        }

        /// One step of least squares for 3 turns and 3 shifts.
        static void Move(ColorView view, float[] picture, List<(Vector3 Position, Vector3 Normal)> points, int[] seen, float[] values, float[] sums, int[] counts)
        {
            var a = new double[6, 7];
            var j = new float[6];
            for (var i = 0; i < seen.Length; i++)
            {
                var p = seen[i];
                if (counts[p] < 2 || float.IsNaN(values[i]) || !view.Project(points[p].Position, out var x, out var y, out _))
                    continue;
                view.Read(picture, x, y, out var dx, out var dy);
                if (Math.Abs(dx) + Math.Abs(dy) < 1e-4f)
                    continue;
                var off = (sums[p] - values[i]) / (counts[p] - 1) - values[i];
                view.Slopes(points[p].Position, dx, dy, j);
                // A highlight or a shadow of the photographer differs a lot and says nothing about the position.
                var weight = 1 / (1 + off * off / 0.02f) / Doubt;
                for (var r = 0; r < 6; r++)
                {
                    for (var c = 0; c < 6; c++)
                        a[r, c] += weight * j[r] * j[c];
                    a[r, 6] += weight * j[r] * off;
                }
            }
            for (var r = 0; r < 6; r++)
            {
                var limit = r < 3 ? Turn : Distance;
                a[r, r] += 1 / (limit * limit);
                a[r, 6] -= view.Moved(r) / (limit * limit);
            }
            for (var k = 0; k < 6; k++)
                for (var r = 0; r < 6; r++)
                    if (r != k)
                        for (var c = 6; c >= k; c--)
                            a[r, c] -= a[k, c] * a[r, k] / a[k, k];
            view.Move(new Vector3((float)(a[0, 6] / a[0, 0]), (float)(a[1, 6] / a[1, 1]), (float)(a[2, 6] / a[2, 2])),
                new Vector3((float)(a[3, 6] / a[3, 3]), (float)(a[4, 6] / a[4, 4]), (float)(a[5, 6] / a[5, 5])));
        }
    }
}
