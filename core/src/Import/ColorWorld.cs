using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vistara.Core
{
    /// All surfaces of the scan, to ask what a ray meets first.
    sealed class ColorWorld
    {
        const int Leaf = 4;
        readonly Vector3[] corner, edge1, edge2;
        readonly int[] ids;
        readonly Node[] tree;
        int nodes;

        /// 32 bytes, so that 2 of them come from memory at once.
        struct Node
        {
            public Vector3 Low;
            /// Inner node: the left child is the next node, this is the right one. Leaf: the first triangle.
            public int Next;
            public Vector3 High;
            public int Count;
        }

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
            tree = new Node[2 * n + 1];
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
                (tree[node].Low, tree[node].High) = (min, max);
                var size = cmax - cmin;
                if (to - from <= Leaf || Math.Max(size.X, Math.Max(size.Y, size.Z)) <= 0)
                {
                    (tree[node].Next, tree[node].Count) = (from, to - from);
                    return;
                }
                var split = Split(from, to, cmin, size);
                // Very uneven parts would make the tree, and this recursion, deep.
                if (split - from < (to - from) / 32 || to - split < (to - from) / 32)
                {
                    var axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
                    var keys = new float[to - from];
                    for (var i = 0; i < keys.Length; i++)
                        keys[i] = Part(centers[ids[from + i]], axis);
                    var part = new int[keys.Length];
                    Array.Copy(ids, from, part, 0, part.Length);
                    Array.Sort(keys, part);
                    Array.Copy(part, 0, ids, from, part.Length);
                    split = (from + to) / 2;
                }
                Build(from, split);
                tree[node].Next = nodes;
                Build(split, to);
            }

            // Where rays have the least to do: large boxes with few triangles.
            int Split(int from, int to, Vector3 cmin, Vector3 size)
            {
                const int bins = 12;
                var (bestCost, bestAxis, bestBin) = (float.MaxValue, 0, 0);
                Span<int> number = stackalloc int[bins];
                Span<Vector3> min = stackalloc Vector3[bins], max = stackalloc Vector3[bins];
                Span<float> right = stackalloc float[bins];
                for (var axis = 0; axis < 3; axis++)
                {
                    var wide = Part(size, axis);
                    if (wide <= 0)
                        continue;
                    number.Clear();
                    min.Fill(new Vector3(float.MaxValue));
                    max.Fill(new Vector3(float.MinValue));
                    for (var i = from; i < to; i++)
                    {
                        var bin = Bin(ids[i], axis, wide);
                        number[bin]++;
                        for (var k = 0; k < 3; k++)
                        {
                            var p = points[triangles[3 * ids[i] + k]];
                            (min[bin], max[bin]) = (Vector3.Min(min[bin], p), Vector3.Max(max[bin], p));
                        }
                    }
                    Vector3 a = new Vector3(float.MaxValue), b = -a;
                    var n = 0;
                    for (var bin = bins - 1; bin > 0; bin--)
                    {
                        (a, b, n) = (Vector3.Min(a, min[bin]), Vector3.Max(b, max[bin]), n + number[bin]);
                        right[bin] = n == 0 ? 0 : n * Area(b - a);
                    }
                    (a, b, n) = (new Vector3(float.MaxValue), new Vector3(float.MinValue), 0);
                    for (var bin = 0; bin < bins - 1; bin++)
                    {
                        (a, b, n) = (Vector3.Min(a, min[bin]), Vector3.Max(b, max[bin]), n + number[bin]);
                        var cost = (n == 0 ? 0 : n * Area(b - a)) + right[bin + 1];
                        if (n > 0 && n < to - from && cost < bestCost)
                            (bestCost, bestAxis, bestBin) = (cost, axis, bin);
                    }
                }
                if (bestCost == float.MaxValue)
                    return from;
                var split = from;
                for (var i = from; i < to; i++)
                    if (Bin(ids[i], bestAxis, Part(size, bestAxis)) <= bestBin)
                    {
                        (ids[i], ids[split]) = (ids[split], ids[i]);
                        split++;
                    }
                return split;

                int Bin(int triangle, int axis, float wide) => Math.Min(bins - 1, (int)(Part(centers[triangle] - cmin, axis) / wide * bins));
                static float Area(Vector3 d) => d.X * d.Y + d.Y * d.Z + d.Z * d.X;
            }
        }

        static float Part(Vector3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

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
            if (Enter(tree[0], origin, inverse, distance) == float.MaxValue)
                return best;
            while (true)
            {
                ref readonly var here = ref tree[node];
                if (here.Count > 0)
                {
                    for (int i = here.Next, end = i + here.Count; i < end; i++)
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
                    int left = node + 1, right = here.Next;
                    float a = Enter(tree[left], origin, inverse, distance), b = Enter(tree[right], origin, inverse, distance);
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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static float Enter(in Node node, Vector3 origin, Vector3 inverse, float far)
        {
            var a = (node.Low - origin) * inverse;
            var b = (node.High - origin) * inverse;
            Vector3 min = Vector3.Min(a, b), max = Vector3.Max(a, b);
            var near = Math.Max(min.X, Math.Max(min.Y, min.Z));
            var end = Math.Min(max.X, Math.Min(max.Y, max.Z));
            return end >= 0 && near <= end && near < far ? near : float.MaxValue;
        }
    }
}
