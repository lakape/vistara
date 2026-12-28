using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;

namespace Vistara.Core
{
    /// The triangles of a scan with their neighbours. Half-edge h runs from Corners[h] to Corners[Next(h)] in triangle h / 3.
    sealed class Surface
    {
        public readonly Vector3[] Vertices;
        public readonly int[] Corners;
        /// The same edge in the neighbouring triangle, or -1 at a border.
        public readonly int[] Twins;
        public readonly Vector3[] Centers;
        public readonly Vector3[] Normals;
        public readonly float[] Areas;

        public Surface(Vector3[] vertices, int[] corners)
        {
            (Vertices, Corners) = (vertices, corners);
            Twins = FindTwins(vertices.Length, corners);
            var count = corners.Length / 3;
            var (centers, normals, areas) = (new Vector3[count], new Vector3[count], new float[count]);
            Parallel.For(0, count, t =>
            {
                var (a, b, c) = (vertices[corners[t * 3]], vertices[corners[t * 3 + 1]], vertices[corners[t * 3 + 2]]);
                var cross = Vector3.Cross(b - a, c - a);
                centers[t] = (a + b + c) / 3;
                normals[t] = Unit(cross);
                areas[t] = cross.Length() / 2;
            });
            (Centers, Normals, Areas) = (centers, normals, areas);
        }

        public int Count => Areas.Length;

        public static int Next(int h) => h % 3 == 2 ? h - 2 : h + 1;

        public static Vector3 Unit(Vector3 v)
        {
            var length = v.Length();
            return length > 1e-12f ? v / length : Vector3.Zero;
        }

        public static Vector3[] Points(Mesh mesh)
        {
            var points = new Vector3[mesh.Positions.Length / 3];
            for (var i = 0; i < points.Length; i++)
                points[i] = new Vector3(mesh.Positions[i * 3], mesh.Positions[i * 3 + 1], mesh.Positions[i * 3 + 2]);
            return points;
        }

        /// Vertices at the same place become one, so that parts written separately are connected.
        public static Surface Weld(Mesh mesh)
        {
            var points = Points(mesh);
            var known = new Dictionary<Vector3, int>(points.Length);
            var same = new int[points.Length];
            for (var i = 0; i < points.Length; i++)
                if (!known.TryGetValue(points[i], out same[i]))
                    known.Add(points[i], same[i] = i);
            var corners = new int[mesh.Triangles.Length];
            for (var i = 0; i < corners.Length; i++)
                corners[i] = same[mesh.Triangles[i]];
            return new Surface(points, corners);
        }

        public static int[] FindTwins(int vertices, IReadOnlyList<int> corners)
        {
            var twins = new int[corners.Count];
            var start = new int[vertices + 1];
            for (var h = 0; h < twins.Length; h++)
            {
                twins[h] = -1;
                start[Math.Min(corners[h], corners[Next(h)]) + 1]++;
            }
            for (var v = 0; v < vertices; v++)
                start[v + 1] += start[v];
            var edges = new int[twins.Length];
            var filled = new int[vertices];
            for (var h = 0; h < twins.Length; h++)
            {
                var v = Math.Min(corners[h], corners[Next(h)]);
                edges[start[v] + filled[v]++] = h;
            }
            for (var v = 0; v < vertices; v++)
                for (var i = start[v]; i < start[v + 1]; i++)
                    for (var j = i + 1; j < start[v + 1] && twins[edges[i]] < 0; j++)
                    {
                        var (g, h) = (edges[i], edges[j]);
                        if (twins[h] < 0 && corners[g] == corners[Next(h)] && corners[h] == corners[Next(g)] && corners[g] != corners[h])
                            (twins[g], twins[h]) = (h, g);
                    }
            return twins;
        }

        /// Normals without the noise of the sensor. Neighbours that point elsewhere count less, so edges survive.
        public Vector3[] SmoothNormals(int rounds)
        {
            var now = Normals;
            for (var round = 0; round < rounds; round++)
            {
                var (before, after) = (now, new Vector3[Count]);
                Parallel.For(0, Count, t =>
                {
                    var sum = before[t] * Areas[t];
                    for (var h = t * 3; h < t * 3 + 3; h++)
                        if (Twins[h] >= 0)
                        {
                            var n = before[Twins[h] / 3];
                            var alike = Math.Max(0, Vector3.Dot(n, before[t]));
                            sum += n * (Areas[Twins[h] / 3] * alike * alike);
                        }
                    after[t] = Unit(sum);
                });
                now = after;
            }
            return now;
        }

        /// Groups of connected triangles that share a value. The number of the group per triangle, and how many there are.
        public (int[] group, int count) Groups(int[] values)
        {
            var group = new int[Count];
            var count = 0;
            var open = new Stack<int>();
            for (var t = 0; t < Count; t++)
            {
                if (group[t] != 0)
                    continue;
                group[t] = ++count;
                open.Push(t);
                while (open.Count > 0)
                {
                    var from = open.Pop();
                    for (var h = from * 3; h < from * 3 + 3; h++)
                    {
                        var to = Twins[h] < 0 ? from : Twins[h] / 3;
                        if (group[to] == 0 && values[to] == values[from])
                        {
                            group[to] = count;
                            open.Push(to);
                        }
                    }
                }
            }
            for (var t = 0; t < Count; t++)
                group[t]--;
            return (group, count);
        }
    }
}
