using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Vistara.Core
{
    /// Finds rooms in a mesh when the device could not. One storey, a flat floor and ceiling, walls at right angles.
    /// Doors and windows stay unknown. Without a ceiling in the scan, rooms joined by an open door become one.
    static class RoomFinder
    {
        const float Cell = 0.05f;

        public static IReadOnlyList<Room> Find(Surface surface, Vector3[] normals)
        {
            var up = Peaks(t => normals[t].Y > 0.9f, t => surface.Centers[t].Y, 1);
            if (up.Count == 0)
                return Array.Empty<Room>();
            var level = up.Where(p => p.area >= up.Max(q => q.area) * 0.3f).Min(p => p.at);
            var down = Peaks(t => normals[t].Y < -0.9f && surface.Centers[t].Y > level + 1.8f, t => surface.Centers[t].Y, 1);
            var top = down.Count == 0 ? (float?)null : down.OrderByDescending(p => p.area).First().at;

            // The ceiling shows where a room ends, also over a door. But photos often show little of it, and then the floor and what stands on it count too.
            var turn = Direction();
            var cells = top == null ? new HashSet<(int, int)>() : Cells(t => normals[t].Y < -0.7f && Math.Abs(surface.Centers[t].Y - top.Value) < 0.15f);
            var below = Cells(t => normals[t].Y > 0.7f && (top == null || surface.Centers[t].Y < top.Value - 0.3f));
            if (cells.Count < below.Count * 0.6)
                cells.UnionWith(below);
            var height = (top ?? surface.Centers.Max(c => c.Y)) - level;
            return Regions(cells).Where(r => r.Count * Cell * Cell > 1).Select(Outline).Where(r => r != null).Select(r => r!).ToArray();

            HashSet<(int, int)> Cells(Func<int, bool> wanted)
            {
                var found = new HashSet<(int, int)>();
                for (var t = 0; t < surface.Count; t++)
                    if (wanted(t))
                    {
                        found.Add(At(Turned(surface.Centers[t])));
                        for (var k = 0; k < 3; k++)
                            found.Add(At(Turned(surface.Vertices[surface.Corners[t * 3 + k]])));
                    }
                return found;
            }

            Vector2 Turned(Vector3 p) => new Vector2((float)(Math.Cos(turn) * p.X - Math.Sin(turn) * p.Z), (float)(Math.Sin(turn) * p.X + Math.Cos(turn) * p.Z));

            static (int, int) At(Vector2 p) => ((int)Math.Floor(p.X / Cell), (int)Math.Floor(p.Y / Cell));

            // The direction most walls share, up to a quarter turn.
            double Direction()
            {
                double x = 0, y = 0;
                for (var t = 0; t < surface.Count; t++)
                    if (Math.Abs(normals[t].Y) < 0.2f)
                    {
                        var angle = Math.Atan2(normals[t].X, normals[t].Z) * 4;
                        (x, y) = (x + surface.Areas[t] * Math.Cos(angle), y + surface.Areas[t] * Math.Sin(angle));
                    }
                return Math.Atan2(y, x) / 4;
            }

            // Places along a line where many triangles lie in one plane, at least 15 cm apart.
            List<(float at, float area)> Peaks(Func<int, bool> wanted, Func<int, float> place, float least)
            {
                var bins = new Dictionary<int, float>();
                for (var t = 0; t < surface.Count; t++)
                    if (wanted(t))
                    {
                        var bin = (int)Math.Round(place(t) * 100);
                        bins[bin] = (bins.TryGetValue(bin, out var a) ? a : 0) + surface.Areas[t];
                    }
                float Bin(int i) => bins.TryGetValue(i, out var a) ? a : 0;
                var peaks = new List<(float at, float area)>();
                foreach (var (bin, area) in bins.Keys.Select(b => (b, Enumerable.Range(b - 3, 7).Sum(Bin))).OrderByDescending(p => p.Item2))
                {
                    if (area < least || peaks.Any(p => Math.Abs(p.at - bin / 100f) < 0.15f))
                        continue;
                    peaks.Add((Enumerable.Range(bin - 3, 7).Sum(i => i * Bin(i)) / area / 100, area));
                }
                return peaks;
            }

            Room? Outline(HashSet<(int x, int z)> region)
            {
                var (x0, x1) = (region.Min(c => c.x) * Cell, (region.Max(c => c.x) + 1) * Cell);
                var (z0, z1) = (region.Min(c => c.z) * Cell, (region.Max(c => c.z) + 1) * Cell);
                var (xs, zs) = (Lines(false, x0, x1, z0, z1), Lines(true, z0, z1, x0, x1));
                // Walls cut the plan into rectangles. Those with ceiling belong to the room.
                var covered = new int[xs.Count, zs.Count];
                foreach (var (x, z) in region)
                {
                    var (i, j) = (xs.FindLastIndex(v => v <= (x + 0.5f) * Cell), zs.FindLastIndex(v => v <= (z + 0.5f) * Cell));
                    if (i >= 0 && j >= 0)
                        covered[i, j]++;
                }
                bool In(int i, int j) => i >= 0 && j >= 0 && i < xs.Count - 1 && j < zs.Count - 1
                    && covered[i, j] * Cell * Cell > (xs[i + 1] - xs[i]) * (zs[j + 1] - zs[j]) / 2;
                var next = new Dictionary<(int, int), List<(int x, int z)>>();
                void Edge((int, int) from, (int, int) to)
                {
                    if (!next.TryGetValue(from, out var list))
                        next[from] = list = new List<(int, int)>();
                    list.Add(to);
                }
                for (var i = 0; i < xs.Count - 1; i++)
                    for (var j = 0; j < zs.Count - 1; j++)
                        if (In(i, j))
                        {
                            if (!In(i, j - 1))
                                Edge((i, j), (i + 1, j));
                            if (!In(i + 1, j))
                                Edge((i + 1, j), (i + 1, j + 1));
                            if (!In(i, j + 1))
                                Edge((i + 1, j + 1), (i, j + 1));
                            if (!In(i - 1, j))
                                Edge((i, j + 1), (i, j));
                        }
                var outline = new List<Vec2>();
                while (next.Count > 0)
                {
                    var loop = new List<(int x, int z)>();
                    for (var at = next.Keys.First(); next.TryGetValue(at, out var ways);)
                    {
                        loop.Add(at);
                        var to = ways[ways.Count - 1];
                        ways.RemoveAt(ways.Count - 1);
                        if (ways.Count == 0)
                            next.Remove(at);
                        at = to;
                    }
                    var n = loop.Count;
                    var corners = loop.Where((c, i) => loop[(i + n - 1) % n].x == c.x != (loop[(i + 1) % n].x == c.x))
                        .Select(c => Back(xs[c.x], zs[c.z])).ToList();
                    if (Area(corners) > Area(outline))
                        outline = corners;
                }
                if (Area(outline) < 1)
                    return null;
                return new Room
                {
                    Id = Part.NewId(),
                    Floor = outline,
                    Level = level,
                    Height = height,
                    Walls = outline.Select((c, i) => new Wall { Start = c, End = outline[(i + 1) % outline.Count] }).ToArray(),
                };
            }

            Vec2 Back(float x, float z) => new Vec2(Math.Cos(turn) * x + Math.Sin(turn) * z, -Math.Sin(turn) * x + Math.Cos(turn) * z);

            static double Area(List<Vec2> c) => Math.Abs(c.Select((a, i) => a.X * c[(i + 1) % c.Count].Y - c[(i + 1) % c.Count].X * a.Y).Sum()) / 2;

            // Walls across one direction. Where the scan is open, the room ends with its floor or ceiling.
            List<float> Lines(bool alongX, float from, float to, float sideFrom, float sideTo)
            {
                var direction = alongX ? new Vector2(0, 1) : new Vector2(1, 0);
                // One facing at a time: the back of a wall in the next room is only 10 cm away.
                var lines = new[] { 1, -1 }.SelectMany(facing => Peaks(t =>
                {
                    if (Math.Abs(normals[t].Y) > 0.3f || Vector2.Dot(Turned(normals[t]), direction) * facing < 0.95f)
                        return false;
                    var p = Turned(surface.Centers[t]);
                    var (place, side) = alongX ? (p.Y, p.X) : (p.X, p.Y);
                    return place > from - 0.06f && place < to + 0.06f && side > sideFrom - 0.1f && side < sideTo + 0.1f;
                }, t => Vector2.Dot(Turned(surface.Centers[t]), direction), 0.6f)).Select(p => p.at).ToList();
                foreach (var end in new[] { from, to })
                    if (!lines.Any(l => Math.Abs(l - end) < 0.12f))
                        lines.Add(end);
                lines.Sort();
                return lines;
            }
        }

        static IEnumerable<HashSet<(int x, int z)>> Regions(HashSet<(int x, int z)> cells)
        {
            while (cells.Count > 0)
            {
                var region = new HashSet<(int x, int z)>();
                var open = new Stack<(int x, int z)>();
                open.Push(cells.First());
                while (open.Count > 0)
                {
                    var c = open.Pop();
                    if (!cells.Remove(c))
                        continue;
                    region.Add(c);
                    for (var dx = -1; dx <= 1; dx++)
                        for (var dz = -1; dz <= 1; dz++)
                            open.Push((c.x + dx, c.z + dz));
                }
                yield return region;
            }
        }
    }
}
