using System;
using System.Collections.Generic;
using System.Numerics;

namespace Vistara.Core
{
    /// Takes triangles away where they are missed least. Every corner that stays keeps its place and its place in the texture:
    /// one end of an edge moves onto the other one, and the quadrics of Garland and Heckbert say what that costs.
    /// Borders and seams of the texture only shrink along themselves. If that does not get far enough, the texture may be pulled a little.
    sealed class Simplifier
    {
        /// Corners at the same place have the same point. The key says which of them are the same corner: the material and the place in the texture.
        readonly List<int> pointOf = new List<int>();
        readonly List<Vector2> uvs = new List<Vector2>();
        readonly Vector3[] places;
        /// Of each corner, as every one has its own place in the texture.
        readonly List<Quadric> costs = new List<Quadric>();
        /// How far a part of the texture reaches on the surface.
        float scale;
        int[] corners;
        int[] materials;

        // Around each point, made again for each pass.
        int[] first = Array.Empty<int>();
        int[] around = Array.Empty<int>();
        readonly byte[] kinds;

        const byte Free = 0, Border = 1, Seam = 2, Fixed = 3;

        public Simplifier(Vector3[] positions, Vector2[] texture, int[] triangles, int[] materialOfTriangle)
        {
            var points = new Dictionary<Vector3, int>();
            var known = new Dictionary<(int, Vector2, int), int>();
            var found = new List<Vector3>();
            corners = new int[triangles.Length];
            for (var i = 0; i < triangles.Length; i++)
            {
                var place = positions[triangles[i]];
                if (!points.TryGetValue(place, out var point))
                {
                    points[place] = point = found.Count;
                    found.Add(place);
                }
                var key = (point, texture[triangles[i]], materialOfTriangle[i / 3]);
                if (!known.TryGetValue(key, out var corner))
                {
                    known[key] = corner = pointOf.Count;
                    pointOf.Add(point);
                    uvs.Add(key.Item2);
                }
                corners[i] = corner;
            }
            materials = (int[])materialOfTriangle.Clone();
            places = found.ToArray();
            kinds = new byte[places.Length];
        }

        public int Count => corners.Length / 3;

        /// A mesh without texture and with at most so many triangles. The classes go.
        public static Mesh Lighter(Mesh mesh, int most)
        {
            if (mesh.Triangles.Length / 3 <= most)
                return mesh;
            var points = Surface.Points(mesh);
            var simple = new Simplifier(points, new Vector2[points.Length], mesh.Triangles, new int[mesh.Triangles.Length / 3]);
            simple.Run(most);
            // Only the corners that are left.
            var numbers = new Dictionary<int, int>();
            var positions = new List<float>();
            var triangles = Array.ConvertAll(simple.Corners, corner =>
            {
                if (!numbers.TryGetValue(simple.PointOf(corner), out var number))
                {
                    numbers[simple.PointOf(corner)] = number = numbers.Count;
                    var place = simple.PlaceOf(corner);
                    positions.AddRange(new[] { place.X, place.Y, place.Z });
                }
                return number;
            });
            return new Mesh(positions.ToArray(), triangles);
        }
        public int[] Corners => corners;
        public int[] Materials => materials;
        public Vector3 PlaceOf(int corner) => places[pointOf[corner]];
        public Vector2 UvOf(int corner) => uvs[corner];
        /// Corners with the same number are at the same place.
        public int PointOf(int corner) => pointOf[corner];

        public void Run(int target)
        {
            Clean();
            Prepare();
            Measure();
            // The cheap edges can be just those that would fold something. Then any price will do, and after that a pulled texture.
            foreach (var (any, pulls) in new[] { (false, false), (true, false), (false, true), (true, true) })
                while (Count > target)
                {
                    var before = Count;
                    Pass(target, any, pulls);
                    Prepare();
                    if (before - Count < Math.Min(before * 0.01, (before - target) * 0.1))
                        break;
                }
        }

        /// Without triangles that are only a line.
        void Clean()
        {
            var n = 0;
            for (var t = 0; t < materials.Length; t++)
            {
                var (a, b, c) = (corners[t * 3], corners[t * 3 + 1], corners[t * 3 + 2]);
                if (pointOf[a] == pointOf[b] || pointOf[b] == pointOf[c] || pointOf[c] == pointOf[a])
                    continue;
                (corners[n * 3], corners[n * 3 + 1], corners[n * 3 + 2], materials[n]) = (a, b, c, materials[t]);
                n++;
            }
            Array.Resize(ref corners, n * 3);
            Array.Resize(ref materials, n);
        }

        void Prepare()
        {
            first = new int[places.Length + 1];
            foreach (var corner in corners)
                first[pointOf[corner] + 1]++;
            for (var p = 0; p < places.Length; p++)
                first[p + 1] += first[p];
            around = new int[corners.Length];
            var next = (int[])first.Clone();
            for (var i = 0; i < corners.Length; i++)
                around[next[pointOf[corners[i]]]++] = i;

            var borders = new int[places.Length];
            var seams = new int[places.Length];
            for (var i = 0; i < corners.Length; i++)
            {
                var (a, b) = (corners[i], corners[Surface.Next(i)]);
                var kind = Edge(a, b);
                if (kind == Free)
                    continue;
                var count = kind == Seam ? seams : borders;
                // A border has the edge once, a seam once from each side.
                var by = kind == Seam ? 1 : 2;
                count[pointOf[a]] += by;
                count[pointOf[b]] += by;
                if (kind == Fixed)
                    borders[pointOf[a]] = borders[pointOf[b]] = 1000;
            }
            for (var p = 0; p < places.Length; p++)
                kinds[p] = (borders[p], seams[p]) switch { (0, 0) => Free, (4, 0) => Border, (0, 4) => Seam, _ => Fixed };
        }

        /// What is on the other side of an edge.
        byte Edge(int a, int b)
        {
            var (from, to) = (pointOf[a], pointOf[b]);
            var (others, same) = (0, 0);
            var kind = Border;
            for (var k = first[to]; k < first[to + 1]; k++)
            {
                var i = around[k];
                var other = corners[Surface.Next(i)];
                if (pointOf[other] != from)
                    continue;
                others++;
                kind = corners[i] == b && other == a ? Free : Seam;
            }
            for (var k = first[from]; k < first[from + 1]; k++)
                if (pointOf[corners[Surface.Next(around[k])]] == to)
                    same++;
            return others > 1 || same > 1 ? Fixed : kind;
        }

        Point At(int corner)
        {
            var (place, uv) = (PlaceOf(corner), uvs[corner] * scale);
            return new Point(place.X, place.Y, place.Z, uv.X, uv.Y);
        }

        void Add(int corner, in Quadric more)
        {
            var sum = costs[corner];
            sum.Add(more);
            costs[corner] = sum;
        }

        /// What it costs to move a point onto another one, with all of its corners.
        double Price(int a, int b)
        {
            double sum = 0;
            var (one, two) = (-1, -1);
            for (var k = first[a]; k < first[a + 1]; k++)
            {
                var corner = corners[around[k]];
                // Hardly any point has more than 2, and those only wait for the end.
                if (corner == one || corner == two)
                    continue;
                (one, two) = (corner, one);
                var there = Partner(around[k], b);
                sum += costs[corner].At(there >= 0 ? At(there) : new Point(places[b].X, places[b].Y, places[b].Z, uvs[corner].X * scale, uvs[corner].Y * scale));
            }
            return sum;
        }

        /// The corner at b that belongs to the one at i, or -1 if no triangle has both.
        int Partner(int i, int b)
        {
            var (a, corner) = (pointOf[corners[i]], corners[i]);
            for (var k = first[a]; k < first[a + 1]; k++)
            {
                if (corners[around[k]] != corner)
                    continue;
                var next = Surface.Next(around[k]);
                if (pointOf[corners[next]] == b)
                    return corners[next];
                if (pointOf[corners[Surface.Next(next)]] == b)
                    return corners[Surface.Next(next)];
            }
            return -1;
        }

        void Measure()
        {
            double surface = 0, picture = 0;
            for (var t = 0; t < Count; t++)
            {
                var (a, b, c) = (corners[t * 3], corners[t * 3 + 1], corners[t * 3 + 2]);
                var (u, v) = (uvs[b] - uvs[a], uvs[c] - uvs[a]);
                if (u.X * v.Y == u.Y * v.X)
                    continue;
                surface += Vector3.Cross(PlaceOf(b) - PlaceOf(a), PlaceOf(c) - PlaceOf(a)).Length();
                picture += Math.Abs(u.X * v.Y - u.Y * v.X);
            }
            // The eye sees a line of the texture that is off by 2 mm like an edge that is off by 1 mm.
            scale = picture > 0 ? (float)Math.Sqrt(surface / picture) / 2 : 0;
            costs.AddRange(new Quadric[pointOf.Count]);
            for (var t = 0; t < Count; t++)
            {
                var (a, b, c) = (PlaceOf(corners[t * 3]), PlaceOf(corners[t * 3 + 1]), PlaceOf(corners[t * 3 + 2]));
                var cross = Vector3.Cross(b - a, c - a);
                var normal = Surface.Unit(cross);
                var plane = Quadric.Triangle(At(corners[t * 3]), At(corners[t * 3 + 1]), At(corners[t * 3 + 2]), cross.Length() / 2);
                for (var k = 0; k < 3; k++)
                {
                    var i = t * 3 + k;
                    var (from, to) = (corners[i], corners[Surface.Next(i)]);
                    Add(from, plane);
                    var kind = Edge(from, to);
                    if (kind == Free)
                        continue;
                    // A wall on the edge keeps its line.
                    var along = PlaceOf(to) - PlaceOf(from);
                    var wall = Quadric.Plane(Surface.Unit(Vector3.Cross(along, normal)), PlaceOf(from), along.LengthSquared() * (kind == Seam ? 1 : 10));
                    Add(from, wall);
                    Add(to, wall);
                }
            }
        }

        void Pass(int target, bool any, bool pulls)
        {
            var from = new List<int>();
            var to = new List<int>();
            var prices = new List<float>();
            for (var i = 0; i < corners.Length; i++)
            {
                var (a, b) = (pointOf[corners[i]], pointOf[corners[Surface.Next(i)]]);
                var kind = kinds[a] == Free && kinds[b] == Free ? Free : Edge(corners[i], corners[Surface.Next(i)]);
                // Inside, the neighbour has the same edge the other way round.
                if (kind != Border && a > b)
                    continue;
                var (there, back) = (May(a, kind, pulls), May(b, kind, pulls));
                if (!there && !back)
                    continue;
                var (costThere, costBack) = (there ? Price(a, b) : double.MaxValue, back ? Price(b, a) : double.MaxValue);
                // Among equals the short edge goes first, so a flat surface does not get needles.
                var length = Vector3.DistanceSquared(places[a], places[b]) * 1e-6;
                from.Add(costThere <= costBack ? a : b);
                to.Add(costThere <= costBack ? b : a);
                prices.Add((float)(Math.Min(costThere, costBack) + length * length));
            }
            var order = new int[prices.Count];
            for (var i = 0; i < order.Length; i++)
                order[i] = i;
            var sorted = prices.ToArray();
            Array.Sort(sorted, order);

            var wanted = Count - target;
            // Only what is cheap now. After it the rest is measured again.
            var most = any ? float.MaxValue : sorted.Length == 0 ? 0 : sorted[Math.Min(sorted.Length - 1, Math.Max(wanted / 2, 100))] * 1.5f;
            var goes = new int[places.Length];
            for (var p = 0; p < goes.Length; p++)
                goes[p] = p;
            var touched = new bool[places.Length];
            var turns = new Dictionary<int, int>();
            var gone = 0;
            for (var k = 0; k < order.Length && gone < wanted && sorted[k] <= most; k++)
            {
                var (a, b) = (from[order[k]], to[order[k]]);
                if (touched[a] || touched[b] || Flips(a, b, goes))
                    continue;
                touched[a] = touched[b] = true;
                goes[a] = b;
                gone += Map(a, b, turns);
            }
            for (var i = 0; i < corners.Length; i++)
                if (turns.TryGetValue(corners[i], out var now))
                    corners[i] = now;
            Clean();
        }

        bool May(int point, byte edge, bool pulls) => kinds[point] switch
        {
            Free => true,
            Border => edge == Border || (pulls && edge != Fixed),
            Seam => edge == Seam || pulls,
            _ => pulls && edge != Fixed,
        };

        /// A triangle would turn over or fold.
        bool Flips(int a, int b, int[] goes)
        {
            var (old, now) = (places[a], places[b]);
            for (var k = first[a]; k < first[a + 1]; k++)
            {
                var i = around[k];
                var (p, q) = (goes[pointOf[corners[Surface.Next(i)]]], goes[pointOf[corners[Surface.Next(Surface.Next(i))]]]);
                if (p == b || q == b || p == q)
                    continue;
                var (d, e) = (places[p], places[q]);
                var before = Vector3.Cross(d - old, e - old);
                var after = Vector3.Cross(d - now, e - now);
                if (Vector3.Dot(before, after) < 0.25f * before.Length() * after.Length())
                    return true;
            }
            return false;
        }

        /// Which corner at b takes the place of each corner at a. Returns how many triangles vanish.
        int Map(int a, int b, Dictionary<int, int> turns)
        {
            var gone = 0;
            // The triangles at the edge know it.
            for (var k = first[a]; k < first[a + 1]; k++)
            {
                var i = around[k];
                for (var other = Surface.Next(i); other != i; other = Surface.Next(other))
                    if (pointOf[corners[other]] == b)
                    {
                        if (!turns.ContainsKey(corners[i]))
                            Add(corners[other], costs[corners[i]]);
                        turns[corners[i]] = corners[other];
                        gone++;
                    }
            }
            // The others keep their place in the texture, which pulls it.
            for (var k = first[a]; k < first[a + 1]; k++)
            {
                var corner = corners[around[k]];
                if (turns.ContainsKey(corner))
                    continue;
                turns[corner] = pointOf.Count;
                pointOf.Add(b);
                uvs.Add(uvs[corner]);
                costs.Add(costs[corner]);
            }
            return gone;
        }

        /// The sum of squared distances to surfaces in 5 dimensions: the place, and where the texture is there.
        struct Quadric
        {
            // The upper half of a symmetric matrix, a vector and a number.
            double xx, xy, xz, xu, xv, yy, yz, yu, yv, zz, zu, zv, uu, uv, vv, x, y, z, u, v, one;

            /// Everything beside the triangle.
            public static Quadric Triangle(Point a, Point b, Point c, double weight)
            {
                var e = (b - a).Unit();
                var f = c - a;
                f = (f - e * e.Dot(f)).Unit();
                return Beside(a, e, f, weight);
            }

            /// Beside a plane through a point. Only the place counts.
            public static Quadric Plane(Vector3 n, Vector3 on, double weight)
            {
                double w = -Vector3.Dot(n, on);
                var q = new Quadric { one = w * w * weight };
                (q.xx, q.xy, q.xz) = (n.X * n.X * weight, n.X * n.Y * weight, n.X * n.Z * weight);
                (q.yy, q.yz, q.zz) = (n.Y * n.Y * weight, n.Y * n.Z * weight, n.Z * n.Z * weight);
                (q.x, q.y, q.z) = (n.X * w * weight, n.Y * w * weight, n.Z * w * weight);
                return q;
            }

            static Quadric Beside(Point p, Point e, Point f, double weight)
            {
                double One(double same, double a, double b, double c, double d) => (same - a * b - c * d) * weight;
                var (pe, pf) = (p.Dot(e), p.Dot(f));
                var b = (e * pe + f * pf - p) * weight;
                var q = new Quadric { one = (p.Dot(p) - pe * pe - pf * pf) * weight };
                (q.xx, q.xy, q.xz) = (One(1, e.X, e.X, f.X, f.X), One(0, e.X, e.Y, f.X, f.Y), One(0, e.X, e.Z, f.X, f.Z));
                (q.xu, q.xv) = (One(0, e.X, e.U, f.X, f.U), One(0, e.X, e.V, f.X, f.V));
                (q.yy, q.yz) = (One(1, e.Y, e.Y, f.Y, f.Y), One(0, e.Y, e.Z, f.Y, f.Z));
                (q.yu, q.yv) = (One(0, e.Y, e.U, f.Y, f.U), One(0, e.Y, e.V, f.Y, f.V));
                (q.zz, q.zu, q.zv) = (One(1, e.Z, e.Z, f.Z, f.Z), One(0, e.Z, e.U, f.Z, f.U), One(0, e.Z, e.V, f.Z, f.V));
                (q.uu, q.uv, q.vv) = (One(1, e.U, e.U, f.U, f.U), One(0, e.U, e.V, f.U, f.V), One(1, e.V, e.V, f.V, f.V));
                (q.x, q.y, q.z, q.u, q.v) = (b.X, b.Y, b.Z, b.U, b.V);
                return q;
            }

            public void Add(in Quadric q)
            {
                xx += q.xx; xy += q.xy; xz += q.xz; xu += q.xu; xv += q.xv;
                yy += q.yy; yz += q.yz; yu += q.yu; yv += q.yv;
                zz += q.zz; zu += q.zu; zv += q.zv;
                uu += q.uu; uv += q.uv; vv += q.vv;
                x += q.x; y += q.y; z += q.z; u += q.u; v += q.v;
                one += q.one;
            }

            public double At(Point p) => Math.Abs(
                p.X * (xx * p.X + 2 * (xy * p.Y + xz * p.Z + xu * p.U + xv * p.V + x))
                + p.Y * (yy * p.Y + 2 * (yz * p.Z + yu * p.U + yv * p.V + y))
                + p.Z * (zz * p.Z + 2 * (zu * p.U + zv * p.V + z))
                + p.U * (uu * p.U + 2 * (uv * p.V + u)) + p.V * (vv * p.V + 2 * v) + one);
        }

        readonly struct Point
        {
            public readonly double X, Y, Z, U, V;
            public Point(double x, double y, double z, double u, double v) => (X, Y, Z, U, V) = (x, y, z, u, v);
            public static Point operator -(Point a, Point b) => new Point(a.X - b.X, a.Y - b.Y, a.Z - b.Z, a.U - b.U, a.V - b.V);
            public static Point operator +(Point a, Point b) => new Point(a.X + b.X, a.Y + b.Y, a.Z + b.Z, a.U + b.U, a.V + b.V);
            public static Point operator *(Point a, double by) => new Point(a.X * by, a.Y * by, a.Z * by, a.U * by, a.V * by);
            public double Dot(Point b) => X * b.X + Y * b.Y + Z * b.Z + U * b.U + V * b.V;
            public Point Unit() => Dot(this) is var d && d > 1e-30 ? this * (1 / Math.Sqrt(d)) : default;
        }
    }
}