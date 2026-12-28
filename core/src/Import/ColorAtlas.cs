using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Vistara.Core
{
    /// Cuts a mesh into nearly flat charts and lays them side by side in one texture.
    ///
    /// Light and the choice of photos are worked out at nodes about 6 cm apart. Charts share the nodes of a smooth surface, so
    /// nothing jumps where one chart ends.
    sealed class ColorAtlas
    {
        const int Padding = 3;
        const float NodeStep = 0.06f;

        public struct Face
        {
            public int A, B, C;
            /// In pixels of the texture.
            public Vector2 Ua, Ub, Uc;
        }

        public readonly int Width, Height;
        /// Metres per pixel.
        public readonly float Texel;
        /// The given mesh with its place in the texture.
        public readonly Mesh Mesh;
        /// The same surface in small triangles between nodes.
        public readonly List<Face> Faces = new List<Face>();
        public readonly List<Vector3> Position = new List<Vector3>(), Normal = new List<Vector3>();
        /// The point a node lies on. Nodes on both sides of a crease share it.
        public readonly List<int> Point = new List<int>();
        /// The face each pixel shows, or -1.
        public readonly int[] Owner;

        readonly bool upright;
        readonly int count;
        readonly Vector3[] points;
        readonly int[] corners;
        readonly Vector3[] flat, smooth;
        readonly float[] area;
        readonly int[] chart;

        sealed class Chart
        {
            public readonly List<int> Triangles = new List<int>();
            public Vector3 Normal, U, V;
            public Vector2 Low, Size;
            public int X, Y, W, H;
        }

        /// Upright: a wall keeps its lower edge at the bottom of the texture, a floor looks to negative z.
        public ColorAtlas(Mesh mesh, float texel, int maxSize, bool upright = false)
        {
            count = mesh.Triangles.Length / 3;
            corners = new int[3 * count];
            points = Weld(mesh);
            (flat, smooth, area, chart) = (new Vector3[count], new Vector3[count], new float[count], new int[count]);
            for (var i = 0; i < count; i++)
            {
                var n = Vector3.Cross(points[corners[3 * i + 1]] - points[corners[3 * i]], points[corners[3 * i + 2]] - points[corners[3 * i]]) / 2;
                area[i] = n.Length();
                smooth[i] = flat[i] = area[i] > 1e-10f ? n / area[i] : Vector3.Zero;
            }
            var neighbours = Neighbours();
            for (var round = 0; round < 2; round++)
            {
                var next = new Vector3[count];
                for (var i = 0; i < count; i++)
                {
                    var sum = smooth[i] * area[i];
                    for (var k = 0; k < 3; k++)
                        if (neighbours[3 * i + k] is var j && j >= 0 && Vector3.Dot(smooth[i], smooth[j]) > 0.5f)
                            sum += smooth[j] * area[j];
                    next[i] = sum.LengthSquared() > 0 ? Vector3.Normalize(sum) : smooth[i];
                }
                smooth = next;
            }

            this.upright = upright;
            var charts = Cut(neighbours, texel);
            Texel = Pack(charts, texel, maxSize, upright, out Width, out Height);
            var place = new Vector2[3 * count];
            foreach (var c in charts)
                foreach (var t in c.Triangles)
                    for (var k = 0; k < 3; k++)
                    {
                        var p = points[corners[3 * t + k]];
                        place[3 * t + k] = new Vector2(c.X + Padding, c.Y + Padding) + (new Vector2(Vector3.Dot(p, c.U), Vector3.Dot(p, c.V)) - c.Low) / Texel;
                    }
            Mesh = Unfold(mesh, place);
            Refine(place);
            Owner = new int[Width * Height];
            for (var i = 0; i < Owner.Length; i++)
                Owner[i] = -1;
            for (var f = 0; f < Faces.Count; f++)
            {
                var face = f;
                Raster(Faces[f].Ua, Faces[f].Ub, Faces[f].Uc, Width, Height, (x, y, a, b, c) =>
                {
                    if (Owner[y * Width + x] < 0)
                        Owner[y * Width + x] = face;
                });
            }
        }

        Vector3[] Weld(Mesh mesh)
        {
            var known = new Dictionary<(int, int, int), int>();
            var result = new List<Vector3>();
            var map = new int[mesh.Positions.Length / 3];
            for (var i = 0; i < map.Length; i++)
            {
                var p = new Vector3(mesh.Positions[3 * i], mesh.Positions[3 * i + 1], mesh.Positions[3 * i + 2]);
                var key = ((int)MathF.Round(p.X * 2000), (int)MathF.Round(p.Y * 2000), (int)MathF.Round(p.Z * 2000));
                if (!known.TryGetValue(key, out map[i]))
                {
                    known[key] = map[i] = result.Count;
                    result.Add(p);
                }
            }
            for (var i = 0; i < corners.Length; i++)
                corners[i] = map[mesh.Triangles[i]];
            return result.ToArray();
        }

        /// The triangle across each edge, or -1.
        int[] Neighbours()
        {
            var open = new Dictionary<(int, int), int>();
            var result = new int[3 * count];
            for (var i = 0; i < result.Length; i++)
                result[i] = -1;
            for (var i = 0; i < result.Length; i++)
            {
                int a = corners[i], b = corners[i - i % 3 + (i + 1) % 3];
                var key = a < b ? (a, b) : (b, a);
                if (open.TryGetValue(key, out var j) && j / 3 != i / 3)
                {
                    (result[i], result[j]) = (j / 3, i / 3);
                    open.Remove(key);
                }
                else
                    open[key] = i;
            }
            return result;
        }

        List<Chart> Cut(int[] neighbours, float texel)
        {
            for (var i = 0; i < count; i++)
                chart[i] = -1;
            var charts = new List<Chart>();
            var order = Enumerable.Range(0, count).Where(i => area[i] > 1e-10f).OrderByDescending(i => area[i]).ThenBy(i => i).ToArray();
            for (var strict = 0.7f; ; strict = Math.Min(0.95f, strict + 0.05f))
            {
                var first = charts.Count;
                foreach (var seed in order)
                {
                    if (chart[seed] >= 0)
                        continue;
                    var c = new Chart { Normal = smooth[seed] };
                    var sum = smooth[seed] * area[seed];
                    chart[seed] = charts.Count;
                    c.Triangles.Add(seed);
                    for (var i = 0; i < c.Triangles.Count; i++)
                        for (var k = 0; k < 3; k++)
                        {
                            var j = neighbours[3 * c.Triangles[i] + k];
                            if (j < 0 || chart[j] >= 0 || area[j] <= 1e-10f || Vector3.Dot(smooth[j], c.Normal) < strict || Vector3.Dot(flat[j], c.Normal) < 0.2f)
                                continue;
                            chart[j] = charts.Count;
                            c.Triangles.Add(j);
                            sum += smooth[j] * area[j];
                            if (sum.LengthSquared() > 0)
                                c.Normal = Vector3.Normalize(sum);
                        }
                    charts.Add(c);
                }
                Absorb(charts, first, neighbours);
                var again = false;
                for (var i = first; i < charts.Count; i++)
                {
                    Place(charts[i]);
                    again |= Split(charts[i], texel);
                }
                charts.RemoveAll(c => c.Triangles.Count == 0);
                for (var i = 0; i < charts.Count; i++)
                    foreach (var t in charts[i].Triangles)
                        chart[t] = i;
                if (!again)
                    return charts;
            }
        }

        /// Gives very small charts to a neighbour.
        void Absorb(List<Chart> charts, int first, int[] neighbours)
        {
            for (var i = first; i < charts.Count; i++)
            {
                if (charts[i].Triangles.Count > 6)
                    continue;
                foreach (var t in charts[i].Triangles.ToArray())
                    for (var k = 0; k < 3; k++)
                    {
                        var j = neighbours[3 * t + k];
                        if (j < 0 || chart[j] < first || chart[j] == i || charts[chart[j]].Triangles.Count < charts[i].Triangles.Count || Vector3.Dot(flat[t], charts[chart[j]].Normal) < 0.35f)
                            continue;
                        charts[i].Triangles.Remove(t);
                        charts[chart[j]].Triangles.Add(t);
                        chart[t] = chart[j];
                        break;
                    }
            }
            // The numbers of the charts stay valid until the caller removes the empty ones.
        }

        /// Turns a chart so that its rectangle is small. On upright surfaces up stays up.
        void Place(Chart c)
        {
            if (c.Triangles.Count == 0)
                return;
            var axis = Math.Abs(c.Normal.Y) < 0.9f ? Vector3.UnitY : -Vector3.UnitZ;
            var v = -Vector3.Normalize(axis - Vector3.Dot(axis, c.Normal) * c.Normal);
            var u = Vector3.Cross(c.Normal, v);
            var smallest = float.MaxValue;
            var used = new HashSet<int>();
            foreach (var t in c.Triangles)
                for (var k = 0; k < 3; k++)
                    used.Add(corners[3 * t + k]);
            for (var turn = 0; turn < (upright ? 1 : 36); turn++)
            {
                float cos = MathF.Cos(turn * MathF.PI / 72), sin = MathF.Sin(turn * MathF.PI / 72);
                Vector3 pu = cos * u + sin * v, pv = cos * v - sin * u;
                Vector2 low = new Vector2(float.MaxValue), high = -low;
                foreach (var i in used)
                {
                    var p = new Vector2(Vector3.Dot(points[i], pu), Vector3.Dot(points[i], pv));
                    (low, high) = (Vector2.Min(low, p), Vector2.Max(high, p));
                }
                var size = high - low;
                // Not turned unless it saves a tenth.
                if (size.X * size.Y >= smallest * 0.9f)
                    continue;
                smallest = size.X * size.Y;
                (c.U, c.V, c.Low, c.Size) = (pu, pv, low, size);
            }
        }

        /// Takes out triangles that would cover others of the same chart.
        bool Split(Chart c, float texel)
        {
            if (c.Triangles.Count < 3)
                return false;
            texel = Math.Max(Math.Max(texel, 0.004f), Math.Max(c.Size.X, c.Size.Y) / 2000);
            int w = (int)(c.Size.X / texel) + 1, h = (int)(c.Size.Y / texel) + 1;
            var used = new bool[w * h];
            var over = new HashSet<int>();
            foreach (var t in c.Triangles)
            {
                Vector2 At(int k) => (new Vector2(Vector3.Dot(points[corners[3 * t + k]], c.U), Vector3.Dot(points[corners[3 * t + k]], c.V)) - c.Low) / texel;
                int all = 0, taken = 0;
                Raster(At(0), At(1), At(2), w, h, (x, y, p, q, r) =>
                {
                    if (p < 0.02f || q < 0.02f || r < 0.02f)
                        return;
                    all++;
                    if (used[y * w + x])
                        taken++;
                });
                if (taken * 4 > all)
                    over.Add(t);
                else
                    Raster(At(0), At(1), At(2), w, h, (x, y, p, q, r) => used[y * w + x] = true);
            }
            if (over.Count == 0 || over.Count == c.Triangles.Count)
                return false;
            c.Triangles.RemoveAll(over.Contains);
            foreach (var t in over)
                chart[t] = -1;
            Place(c);
            return true;
        }

        static float Pack(List<Chart> charts, float texel, int maxSize, bool upright, out int width, out int height)
        {
            foreach (var c in charts)
                if (c.Size.Y > c.Size.X && !upright)
                {
                    // Lying down, all charts fit into flat rows.
                    (c.U, c.V) = (c.V, -c.U);
                    (c.Low, c.Size) = (new Vector2(c.Low.Y, -c.Low.X - c.Size.X), new Vector2(c.Size.Y, c.Size.X));
                }
            for (; ; texel *= 1.05f)
            {
                double total = 0;
                var widest = 1;
                foreach (var c in charts)
                {
                    (c.W, c.H) = ((int)MathF.Ceiling(c.Size.X / texel) + 2 * Padding + 1, (int)MathF.Ceiling(c.Size.Y / texel) + 2 * Padding + 1);
                    total += (double)c.W * c.H;
                    widest = Math.Max(widest, c.W);
                }
                if (widest > maxSize || total > (double)maxSize * maxSize)
                    continue;
                width = Math.Min(maxSize, (Math.Max(widest, (int)(Math.Sqrt(total) * 1.05)) + 3) / 4 * 4);
                int x = 0, y = 0, row = 0;
                foreach (var c in charts.OrderByDescending(c => c.H).ThenByDescending(c => c.W))
                {
                    if (x + c.W > width)
                        (x, y, row) = (0, y + row, 0);
                    (c.X, c.Y) = (x, y);
                    x += c.W;
                    row = Math.Max(row, c.H);
                }
                height = Math.Max(4, (y + row + 3) / 4 * 4);
                if (height <= maxSize)
                    return texel;
            }
        }

        /// A vertex gets one copy for each place it has in the texture.
        Mesh Unfold(Mesh mesh, Vector2[] place)
        {
            var known = new Dictionary<(int, Vector2), int>();
            var (positions, uvs) = (new List<float>(), new List<float>());
            var triangles = new int[3 * count];
            for (var i = 0; i < triangles.Length; i++)
            {
                var from = mesh.Triangles[i];
                if (!known.TryGetValue((from, place[i]), out triangles[i]))
                {
                    known[(from, place[i])] = triangles[i] = positions.Count / 3;
                    for (var k = 0; k < 3; k++)
                        positions.Add(mesh.Positions[3 * from + k]);
                    uvs.Add(place[i].X / Width);
                    uvs.Add(place[i].Y / Height);
                }
            }
            return new Mesh(positions.ToArray(), triangles, uvs.ToArray(), mesh.Classes);
        }

        void Refine(Vector2[] place)
        {
            var groups = new List<(int Node, Vector3 Normal)>[points.Length];
            var sums = new List<Vector3>();
            int NodeOf(int point, Vector3 normal)
            {
                var all = groups[point] ??= new List<(int, Vector3)>();
                foreach (var (node, of) in all)
                    if (Vector3.Dot(of, normal) > 0.7f)
                        return node;
                all.Add((Position.Count, normal));
                Position.Add(points[point]);
                Point.Add(point);
                sums.Add(Vector3.Zero);
                return Position.Count - 1;
            }
            var work = new Stack<Face>();
            for (var t = 0; t < count; t++)
            {
                if (area[t] <= 1e-10f)
                    continue;
                var face = new Face
                {
                    A = NodeOf(corners[3 * t], smooth[t]),
                    B = NodeOf(corners[3 * t + 1], smooth[t]),
                    C = NodeOf(corners[3 * t + 2], smooth[t]),
                    Ua = place[3 * t],
                    Ub = place[3 * t + 1],
                    Uc = place[3 * t + 2],
                };
                foreach (var node in new[] { face.A, face.B, face.C })
                    sums[node] += smooth[t] * area[t];
                work.Push(face);
            }
            foreach (var sum in sums)
                Normal.Add(sum.LengthSquared() > 0 ? Vector3.Normalize(sum) : Vector3.UnitY);

            // Whether an edge is cut depends on its length alone, so both triangles beside it agree.
            var step = Math.Max(NodeStep, 25 * Texel);
            var middles = new Dictionary<(int, int), int>();
            var next = points.Length;
            var middlePoints = new Dictionary<(int, int), int>();
            int Middle(int a, int b)
            {
                var key = a < b ? (a, b) : (b, a);
                if (middles.TryGetValue(key, out var node))
                    return node;
                middles[key] = node = Position.Count;
                Position.Add((Position[a] + Position[b]) / 2);
                var normal = Normal[a] + Normal[b];
                Normal.Add(normal.LengthSquared() > 1e-6f ? Vector3.Normalize(normal) : Normal[a]);
                var ends = Point[a] < Point[b] ? (Point[a], Point[b]) : (Point[b], Point[a]);
                if (!middlePoints.TryGetValue(ends, out var point))
                    middlePoints[ends] = point = next++;
                Point.Add(point);
                return node;
            }
            bool Long(int a, int b) => (Position[a] - Position[b]).LengthSquared() > step * step;
            while (work.Count > 0)
            {
                var f = work.Pop();
                // Turn it until the longest edge is first.
                float ab = (Position[f.A] - Position[f.B]).LengthSquared(), bc = (Position[f.B] - Position[f.C]).LengthSquared(), ca = (Position[f.C] - Position[f.A]).LengthSquared();
                bool l1 = Long(f.A, f.B), l2 = Long(f.B, f.C), l3 = Long(f.C, f.A);
                if (!l1 && !l2 && !l3)
                {
                    Faces.Add(f);
                    continue;
                }
                if (l1 && l2 && l3)
                {
                    int m1 = Middle(f.A, f.B), m2 = Middle(f.B, f.C), m3 = Middle(f.C, f.A);
                    Vector2 u1 = (f.Ua + f.Ub) / 2, u2 = (f.Ub + f.Uc) / 2, u3 = (f.Uc + f.Ua) / 2;
                    Push(f.A, m1, m3, f.Ua, u1, u3);
                    Push(m1, f.B, m2, u1, f.Ub, u2);
                    Push(m3, m2, f.C, u3, u2, f.Uc);
                    Push(m1, m2, m3, u1, u2, u3);
                }
                else if (ab >= bc && ab >= ca)
                    Halve(f.A, f.B, f.C, f.Ua, f.Ub, f.Uc);
                else if (bc >= ca)
                    Halve(f.B, f.C, f.A, f.Ub, f.Uc, f.Ua);
                else
                    Halve(f.C, f.A, f.B, f.Uc, f.Ua, f.Ub);
            }

            void Halve(int a, int b, int c, Vector2 ua, Vector2 ub, Vector2 uc)
            {
                var m = Middle(a, b);
                Push(a, m, c, ua, (ua + ub) / 2, uc);
                Push(m, b, c, (ua + ub) / 2, ub, uc);
            }

            void Push(int a, int b, int c, Vector2 ua, Vector2 ub, Vector2 uc) => work.Push(new Face { A = a, B = b, C = c, Ua = ua, Ub = ub, Uc = uc });
        }

        public delegate void Pixel(int x, int y, float a, float b, float c);

        /// All pixels whose centre lies in a triangle, with the share of each corner.
        public static void Raster(Vector2 a, Vector2 b, Vector2 c, int width, int height, Pixel set)
        {
            var det = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            if (Math.Abs(det) < 1e-9f)
                return;
            int x0 = Math.Max(0, (int)MathF.Floor(Math.Min(a.X, Math.Min(b.X, c.X)) - 0.5f)), x1 = Math.Min(width - 1, (int)MathF.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X)) - 0.5f));
            int y0 = Math.Max(0, (int)MathF.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y)) - 0.5f)), y1 = Math.Min(height - 1, (int)MathF.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y)) - 0.5f));
            for (var y = y0; y <= y1; y++)
                for (var x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f - a.X, py = y + 0.5f - a.Y;
                    var v = (px * (c.Y - a.Y) - (c.X - a.X) * py) / det;
                    var w = ((b.X - a.X) * py - px * (b.Y - a.Y)) / det;
                    if (v >= -1e-4f && w >= -1e-4f && v + w <= 1.0001f)
                        set(x, y, 1 - v - w, v, w);
                }
        }
    }
}
