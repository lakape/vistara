using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace Vistara.Core
{
    /// Decides for every triangle of a scan what it belongs to.
    public static class Splitter
    {
        /// Values of Owner besides the index of a piece.
        public const int InShell = -1, Loose = -2;
        const int Outside = -3;

        /// How far a piece may grow beyond its box.
        const float Grow = 0.12f;
        /// Less than this beyond its box a surface is the piece's own. The boxes of a device are a few centimetres off.
        const float Own = 0.05f;
        /// Larger than this is a piece of its own. Smaller things stay with the piece they stand on.
        const float OwnPiece = 0.3f;
        /// Paths over the surface longer than this do not reach a piece.
        const float Farthest = 0.6f;
        const int Steps = 600;
        /// What reaches further beyond a box than this is not the rest of the piece in it.
        const float Beyond = 0.25f;
        /// Smaller than this and without a connection to anything it is noise, like the shreds around a chair.
        const float Shred = 0.015f;
        /// Less surface than this does not make a piece that the device has missed.
        const float Scrap = 0.2f;

        public sealed class Result
        {
            /// The rooms of the scan, or those found in the mesh.
            public IReadOnlyList<Room> Rooms { get; internal set; } = Array.Empty<Room>();
            /// Per triangle of the mesh: a piece, InShell or Loose.
            public int[] Owner { get; internal set; } = Array.Empty<int>();
            /// The furniture of the scan in its order, then what the device missed. Null where the mesh shows nothing.
            public IReadOnlyList<Piece?> Pieces { get; internal set; } = Array.Empty<Piece?>();
        }

        /// A closed model in the coordinates of the scan. Position and Size are its bounding box turned by Rotation.
        public sealed class Piece
        {
            public Piece(Mesh mesh, Vec3 position, Rotation rotation, Vec3 size) =>
                (Mesh, Position, Rotation, Size) = (mesh, position, rotation, size);

            /// Triangles that close a side nobody saw have class 0.
            public Mesh Mesh { get; }
            public Vec3 Position { get; }
            public Rotation Rotation { get; }
            public Vec3 Size { get; }
        }

        /// Marked is a box that the user has drawn. What is in it is no part of a wall or the floor, even if it is as flat.
        public static Result Split(Scan scan, Mesh mesh, IProgress<double>? progress = null, CancellationToken cancel = default, int marked = -1)
        {
            var surface = Surface.Weld(mesh);
            var normals = surface.SmoothNormals(4);
            Report(0.2);
            var found = scan.Rooms.Count > 0 ? scan.Rooms : RoomFinder.Find(surface, normals);
            var shell = new Shell(found);
            var rooms = shell.FindRooms(surface);
            shell.Fit(surface, normals, rooms);
            Report(0.3);

            var boxes = scan.Furniture.Select(f => new Box(f)).ToArray();
            var classes = mesh.Classes ?? new byte[surface.Count];
            var owner = new int[surface.Count];
            var distance = new float[surface.Count];
            Parallel.For(0, owner.Length, t =>
            {
                owner[t] = Loose;
                if (rooms[t] < 0)
                    return;
                bool inShell;
                (inShell, distance[t]) = shell.Test(rooms[t], surface.Centers[t], normals[t], classes[t]);
                if (inShell && !(marked >= 0 && distance[t] > 0.02f && boxes[marked].Distance(surface.Centers[t]) < 0))
                    owner[t] = InShell;
            });
            Report(0.4);
            Spread(surface, normals, classes, boxes, rooms, owner);
            Report(0.5);
            Tidy(surface, owner, rooms, distance);
            // What the scan saw through a window or a door hangs on what is left at the wall, and belongs to nothing in the room.
            for (var t = 0; t < owner.Length; t++)
                if (rooms[t] < 0)
                    owner[t] = Outside;
            var count = Leftovers(surface, normals, classes, boxes, rooms, owner, distance, shell);
            Tidy(surface, owner, rooms, distance);
            for (var t = 0; t < owner.Length; t++)
                if (owner[t] == Outside)
                    owner[t] = Loose;
            Shreds(surface, owner, boxes);
            Report(0.6);

            var byPiece = new List<int>[count];
            for (var i = 0; i < count; i++)
                byPiece[i] = new List<int>();
            for (var t = 0; t < owner.Length; t++)
                if (owner[t] >= 0)
                    byPiece[owner[t]].Add(t);
            var pieces = new Piece?[count];
            Parallel.For(0, count, new ParallelOptions { CancellationToken = cancel }, i =>
            {
                if (byPiece[i].Sum(t => surface.Areas[t]) >= 0.02f)
                    pieces[i] = Closing.Build(surface, classes, owner, rooms, byPiece[i], shell, i < boxes.Length ? boxes[i] : null);
            });
            Report(1);
            return new Result { Rooms = found, Owner = owner, Pieces = pieces };

            void Report(double share)
            {
                cancel.ThrowIfCancellationRequested();
                progress?.Report(share);
            }
        }

        /// The box of a found piece. Devices keep it upright, so only the turn around Y counts.
        internal sealed class Box
        {
            readonly Vector3 centre, half;
            readonly float cos, sin;

            public Box(FoundFurniture f)
            {
                Yaw = (float)Math.Atan2(2 * (f.Rotation.W * f.Rotation.Y + f.Rotation.X * f.Rotation.Z),
                    1 - 2 * (f.Rotation.X * f.Rotation.X + f.Rotation.Y * f.Rotation.Y));
                (cos, sin) = ((float)Math.Cos(Yaw), (float)Math.Sin(Yaw));
                centre = new Vector3((float)f.Position.X, (float)f.Position.Y, (float)f.Position.Z);
                half = new Vector3((float)f.Size.X, (float)f.Size.Y, (float)f.Size.Z) / 2;
                Volume = half.X * half.Y * half.Z;
                HasLegs = f.Category == "table" || f.Category == "chair";
                Class = f.Category switch
                {
                    "table" => Shell.Table,
                    "sofa" => Shell.Seat,
                    "chair" => Shell.Seat,
                    _ => (byte)0,
                };
            }

            /// There is air below it, also where the scan did not see it.
            public bool HasLegs { get; }
            public float Yaw { get; }
            public float Volume { get; }
            /// Half way up.
            public float Middle => centre.Y;
            public byte Class { get; }

            /// Negative inside.
            public float Distance(Vector3 p)
            {
                var q = p - centre;
                q = new Vector3(Math.Abs(cos * q.X - sin * q.Z), Math.Abs(q.Y), Math.Abs(sin * q.X + cos * q.Z)) - half;
                return Vector3.Max(q, Vector3.Zero).Length() + Math.Min(0, Math.Max(q.X, Math.Max(q.Y, q.Z)));
            }
        }

        /// How much a surface folds inwards between 2 neighbours, 0 to 1. Things that touch meet in such a fold.
        static float Fold(Surface surface, Vector3[] normals, int from, int to)
        {
            if (Vector3.Dot(normals[to] - normals[from], surface.Centers[to] - surface.Centers[from]) >= 0)
                return 0;
            var angle = Math.Acos(Math.Max(-1, Math.Min(1, Vector3.Dot(normals[from], normals[to])))) * 180 / Math.PI;
            return (float)Math.Max(0, Math.Min(1, (angle - 12) / 40));
        }

        /// Every piece spreads over the surface from the inside of its box. The shortest path wins, and folds are long.
        /// So a table keeps its top where a chair stands under it, although the triangles lie in both boxes.
        static void Spread(Surface surface, Vector3[] normals, byte[] classes, Box[] boxes, int[] rooms, int[] owner)
        {
            var best = new int[owner.Length];
            var open = new List<(int triangle, int piece)>?[Steps + 1];
            for (var t = 0; t < owner.Length; t++)
            {
                best[t] = int.MaxValue;
                if (owner[t] == InShell || rooms[t] < 0)
                    continue;
                // The smallest box around it may be a little too small.
                var (smallest, near, inside) = (-1, 0, false);
                for (var i = 0; i < boxes.Length; i++)
                {
                    var d = boxes[i].Distance(surface.Centers[t]);
                    inside |= d <= 0;
                    if (d > 0.08f)
                        continue;
                    near++;
                    if (smallest < 0 || boxes[i].Volume < boxes[smallest].Volume)
                        smallest = i;
                }
                if (!inside)
                    continue;
                for (var i = 0; i < boxes.Length; i++)
                {
                    var d = boxes[i].Distance(surface.Centers[t]);
                    if (d > 0)
                        continue;
                    var cost = near == 1 ? 0 : i == smallest ? 0.25f : 0.5f;

                    if (classes[t] == Shell.Table && boxes[i].Class == Shell.Seat || classes[t] == Shell.Seat && boxes[i].Class == Shell.Table)
                        cost += 0.15f;
                    Reach(t, i, cost);
                }
            }
            for (var step = 0; step <= Steps; step++)
                for (var k = 0; open[step] != null && k < open[step]!.Count; k++)
                {
                    var (t, piece) = open[step]![k];
                    if (best[t] != step || owner[t] != piece)
                        continue;
                    var outside = boxes[piece].Distance(surface.Centers[t]) > 0;
                    for (var h = t * 3; h < t * 3 + 3; h++)
                    {
                        var to = surface.Twins[h] / 3;
                        if (surface.Twins[h] < 0 || owner[to] == InShell || rooms[to] < 0 || boxes[piece].Distance(surface.Centers[to]) > Grow)
                            continue;
                        var cost = (surface.Centers[t] - surface.Centers[to]).Length() + Fold(surface, normals, t, to) * (outside ? 0.8f : 0.3f);
                        Reach(to, piece, step * Farthest / Steps + cost);
                    }
                }

            void Reach(int t, int piece, float cost)
            {
                var step = (int)Math.Ceiling(cost * Steps / Farthest);
                if (step > Steps || step >= best[t])
                    return;
                (best[t], owner[t]) = (step, piece);
                (open[step] ??= new List<(int, int)>()).Add((t, piece));
            }
        }

        /// Crumbs join what surrounds them.
        static void Tidy(Surface surface, int[] owner, int[] rooms, float[] distance)
        {
            for (var round = 0; round < 2; round++)
            {
                var (group, count) = surface.Groups(owner);
                var area = new float[count];
                var far = new float[count];
                for (var t = 0; t < group.Length; t++)
                {
                    area[group[t]] += surface.Areas[t];
                    far[group[t]] = Math.Max(far[group[t]], rooms[t] < 0 ? 9 : distance[t]);
                }
                var around = Around(surface, owner, group, count, g => area[g] < 0.03f);
                for (var t = 0; t < group.Length; t++)
                {
                    var g = group[t];
                    if (around[g] == null || rooms[t] < 0)
                        continue;
                    var to = around[g]!.OrderByDescending(x => x.Value).First().Key;
                    // What sticks out of the wall a little is noise, what sticks out far is not.
                    if (area[g] < 0.006f || to == InShell && far[g] < 0.07f)
                        owner[t] = to;
                }
            }
        }

        /// Drops what floats around the pieces. In a box it may be the leg of a chair.
        static void Shreds(Surface surface, int[] owner, Box[] boxes)
        {
            var (group, count) = surface.Groups(owner);
            var area = new float[count];
            var keep = new bool[count];
            for (var t = 0; t < group.Length; t++)
            {
                area[group[t]] += surface.Areas[t];
                keep[group[t]] |= owner[t] >= boxes.Length || owner[t] >= 0 && boxes[owner[t]].Distance(surface.Centers[t]) < 0;
                for (var h = t * 3; h < t * 3 + 3; h++)
                    keep[group[t]] |= surface.Twins[h] >= 0 && group[surface.Twins[h] / 3] != group[t];
            }
            for (var t = 0; t < group.Length; t++)
                if (owner[t] >= 0 && area[group[t]] < Shred && !keep[group[t]])
                    owner[t] = Loose;
        }

        /// The number of edges each group shares with other owners. Null for groups nobody asked for or that touch nothing.
        static Dictionary<int, int>?[] Around(Surface surface, int[] owner, int[] group, int count, Func<int, bool> wanted)
        {
            var around = new Dictionary<int, int>?[count];
            for (var h = 0; h < surface.Twins.Length; h++)
            {
                if (surface.Twins[h] < 0)
                    continue;
                var (t, to) = (h / 3, surface.Twins[h] / 3);
                if (group[t] == group[to] || !wanted(group[t]))
                    continue;
                var edges = around[group[t]] ??= new Dictionary<int, int>();
                edges[owner[to]] = edges.TryGetValue(owner[to], out var n) ? n + 1 : 1;
            }
            return around;
        }

        sealed class Rest
        {
            public Vector3 Low = new Vector3(float.MaxValue), High = new Vector3(float.MinValue);
            public float Area, Far, Openings, AtWall, Top;
            public int Owner = Loose;
            public float[]? InBox;

            public float Largest => Math.Max(High.X - Low.X, Math.Max(High.Y - Low.Y, High.Z - Low.Z));
            public bool Large => Largest >= OwnPiece && Area >= 0.05f && Far >= 0.08f;

            /// Parts of a lamp whose thin pole the scan has lost stand above each other.
            public bool Above(Rest o)
            {
                var overlap = Math.Max(0, Math.Min(High.X, o.High.X) - Math.Max(Low.X, o.Low.X)) * Math.Max(0, Math.Min(High.Z, o.High.Z) - Math.Max(Low.Z, o.Low.Z));
                var smaller = Math.Min((High.X - Low.X) * (High.Z - Low.Z), (o.High.X - o.Low.X) * (o.High.Z - o.Low.Z));
                return overlap > smaller / 2 && Math.Max(Low.Y - o.High.Y, o.Low.Y - High.Y) < 0.3f;
            }
        }

        /// What no box explains: a missed piece, a thing on a table, or noise. Returns the number of pieces.
        static int Leftovers(Surface surface, Vector3[] normals, byte[] classes, Box[] boxes, int[] rooms, int[] owner, float[] distance, Shell shell)
        {
            var (group, count) = surface.Groups(owner);
            var rests = new Rest?[count];
            for (var t = 0; t < owner.Length; t++)
            {
                if (owner[t] != Loose || rooms[t] < 0)
                    continue;
                var rest = rests[group[t]] ??= new Rest();
                var (p, area) = (surface.Centers[t], surface.Areas[t]);
                (rest.Low, rest.High, rest.Area) = (Vector3.Min(rest.Low, p), Vector3.Max(rest.High, p), rest.Area + area);
                rest.Far = Math.Max(rest.Far, distance[t]);
                rest.Top = shell.Spaces[rooms[t]].Top;
                if (shell.Spaces[rooms[t]].Inside(p) < 0.25f)
                    rest.AtWall += area;
                if (classes[t] == Shell.Door || classes[t] == Shell.Window)
                    rest.Openings += area;
                for (var i = 0; i < boxes.Length; i++)
                    if (boxes[i].Distance(p) < Grow + 0.03f)
                        (rest.InBox ??= new float[boxes.Length])[i] += area;
            }

            // How long a leftover touches each piece, and how much of that is without a fold.
            var touch = new Dictionary<(int rest, int piece), (int all, int smooth)>();
            for (var h = 0; h < surface.Twins.Length; h++)
            {
                var (t, to) = (h / 3, surface.Twins[h] / 3);
                if (surface.Twins[h] < 0 || rests[group[t]] == null || owner[to] < 0)
                    continue;
                touch.TryGetValue((group[t], owner[to]), out var n);
                touch[(group[t], owner[to])] = (n.all + 1, n.smooth + (Fold(surface, normals, t, to) < 0.1f ? 1 : 0));
            }
            // How much of a leftover lies far from the box of a piece that it touches.
            var far = new Dictionary<(int rest, int piece), float>();
            var touched = touch.Keys.Where(k => rests[k.rest]!.Large).ToLookup(k => k.rest, k => k.piece);
            for (var t = 0; t < owner.Length; t++)
                foreach (var piece in touched[group[t]])
                    if (boxes[piece].Distance(surface.Centers[t]) > Beyond)
                        far[(group[t], piece)] = (far.TryGetValue((group[t], piece), out var a) ? a : 0) + surface.Areas[t];
            foreach (var ((g, piece), (all, smooth)) in touch.OrderBy(x => x.Value.all).Select(x => (x.Key, x.Value)))
                // A box that is too small cuts through a smooth surface. But so does one next to a piece that the device has missed.
                if (!rests[g]!.Large || all >= 8 && smooth > all * 0.7f && (!far.TryGetValue((g, piece), out var much) || much < rests[g]!.Area * 0.3f))
                    rests[g]!.Owner = piece;

            var filled = new float[boxes.Length];
            for (var t = 0; t < owner.Length; t++)
                if (owner[t] >= 0)
                    filled[owner[t]] += surface.Areas[t];
            foreach (var rest in rests)
            {
                if (rest == null || rest.Owner != Loose || rest.InBox == null || rest.InBox.Max() < rest.Area * 0.6f)
                    continue;
                // A large leftover just outside of an empty box is the piece the box means.
                var piece = Array.IndexOf(rest.InBox, rest.InBox.Max());
                if (!rest.Large || filled[piece] < rest.Area / 5)
                    rest.Owner = piece;
            }

            var next = boxes.Length;
            var missed = new List<Rest>();
            foreach (var rest in rests.Where(r => r != null && r.Owner == Loose && r.Openings < r.Area / 2).OrderByDescending(r => r!.Area))
            {
                var parent = missed.FirstOrDefault(rest!.Above);
                if (parent == null && !rest.Large)
                    continue;
                rest.Owner = parent?.Owner ?? next++;
                missed.Add(rest);
            }
            var numbers = new Dictionary<int, int>();
            foreach (var piece in missed.GroupBy(r => r.Owner))
                if (boxes.Length == 0 || piece.Sum(r => r.Area) >= Scrap && !AtCeiling(piece.ToArray()))
                    numbers[piece.Key] = boxes.Length + numbers.Count;
            foreach (var rest in missed)
                rest.Owner = numbers.TryGetValue(rest.Owner, out var number) ? number : Loose;
            // A small thing on a shelf is not a piece, but it goes with the shelf.
            foreach (var ((g, piece), (all, _)) in touch.OrderBy(x => x.Value.all).Select(x => (x.Key, x.Value)))
                if (rests[g] is { } rest && missed.Contains(rest) && (rest.Owner == Loose || rest.Owner < boxes.Length) && rest.Area < Scrap && all >= 8 && rest.Low.Y > boxes[piece].Middle)
                    rest.Owner = piece;
            next = boxes.Length + numbers.Count;
            for (var t = 0; t < owner.Length; t++)
                if (rests[group[t]] != null)
                    owner[t] = rests[group[t]]!.Owner;
            GiveBack(surface, normals, boxes, owner);
            return boxes.Length > 0 ? next : Heights.Part(surface, owner, next);
        }

        /// Whether it runs along the ceiling: a rail or a pipe at the wall, a beam anywhere. A lamp hangs lower, or is shorter.
        static bool AtCeiling(Rest[] piece)
        {
            var low = piece.Min(r => r.Low.Y - r.Top);
            return low > -0.45f && piece.Sum(r => r.AtWall) > piece.Sum(r => r.Area) * 0.4f || low > -0.2f && piece.Max(r => r.Largest) > 1;
        }

        /// Every found piece has grown a little beyond its box, also into a neighbour that the device has missed. The neighbour gets that back
        /// as far as its surface goes on without a fold.
        static void GiveBack(Surface surface, Vector3[] normals, Box[] boxes, int[] owner)
        {
            var open = new Queue<int>(Enumerable.Range(0, owner.Length).Where(t => owner[t] >= boxes.Length));
            while (open.Count > 0)
            {
                var t = open.Dequeue();
                for (var h = t * 3; h < t * 3 + 3; h++)
                {
                    var to = surface.Twins[h] / 3;
                    if (surface.Twins[h] < 0 || owner[to] < 0 || owner[to] >= boxes.Length || boxes[owner[to]].Distance(surface.Centers[to]) < Own || Fold(surface, normals, t, to) > 0.1f)
                        continue;
                    owner[to] = owner[t];
                    open.Enqueue(to);
                }
            }
        }
    }
}
