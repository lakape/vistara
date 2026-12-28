using System;
using System.Collections.Generic;
using System.Numerics;

namespace Vistara.Core
{
    /// All surfaces of the scan, to ask what a ray meets first.
    sealed class ColorWorld
    {
        const int Leaf = 4;
        readonly Vector3[] corner, edge1, edge2;
        readonly int[] ids;
        readonly Vector3[] low, high;
        /// Inner node: the left child is the next node, this is the right one. Leaf: the first triangle.
        readonly int[] next, count;
        int nodes;

        public ColorWorld(IReadOnlyList<Vector3> points, IReadOnlyList<int> triangles)
        {
            var n = triangles.Count / 3;
            ids = new int[n];
            var centers = new Vector3[n];
            for (var i = 0; i < n; i++)
            {
                ids[i] = i;
                centers[i] = (points[triangles[3 * i]] + points[triangles[3 * i + 1]] + points[triangles[3 * i + 2]]) / 3;
            }
            (low, high, next, count) = (new Vector3[2 * n + 1], new Vector3[2 * n + 1], new int[2 * n + 1], new int[2 * n + 1]);
            if (n > 0)
                Build(0, n);

            (corner, edge1, edge2) = (new Vector3[n], new Vector3[n], new Vector3[n]);
            for (var i = 0; i < n; i++)
            {
                var a = points[triangles[3 * ids[i]]];
                (corner[i], edge1[i], edge2[i]) = (a, points[triangles[3 * ids[i] + 1]] - a, points[triangles[3 * ids[i] + 2]] - a);
            }

            void Build(int from, int to)
            {
                var node = nodes++;
                Vector3 min = new Vector3(float.MaxValue), max = -min, cmin = min, cmax = max;
                for (var i = from; i < to; i++)
                {
                    for (var k = 0; k < 3; k++)
                    {
                        var p = points[triangles[3 * ids[i] + k]];
                        (min, max) = (Vector3.Min(min, p), Vector3.Max(max, p));
                    }
                    (cmin, cmax) = (Vector3.Min(cmin, centers[ids[i]]), Vector3.Max(cmax, centers[ids[i]]));
                }
                (low[node], high[node]) = (min, max);
                var size = cmax - cmin;
                if (to - from <= Leaf || Math.Max(size.X, Math.Max(size.Y, size.Z)) <= 0)
                {
                    (next[node], count[node]) = (from, to - from);
                    return;
                }
                var axis = size.X >= size.Y && size.X >= size.Z ? Vector3.UnitX : size.Y >= size.Z ? Vector3.UnitY : Vector3.UnitZ;
                var half = Vector3.Dot((cmin + cmax) / 2, axis);
                var split = from;
                for (var i = from; i < to; i++)
                    if (Vector3.Dot(centers[ids[i]], axis) < half)
                    {
                        (ids[i], ids[split]) = (ids[split], ids[i]);
                        split++;
                    }
                // Very uneven parts would make the tree, and this recursion, deep.
                if (split - from < (to - from) / 16 || to - split < (to - from) / 16)
                {
                    var keys = new float[to - from];
                    for (var i = 0; i < keys.Length; i++)
                        keys[i] = Vector3.Dot(centers[ids[from + i]], axis);
                    var part = new int[keys.Length];
                    Array.Copy(ids, from, part, 0, part.Length);
                    Array.Sort(keys, part);
                    Array.Copy(part, 0, ids, from, part.Length);
                    split = (from + to) / 2;
                }
                Build(from, split);
                next[node] = nodes;
                Build(split, to);
            }
        }

        /// The first triangle a ray meets, or -1. Backs closer than skin do not count: the measured surface waves around the real one.
        public int Trace(Vector3 origin, Vector3 direction, float far, out float distance, float skin = 0.1f)
        {
            var best = -1;
            distance = far;
            if (nodes == 0)
                return best;
            static float Turn(float d) => 1 / (Math.Abs(d) < 1e-9f ? 1e-9f : d);
            var inverse = new Vector3(Turn(direction.X), Turn(direction.Y), Turn(direction.Z));
            Span<int> stack = stackalloc int[128];
            var top = 0;
            var node = 0;
            if (Enter(0, origin, inverse, distance) == float.MaxValue)
                return best;
            while (true)
            {
                if (count[node] > 0)
                {
                    for (int i = next[node], end = i + count[node]; i < end; i++)
                    {
                        var p = Vector3.Cross(direction, edge2[i]);
                        var det = Vector3.Dot(edge1[i], p);
                        if (det > -1e-12f && det < 1e-12f)
                            continue;
                        var s = origin - corner[i];
                        var u = Vector3.Dot(s, p) / det;
                        if (u < 0 || u > 1)
                            continue;
                        var q = Vector3.Cross(s, edge1[i]);
                        var v = Vector3.Dot(direction, q) / det;
                        if (v < 0 || u + v > 1)
                            continue;
                        var t = Vector3.Dot(edge2[i], q) / det;
                        if (t > 0 && t < distance && (det > 0 || t > skin))
                            (distance, best) = (t, ids[i]);
                    }
                }
                else
                {
                    int left = node + 1, right = next[node];
                    float a = Enter(left, origin, inverse, distance), b = Enter(right, origin, inverse, distance);
                    if (a > b)
                        (left, right, a, b) = (right, left, b, a);
                    if (b != float.MaxValue)
                        stack[top++] = right;
                    if (a != float.MaxValue)
                    {
                        node = left;
                        continue;
                    }
                }
                if (top == 0)
                    return best;
                node = stack[--top];
            }
        }

        float Enter(int node, Vector3 origin, Vector3 inverse, float far)
        {
            var a = (low[node] - origin) * inverse;
            var b = (high[node] - origin) * inverse;
            Vector3 min = Vector3.Min(a, b), max = Vector3.Max(a, b);
            var near = Math.Max(min.X, Math.Max(min.Y, min.Z));
            var end = Math.Min(max.X, Math.Min(max.Y, max.Z));
            return end >= 0 && near <= end && near < far ? near : float.MaxValue;
        }
    }
}
