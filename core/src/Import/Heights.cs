using System;
using System.Collections.Generic;
using System.Linq;

namespace Vistara.Core
{
    /// Photos do not say what is a piece of furniture, and in a home everything touches something. Seen from above, a piece has about the same height
    /// everywhere, and the next one has another: that is where they are cut apart.
    static class Heights
    {
        const float Cell = 0.05f;
        /// A step in height that a piece can have within itself, from one cell to the next.
        const float Step = 0.12f;
        /// What is smaller than this from above belongs to what it stands on or at, however high it is.
        const float Crumb = 0.06f;
        /// Up to this size and height it does as well: books on a chest of drawers, a pillow, the head of a bed.
        const float Thing = 0.3f, Low = 0.45f;
        /// Something narrow like the back of a chair or the head of a bed may stand out more, but not as much as a curtain beside a table.
        const float Narrow = 0.18f, Back = 0.7f;

        sealed class Area
        {
            public readonly List<(int, int)> Cells = new List<(int, int)>();
            public float Height;
            public readonly Dictionary<int, int> Borders = new Dictionary<int, int>();
            public float Size => Cells.Count * Cell * Cell;
            /// About how wide it is where it is narrow.
            public float Width(int edges) => edges == 0 ? float.MaxValue : 2 * Size / (edges * Cell);
        }

        /// Cuts the pieces with the numbers below count and returns how many there are then.
        public static int Part(Surface surface, int[] owner, int count)
        {
            var tops = new Dictionary<(int, int), float>[count];
            for (var i = 0; i < count; i++)
                tops[i] = new Dictionary<(int, int), float>();
            for (var t = 0; t < owner.Length; t++)
                if (owner[t] >= 0 && At(surface, t) is var at && (!tops[owner[t]].TryGetValue(at, out var top) || top < surface.Centers[t].Y))
                    tops[owner[t]][at] = surface.Centers[t].Y;

            var next = count;
            var number = new Dictionary<(int, int), int>[count];
            for (var i = 0; i < count; i++)
            {
                number[i] = new Dictionary<(int, int), int>();
                var areas = Merge(Grow(tops[i]));
                for (var a = 0; a < areas.Count; a++)
                {
                    var own = a == 0 ? i : next++;
                    foreach (var cell in areas[a].Cells)
                        number[i][cell] = own;
                }
            }
            for (var t = 0; t < owner.Length; t++)
                if (owner[t] >= 0)
                    owner[t] = number[owner[t]][At(surface, t)];
            return next;
        }

        static (int, int) At(Surface surface, int t) => ((int)Math.Floor(surface.Centers[t].X / Cell), (int)Math.Floor(surface.Centers[t].Z / Cell));

        static IEnumerable<(int, int)> Around((int x, int z) c) => new[] { (c.x + 1, c.z), (c.x - 1, c.z), (c.x, c.z + 1), (c.x, c.z - 1) };

        /// Cells side by side with about the same height.
        static List<Area> Grow(Dictionary<(int, int), float> tops)
        {
            var known = new HashSet<(int, int)>();
            var areas = new List<Area>();
            foreach (var first in tops.Keys.OrderByDescending(c => tops[c]).ThenBy(c => c))
            {
                if (!known.Add(first))
                    continue;
                var area = new Area();
                var open = new Queue<(int, int)>();
                open.Enqueue(first);
                while (open.Count > 0)
                {
                    var cell = open.Dequeue();
                    area.Cells.Add(cell);
                    foreach (var to in Around(cell))
                        if (tops.TryGetValue(to, out var top) && Math.Abs(top - tops[cell]) < Step && known.Add(to))
                            open.Enqueue(to);
                }
                area.Height = area.Cells.Select(c => tops[c]).OrderBy(h => h).ElementAt(area.Cells.Count / 2);
                areas.Add(area);
            }
            return areas;
        }

        /// The smallest first joins the neighbour with the longest border. The largest that is left comes first.
        static List<Area> Merge(List<Area> areas)
        {
            var of = new Dictionary<(int, int), int>();
            for (var a = 0; a < areas.Count; a++)
                foreach (var cell in areas[a].Cells)
                    of[cell] = a;
            var edges = new int[areas.Count];
            foreach (var (cell, a) in of)
                foreach (var to in Around(cell))
                    if (!of.TryGetValue(to, out var b))
                        edges[a]++;
                    else if (a != b)
                    {
                        edges[a]++;
                        areas[a].Borders[b] = areas[a].Borders.TryGetValue(b, out var n) ? n + 1 : 1;
                    }
            var left = new HashSet<int>(Enumerable.Range(0, areas.Count));
            for (var isDone = false; !isDone;)
            {
                isDone = true;
                foreach (var a in left.OrderBy(a => areas[a].Cells.Count).ThenBy(a => a))
                {
                    var area = areas[a];
                    // The border says where it belongs, and among those the one that is nearly as high.
                    var into = area.Borders.Where(b => area.Size < Crumb || Joins(area, edges[a], Math.Abs(areas[b.Key].Height - area.Height)))
                        .OrderByDescending(b => b.Value / (0.3f + Math.Abs(areas[b.Key].Height - area.Height))).Select(b => (int?)b.Key).FirstOrDefault();
                    if (!(into is { } to))
                        continue;
                    areas[to].Cells.AddRange(area.Cells);
                    edges[to] += edges[a] - 2 * area.Borders[to];
                    foreach (var (other, n) in area.Borders)
                    {
                        areas[other].Borders.Remove(a);
                        if (other == to)
                            continue;
                        areas[to].Borders[other] = areas[to].Borders.TryGetValue(other, out var m) ? m + n : n;
                        areas[other].Borders[to] = areas[to].Borders[other];
                    }
                    left.Remove(a);
                    isDone = false;
                    break;
                }
            }
            return left.Select(a => areas[a]).OrderByDescending(a => a.Cells.Count).ToList();
        }

        static bool Joins(Area area, int edges, float apart) => area.Size < Thing && apart < Low || area.Width(edges) < Narrow && apart < Back;
    }
}