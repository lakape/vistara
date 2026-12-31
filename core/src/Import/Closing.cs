using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Vistara.Core
{
    /// Cuts a piece out of the scan and closes it: against wall and floor, down to the floor where nobody could see, then every hole.
    sealed class Closing
    {
        /// This close to a wall or the floor the scan rounds the corner off, so the piece is cut there and led straight on.
        const float Cut = 0.02f;
        /// Side of the cells that say how far down the scan has seen.
        const float Cell = 0.05f;
        const float SmallHole = 0.15f;
        /// This far from a border the surface says which way it faces there.
        const float Rim = 0.08f;
        /// A border that swings by less than this counts as straight.
        const float Tooth = 0.05f;
        /// The widest gap in what is led to a wall or the floor that gets closed.
        const float Gap = 0.3f;
        /// What is led on from a narrower place than this would hang down like a thread.
        const float Thread = 0.1f;
        /// A fold of a border that surrounds less than this, in square metres, is none of the outline.
        const float Nothing = 0.01f;

        readonly List<Vector3> points = new List<Vector3>();
        readonly List<bool> touches = new List<bool>();
        List<int> corners = new List<int>();
        List<byte> classes = new List<byte>();

        /// Null if nothing is left in front of the walls, or nothing of it is in a room.
        public static Splitter.Piece? Build(Surface surface, byte[] classes, int[] owner, int[] rooms, List<int> triangles,
            Shell shell, Splitter.Box? box)
        {
            var room = triangles.Where(t => rooms[t] >= 0).GroupBy(t => rooms[t]).OrderByDescending(g => g.Count()).FirstOrDefault();
            if (room == null)
                return null;
            var piece = new Closing();
            var space = shell.Spaces[room.Key];
            piece.Take(surface, classes, owner, triangles);
            piece.Attach(space);
            if (piece.classes.Count == 0)
                return null;
            // Walls first: what then ends at a wall goes down along it.
            foreach (var face in space.Faces.Where(f => f.Class == Shell.Wall).Concat(space.Faces.Where(f => f.Class == Shell.Floor)))
                if (box == null || !box.HasLegs)
                    piece.Lead(face, surface, rooms);
            var turn = piece.Turn(box?.Yaw, space);
            piece.Flatten(turn, space);
            piece.Fill();
            return piece.Finish(turn);
        }

        /// How close to a wall or the floor the scan has seen something, for each cell of it, around the piece.
        Dictionary<(int, int), float> Nearest(Shell.Face face, Surface surface, int[] rooms)
        {
            var (low, high) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
            foreach (var p in points)
                (low, high) = (Vector3.Min(low, p), Vector3.Max(high, p));
            (low, high) = (low - new Vector3(0.15f), high + new Vector3(0.15f));
            if (face.Class == Shell.Floor)
                low.Y = float.MinValue;
            var nearest = new Dictionary<(int, int), float>();
            for (var t = 0; t < rooms.Length; t++)
            {
                var c = surface.Centers[t];
                if (rooms[t] < 0 || c.X < low.X || c.Y < low.Y || c.Z < low.Z || c.X > high.X || c.Y > high.Y || c.Z > high.Z)
                    continue;
                See(c);
                for (var k = 0; k < 3; k++)
                    See(surface.Vertices[surface.Corners[t * 3 + k]]);
            }
            return nearest;

            void See(Vector3 p)
            {
                var d = face.Seen(p);
                if (d > -0.15f && (!nearest.TryGetValue(CellAt(face, p), out var known) || d < known))
                    nearest[CellAt(face, p)] = d;
            }
        }

        static (int, int) CellAt(Shell.Face face, Vector3 p) => face.Class == Shell.Floor
            ? ((int)Math.Floor(p.X / Cell), (int)Math.Floor(p.Z / Cell))
            : ((int)Math.Floor(Vector3.Dot(p, face.Along) / Cell), (int)Math.Floor(p.Y / Cell));

        void Take(Surface surface, byte[] all, int[] owner, List<int> triangles)
        {
            var known = new Dictionary<int, int>();
            foreach (var t in triangles)
            {
                for (var k = 0; k < 3; k++)
                {
                    var v = surface.Corners[t * 3 + k];
                    if (!known.TryGetValue(v, out var own))
                    {
                        known[v] = own = points.Count;
                        points.Add(surface.Vertices[v]);
                        touches.Add(false);
                    }
                    corners.Add(own);
                }
                classes.Add(all[t]);
            }
            foreach (var t in triangles)
                for (var h = t * 3; h < t * 3 + 3; h++)
                    if (surface.Twins[h] >= 0 && owner[surface.Twins[h] / 3] == Splitter.InShell)
                        touches[known[surface.Corners[h]]] = touches[known[surface.Corners[Surface.Next(h)]]] = true;
        }

        /// Ends the piece at each wall, floor and ceiling it touches.
        void Attach(Shell.Space space)
        {
            foreach (var face in space.Faces)
            {
                var cut = CutAt(face);
                var border = new HashSet<int>(cut);
                foreach (var loop in Loops())
                    border.UnionWith(loop);
                for (var v = 0; v < points.Count; v++)
                {
                    var d = face.Seen(points[v]);
                    if (d < -0.15f || !face.Spans(points[v], 0.02f))
                        continue;
                    var given = face.Distance(points[v]);
                    // A side nobody saw ends where it ends. One that the scan joined with the wall goes up to the wall.
                    if (given < 0 || border.Contains(v) && d < (cut.Contains(v) || !touches[v] ? 0.035f : 0.045f))
                        points[v] -= face.Normal * given;
                }
            }
        }

        /// Removes what lies closer than Cut and returns the vertices along the cut.
        HashSet<int> CutAt(Shell.Face face)
        {
            var made = new Dictionary<(int, int), int>();
            var cut = new HashSet<int>();
            var (oldCorners, oldClasses) = (corners, classes);
            (corners, classes) = (new List<int>(oldCorners.Count), new List<byte>(oldClasses.Count));
            for (var t = 0; t < oldClasses.Count; t++)
            {
                var v = new[] { oldCorners[t * 3], oldCorners[t * 3 + 1], oldCorners[t * 3 + 2] };
                var d = v.Select(i => face.Seen(points[i]) - Cut).ToArray();
                if (d.Min() >= 0 || d.Min() < -0.15f || !v.All(i => face.Spans(points[i], 0.02f)))
                {
                    Add(v[0], v[1], v[2], oldClasses[t]);
                    continue;
                }
                var kept = new List<int>();
                for (var k = 0; k < 3; k++)
                {
                    var next = (k + 1) % 3;
                    if (d[k] >= 0)
                        kept.Add(v[k]);
                    if (d[k] >= 0 != d[next] >= 0)
                        kept.Add(Between(v[k], v[next], d[k], d[next]));
                }
                for (var k = 2; k < kept.Count; k++)
                    Add(kept[0], kept[k - 1], kept[k], oldClasses[t]);
            }
            return cut;

            int Between(int a, int b, float da, float db)
            {
                var key = a < b ? (a, b) : (b, a);
                if (!made.TryGetValue(key, out var v))
                {
                    made[key] = v = points.Count;
                    points.Add(Vector3.Lerp(points[a], points[b], da / (da - db)));
                    touches.Add(true);
                    cut.Add(v);
                }
                return v;
            }
        }

        void Add(int a, int b, int c, byte kind)
        {
            if (a == b || b == c || a == c)
                return;
            corners.Add(a);
            corners.Add(b);
            corners.Add(c);
            classes.Add(kind);
        }

        /// The borders of the surface, each in the direction of its triangles.
        List<List<int>> Loops()
        {
            var twins = Surface.FindTwins(points.Count, corners);
            var loops = new List<List<int>>();
            var done = new bool[twins.Length];
            for (var first = 0; first < twins.Length; first++)
            {
                if (twins[first] >= 0 || done[first])
                    continue;
                var loop = new List<int>();
                for (var h = first; !done[h];)
                {
                    done[h] = true;
                    loop.Add(corners[h]);
                    h = Surface.Next(h);
                    while (twins[h] >= 0)
                        h = Surface.Next(twins[h]);
                }
                loops.Add(loop);
            }
            return loops;
        }

        /// Where the scan has seen nothing between a border and the floor, not even the floor, the piece goes on to the floor.
        /// This is the back of a sofa and the side of a bed behind a bedside table, but not the rim of a table.
        /// The same for a wall it stands at, which gives a high cupboard its top.
        void Lead(Shell.Face face, Surface surface, int[] rooms)
        {
            if (!points.Any(p => Math.Abs(face.Distance(p)) < 0.005f && face.Spans(p, 0.02f)))
                return;
            var nearest = Nearest(face, surface, rooms);
            var near = Enumerable.Range(0, classes.Count).ToLookup(t => Around(Middle(t)));
            var ends = new Dictionary<int, bool>();
            foreach (var loop in Loops())
            {
                if (Extent(loop) < SmallHole)
                    continue;
                var n = loop.Count;
                var unseen = loop.Select(v => Away(v) && !(nearest.TryGetValue(CellAt(face, points[v]), out var d) && d < face.Seen(points[v]) - 0.08f)).ToArray();
                // One cell more or less must not tear a side open.
                unseen = unseen.Select((_, i) => Mostly(loop, unseen, i) && Away(loop[i])).ToArray();
                var hidden = loop.Select((v, i) => unseen[i] && Ends(v)).ToArray();
                hidden = hidden.Select((_, i) => Mostly(loop, hidden, i) && unseen[i]).ToArray();
                Bridge(loop, hidden, unseen);
                var below = new Dictionary<int, int>();
                int Below(int i)
                {
                    if (!below.TryGetValue(i %= n, out var v))
                    {
                        below[i] = v = points.Count;
                        var p = points[loop[i]];
                        points.Add(p - face.Normal * face.Distance(p));
                        touches.Add(true);
                    }
                    return v;
                }
                var first = Math.Max(0, Array.IndexOf(hidden, false));
                for (int i = first, j; i < first + n; i = j)
                {
                    j = i + 1;
                    if (hidden[i % n])
                    {
                        while (j < first + n && hidden[j % n])
                            j++;
                        // Up to the last hidden place, or once around if all of it is hidden.
                        var way = Straight(loop, i, j == first + n && hidden[first] ? j : j - 1);
                        for (var k = 1; k < way.Count; k++)
                        {
                            var (from, to) = (way[k - 1], way[k]);
                            Add(loop[to % n], loop[from % n], Below(from), 0);
                            Add(loop[to % n], Below(from), Below(to), 0);
                            if (to - from > 1)
                                Cap(Enumerable.Range(0, to - from + 1).Select(s => loop[(to - s) % n]).ToList());
                        }
                        i = way[way.Count - 1];
                        if (i == first + n)
                            break;
                        j = i + 1;
                        Add(loop[j % n], loop[i % n], Below(i), 0);
                    }
                    if (hidden[j % n] && !hidden[i % n])
                        Add(loop[j % n], loop[i % n], Below(j), 0);
                }
            }

            // Closes the gaps of a border that is ragged at its lower end, which would hang down in strips, and leaves out single narrow places.
            void Bridge(List<int> loop, bool[] hidden, bool[] unseen)
            {
                var n = loop.Count;
                var first = Array.IndexOf(hidden, true);
                for (var i = first; first >= 0 && i < first + n;)
                {
                    var j = i + 1;
                    while (j < first + n && !hidden[j % n] && unseen[j % n])
                        j++;
                    if (hidden[j % n] && (points[loop[j % n]] - points[loop[i % n]]).Length() < Gap)
                        for (var k = i + 1; k < j; k++)
                            hidden[k % n] = true;
                    while (j < first + n && !hidden[j % n])
                        j++;
                    i = j;
                }
                first = Array.IndexOf(hidden, false);
                for (var i = first; first >= 0 && i < first + n;)
                {
                    var j = i + 1;
                    while (j < first + n && hidden[j % n])
                        j++;
                    if (j > i + 1 && Extent(Enumerable.Range(i + 1, j - i - 1).Select(k => loop[k % n]).ToList()) < Thread)
                        for (var k = i + 1; k < j; k++)
                            hidden[k % n] = false;
                    i = j;
                }
            }

            // The places of a border between 2 others that it cannot do without. Each tooth of a ragged border would otherwise become a fold as high as the piece.
            List<int> Straight(List<int> loop, int from, int to)
            {
                Vector3 At(int i) => points[loop[i % loop.Count]];
                var way = Direct(loop, from, to);
                var kept = new List<int> { from };
                var open = new Stack<(int, int)>();
                open.Push((0, way.Count - 1));
                while (open.Count > 0)
                {
                    var (a, b) = open.Pop();
                    var start = At(way[a]);
                    var (line, worst, at) = (At(way[b]) - start, Tooth, -1);
                    for (var i = a + 1; i < b; i++)
                    {
                        var s = Math.Max(0, Math.Min(1, Vector3.Dot(At(way[i]) - start, line) / Math.Max(1e-9f, line.LengthSquared())));
                        var off = (At(way[i]) - start - line * s).Length();
                        if (off > worst)
                            (worst, at) = (off, i);
                    }
                    if (at >= 0)
                    {
                        open.Push((at, b));
                        open.Push((a, at));
                    }
                    else if (b > a)
                        kept.Add(way[b]);
                }
                return kept;
            }

            // Leaves out where a border goes along a fold and comes back to the same place. Seen from the wall or the floor nothing lies between,
            // and both ways would be led on top of each other.
            List<int> Direct(List<int> loop, int from, int to)
            {
                var up = face.Class == Shell.Floor ? Vector3.UnitZ : Vector3.UnitY;
                var right = Vector3.Cross(up, face.Normal);
                var flat = Enumerable.Range(from, to - from + 1).Select(i => points[loop[i % loop.Count]]).Select(p => new Vector2(Vector3.Dot(p, right), Vector3.Dot(p, up))).ToArray();
                var way = new List<int> { from };
                for (var a = 0; a < flat.Length - 1;)
                {
                    var (next, area) = (a + 1, 0f);
                    for (var b = a + 1; b < flat.Length; b++)
                    {
                        var (last, now) = (flat[b - 1] - flat[a], flat[b] - flat[a]);
                        area += (last.X * now.Y - last.Y * now.X) / 2;
                        if (now.LengthSquared() < Tooth * Tooth && Math.Abs(area) < Nothing)
                            next = b;
                    }
                    a = next;
                    way.Add(from + a);
                }
                return way;
            }

            // What most of the border says around here. Fine triangles need more neighbours for the same length.
            bool Mostly(List<int> loop, bool[] hidden, int i)
            {
                var (all, yes) = (1, hidden[i] ? 1 : 0);
                foreach (var step in new[] { 1, loop.Count - 1 })
                {
                    var (way, at) = (0f, i);
                    for (var k = 1; k < loop.Count / 2 && (k <= 3 || way < 0.12f); k++)
                    {
                        var next = (at + step) % loop.Count;
                        way += (points[loop[next]] - points[loop[at]]).Length();
                        at = next;
                        all++;
                        yes += hidden[at] ? 1 : 0;
                    }
                }
                return yes * 2 > all;
            }

            bool Away(int v) => face.Distance(points[v]) > 0.01f && face.Spans(points[v], 0.02f);

            // Only a front goes back to the wall. Where the scan shows a top or a side, it also shows where they end.
            // And nothing goes on from a border where the surface itself goes that way, like from the upper end of a front to the floor.
            // All triangles around count: the rim itself is ragged, and more so the finer the scan is.
            bool Ends(int v)
            {
                if (ends.TryGetValue(v, out var known))
                    return known;
                var (sum, inwards, (x, y, z)) = (Vector3.Zero, Vector3.Zero, Around(points[v]));
                for (var n = 0; n < 27; n++)
                    foreach (var t in near[(x + n % 3 - 1, y + n / 3 % 3 - 1, z + n / 9 - 1)])
                        if (Middle(t) - points[v] is var way && way.LengthSquared() < Rim * Rim)
                        {
                            sum += Cross(t);
                            inwards += way * Cross(t).Length();
                        }
                return ends[v] = Vector3.Dot(Surface.Unit(inwards), face.Normal) > -0.5f
                    && (face.Class == Shell.Floor || Vector3.Dot(Surface.Unit(sum), face.Normal) > 0.3f);
            }

            Vector3 Middle(int t) => (points[corners[t * 3]] + points[corners[t * 3 + 1]] + points[corners[t * 3 + 2]]) / 3;

            static (int, int, int) Around(Vector3 p) => ((int)Math.Floor(p.X / Rim), (int)Math.Floor(p.Y / Rim), (int)Math.Floor(p.Z / Rim));
        }

        float Extent(List<int> loop)
        {
            var (low, high) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
            foreach (var v in loop)
                (low, high) = (Vector3.Min(low, points[v]), Vector3.Max(high, points[v]));
            return (high - low).Length();
        }

        /// The direction of the sides. The box of the device is several degrees off, which makes a long sofa too deep.
        float Turn(float? yaw, Shell.Space space)
        {
            var sides = new List<(double angle, float area)>();
            for (var t = 0; t < classes.Count; t++)
            {
                var cross = Cross(t);
                var n = Surface.Unit(cross);
                if (Math.Abs(n.Y) < 0.3f)
                    sides.Add((Math.Atan2(n.X, n.Z), cross.Length()));
            }
            // Without a box the nearest longer wall gives the direction to start from.
            var start = yaw ?? Mean(0, 45) ?? space.Faces.Where(f => f.Class == Shell.Wall)
                .OrderBy(f => Math.Abs(f.Distance(points[0]))).Select(f => (double)Math.Atan2(f.Normal.X, f.Normal.Z)).FirstOrDefault();
            var better = Mean(start, 20) ?? start;
            better = Mean(better, 10) ?? better;
            for (var round = 0; round < 3; round++)
                better += Skew((float)better);
            return (float)better;

            // The mean direction of all sides within some degrees, where a quarter turn makes no difference.
            double? Mean(double around, double degrees)
            {
                double x = 0, y = 0, all = 0;
                foreach (var (angle, area) in sides)
                {
                    var off = Math.IEEERemainder(angle - around, Math.PI / 2);
                    if (Math.Abs(off) > degrees * Math.PI / 180)
                        continue;
                    (x, y, all) = (x + area * Math.Cos(4 * off), y + area * Math.Sin(4 * off), all + area);
                }
                // Something round has no direction.
                return all > 0.02 && Math.Sqrt(x * x + y * y) > all * 0.4 ? around + Math.Atan2(y, x) / 4 : (double?)null;
            }
        }

        /// How far the outline is still turned. The long thin rim of a table says more with its course than with its noisy normals.
        double Skew(float turn)
        {
            var (sin, cos) = ((float)Math.Sin(turn), (float)Math.Cos(turn));
            double up = 0, down = 0;
            foreach (var side in new[] { new Vector3(cos, 0, -sin), new Vector3(-cos, 0, sin), new Vector3(sin, 0, cos), new Vector3(-sin, 0, -cos) })
            {
                var along = Vector3.Cross(Vector3.UnitY, side);
                var outermost = new Dictionary<int, (double s, double d)>();
                foreach (var v in new HashSet<int>(corners))
                {
                    var (s, d) = (Vector3.Dot(points[v], along), Vector3.Dot(points[v], side));
                    var bin = (int)Math.Floor(s / Cell);
                    if (!outermost.TryGetValue(bin, out var known) || d > known.d)
                        outermost[bin] = (s, d);
                }
                var middle = outermost.Values.Select(x => x.d).OrderBy(d => d).ElementAt(outermost.Count / 2);
                var edge = outermost.Values.Where(x => Math.Abs(x.d - middle) < 0.04).ToArray();
                var (ms, md) = (edge.Average(x => x.s), edge.Average(x => x.d));
                up += edge.Sum(x => (x.s - ms) * (x.d - md));
                down += edge.Sum(x => (x.s - ms) * (x.s - ms));
            }
            return down < 0.01 ? 0 : Math.Max(-0.05, Math.Min(0.05, -up / down));
        }

        Vector3 Cross(int t) =>
            Vector3.Cross(points[corners[t * 3 + 1]] - points[corners[t * 3]], points[corners[t * 3 + 2]] - points[corners[t * 3]]);

        /// Noise stands out of every side and would make the piece larger than it is. Flat sides end at their middle.
        void Flatten(float turn, Shell.Space space)
        {
            var (sin, cos) = ((float)Math.Sin(turn), (float)Math.Cos(turn));
            var used = new HashSet<int>(corners);
            foreach (var side in new[] { new Vector3(cos, 0, -sin), new Vector3(-cos, 0, sin), new Vector3(sin, 0, cos), new Vector3(-sin, 0, -cos), Vector3.UnitY })
            {
                var end = used.Max(v => Vector3.Dot(points[v], side));
                var flat = new List<(float at, float area)>();
                for (var t = 0; t < classes.Count; t++)
                {
                    var cross = Cross(t);
                    var at = (Vector3.Dot(points[corners[t * 3]], side) + Vector3.Dot(points[corners[t * 3 + 1]], side) + Vector3.Dot(points[corners[t * 3 + 2]], side)) / 3;
                    if (at > end - 0.07f && Vector3.Dot(Surface.Unit(cross), side) > 0.93f)
                        flat.Add((at, cross.Length() / 2));
                }
                var area = flat.Sum(x => x.area);
                if (area < 0.01f)
                    continue;
                flat.Sort();
                var middle = 0f;
                var sum = 0f;
                foreach (var (at, a) in flat)
                    if ((sum += a) >= area / 2)
                    {
                        middle = at;
                        break;
                    }
                foreach (var v in used)
                {
                    var over = Vector3.Dot(points[v], side) - middle;
                    if (over > 0)
                        points[v] -= side * over;
                }
            }
        }

        void Fill()
        {
            foreach (var loop in Loops())
            {
                // The other way round, so that the new triangles face outwards.
                loop.Reverse();
                var open = new Stack<List<int>>();
                open.Push(loop);
                while (open.Count > 0)
                {
                    var hole = open.Pop();
                    if (Pinch(hole) is (int from, int to))
                    {
                        open.Push(hole.GetRange(from, to - from + 1));
                        open.Push(hole.Take(from + 1).Concat(hole.Skip(to)).ToList());
                    }
                    else
                        Cap(hole);
                }
            }
        }

        /// 2 places of a border that nearly touch, with a longer way between them on both sides.
        (int, int)? Pinch(List<int> loop)
        {
            const float near = 0.03f, far = 0.12f;
            var way = new float[loop.Count + 1];
            for (var i = 0; i < loop.Count; i++)
                way[i + 1] = way[i] + (points[loop[(i + 1) % loop.Count]] - points[loop[i]]).Length();
            for (var i = 0; i < loop.Count; i++)
                for (var j = i + 2; j < loop.Count; j++)
                {
                    var between = way[j] - way[i];
                    if (between > far && way[loop.Count] - between > far && loop[i] != loop[j]
                        && (points[loop[i]] - points[loop[j]]).LengthSquared() < near * near)
                        return (i, j);
                }
            return null;
        }

        /// Closes a border with a flat surface by cutting off one corner after the other.
        void Cap(List<int> loop)
        {
            var n = loop.Count;
            var normal = Vector3.Zero;
            for (var i = 0; i < n; i++)
                normal += Vector3.Cross(points[loop[i]] - points[loop[0]], points[loop[(i + 1) % n]] - points[loop[0]]);
            normal = Surface.Unit(normal);
            var right = Surface.Unit(Vector3.Cross(Math.Abs(normal.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX, normal));
            var up = Vector3.Cross(normal, right);
            var flat = loop.Select(v => new Vector2(Vector3.Dot(points[v], right), Vector3.Dot(points[v], up))).ToArray();
            var before = Enumerable.Range(0, n).Select(i => (i + n - 1) % n).ToArray();
            var after = Enumerable.Range(0, n).Select(i => (i + 1) % n).ToArray();
            var cost = Enumerable.Range(0, n).Select(Cost).ToArray();
            var gone = new bool[n];
            for (var left = n; left > 2; left--)
            {
                var best = Cheapest();
                if (float.IsPositiveInfinity(cost[best]))
                {
                    // What was in the way may be gone.
                    for (var i = 0; i < n; i++)
                        if (!gone[i])
                            cost[i] = Cost(i);
                    best = Cheapest();
                }
                var (b, a) = (before[best], after[best]);
                Add(loop[b], loop[best], loop[a], 0);
                gone[best] = true;
                (after[b], before[a]) = (a, b);
                (cost[b], cost[a]) = (Cost(b), Cost(a));
            }

            int Cheapest()
            {
                var best = -1;
                for (var i = 0; i < n; i++)
                    if (!gone[i] && (best < 0 || cost[i] < cost[best]))
                        best = i;
                return best;
            }

            // The length of the new edge, or infinite if the corner points inwards or something lies in it.
            float Cost(int i)
            {
                var edge = (points[loop[before[i]]] - points[loop[after[i]]]).Length();
                // Narrow parts close across, also where they leave the plane like the leg of a table.
                if (edge < 0.1f)
                    return edge;
                var (a, b, c) = (flat[before[i]], flat[i], flat[after[i]]);
                if (Side(a, b, c) < 0)
                    return float.PositiveInfinity;
                for (var k = after[after[i]]; k != before[i]; k = after[k])
                    if (Side(a, b, flat[k]) > 0 && Side(b, c, flat[k]) > 0 && Side(c, a, flat[k]) > 0)
                        return float.PositiveInfinity;
                return edge;
            }

            static float Side(Vector2 a, Vector2 b, Vector2 p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
        }

        Splitter.Piece Finish(float turn)
        {
            var own = new Dictionary<int, int>();
            var positions = new List<float>();
            var (low, high) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
            var (sin, cos) = ((float)Math.Sin(turn), (float)Math.Cos(turn));
            var triangles = corners.Select(v =>
            {
                if (!own.TryGetValue(v, out var i))
                {
                    own[v] = i = own.Count;
                    var p = points[v];
                    positions.AddRange(new[] { p.X, p.Y, p.Z });
                    var local = new Vector3(cos * p.X - sin * p.Z, p.Y, sin * p.X + cos * p.Z);
                    (low, high) = (Vector3.Min(low, local), Vector3.Max(high, local));
                }
                return i;
            }).ToArray();
            var centre = (low + high) / 2;
            // A flat remainder still needs a size.
            var size = Vector3.Max(high - low, new Vector3(0.001f));
            return new Splitter.Piece(new Mesh(positions.ToArray(), triangles, null, classes.ToArray()),
                new Vec3(cos * centre.X + sin * centre.Z, centre.Y, -sin * centre.X + cos * centre.Z),
                new Rotation(0, Math.Sin(turn / 2.0), 0, Math.Cos(turn / 2.0)),
                new Vec3(size.X, size.Y, size.Z));
        }
    }
}
