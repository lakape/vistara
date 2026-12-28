using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace Vistara.Core
{
    /// Walls, floors and ceilings as planes that know how far from a point they are.
    sealed class Shell
    {
        public const byte Wall = 1, Floor = 2, Ceiling = 3, Table = 4, Seat = 5, Window = 6, Door = 7;

        /// A wall seen from its room, a floor or a ceiling.
        public sealed class Face
        {
            public byte Class;
            /// Into the room.
            public Vector3 Normal;
            public Vector3 Start;
            public Vector3 Along;
            public float Length = float.PositiveInfinity;
            /// Where the scan sees the plane: a room model is a few centimetres off, and a wall can be turned a little.
            float shift, slope;

            /// Distance from the plane of the room model.
            public float Distance(Vector3 p) => Vector3.Dot(p - Start, Normal);

            /// Distance from the plane in the mesh.
            public float Seen(Vector3 p) => Distance(p) - shift - slope * Vector3.Dot(p - Start, Along);

            /// The point lies in front of the wall, not beside it.
            public bool Spans(Vector3 p, float margin)
            {
                if (float.IsPositiveInfinity(Length))
                    return true;
                var s = Vector3.Dot(p - Start, Along);
                return s >= -margin && s <= Length + margin;
            }

            public void Fit(List<(float s, float d, float area)> seen)
            {
                if (seen.Sum(x => x.area) < 0.2f)
                    return;
                // The most common distance first, so that a flat cupboard in front of the wall does not count.
                var bins = new float[2 * Reach + 1];
                foreach (var (_, d, area) in seen)
                    for (var i = -1; i <= 1; i++)
                        bins[Math.Min(2 * Reach, Math.Max(0, (int)Math.Round(d * 100) + Reach + i))] += area;
                shift = (Array.IndexOf(bins, bins.Max()) - Reach) / 100f;
                for (var round = 0; round < 3; round++)
                {
                    double w = 0, ws = 0, wd = 0, wss = 0, wsd = 0;
                    foreach (var (s, d, area) in seen)
                        if (Math.Abs(d - shift - slope * s) < 0.03f)
                            (w, ws, wd, wss, wsd) = (w + area, ws + area * s, wd + area * d, wss + area * s * s, wsd + area * s * d);
                    if (w == 0)
                        return;
                    var spread = wss / w - ws / w * (ws / w);
                    // Only a long piece of wall says how it is turned.
                    slope = spread < 0.25 ? 0 : (float)Math.Max(-0.03, Math.Min(0.03, (wsd / w - ws / w * (wd / w)) / spread));
                    shift = (float)(wd / w - slope * (ws / w));
                }
            }
        }

        const int Reach = 10;

        public sealed class Space
        {
            public Vector2[] Corners = Array.Empty<Vector2>();
            public float Level;
            public float Top;
            public List<Face> Faces = new List<Face>();

            /// Distance from the outline of the room, positive inside.
            public float Inside(Vector3 p)
            {
                var (inside, nearest) = (false, float.MaxValue);
                for (int i = 0, j = Corners.Length - 1; i < Corners.Length; j = i++)
                {
                    var (a, b) = (Corners[j], Corners[i]);
                    if (a.Y > p.Z != b.Y > p.Z && p.X < (b.X - a.X) * (p.Z - a.Y) / (b.Y - a.Y) + a.X)
                        inside = !inside;
                    var edge = b - a;
                    var q = new Vector2(p.X, p.Z) - a;
                    var s = Math.Max(0, Math.Min(1, Vector2.Dot(q, edge) / Math.Max(1e-9f, edge.LengthSquared())));
                    nearest = Math.Min(nearest, (q - edge * s).Length());
                }
                return inside ? nearest : -nearest;
            }
        }

        public readonly List<Space> Spaces;

        public Shell(IReadOnlyList<Room> rooms) => Spaces = rooms.Select(Build).ToList();

        static Space Build(Room room)
        {
            var space = new Space
            {
                Corners = room.Floor.Select(c => new Vector2((float)c.X, (float)c.Y)).ToArray(),
                Level = (float)room.Level,
                Top = (float)(room.Level + room.Height),
            };
            space.Faces.Add(new Face { Class = Floor, Normal = Vector3.UnitY, Start = new Vector3(0, space.Level, 0) });
            space.Faces.Add(new Face { Class = Ceiling, Normal = -Vector3.UnitY, Start = new Vector3(0, space.Top, 0) });
            var walls = room.Walls.Count > 0
                ? room.Walls.Select(w => (w.Start, w.End))
                : room.Floor.Select((c, i) => (Start: c, End: room.Floor[(i + 1) % room.Floor.Count]));
            foreach (var (start, end) in walls)
            {
                var from = new Vector3((float)start.X, space.Level, (float)start.Y);
                var line = new Vector3((float)end.X, space.Level, (float)end.Y) - from;
                var along = Surface.Unit(line);
                var normal = new Vector3(-along.Z, 0, along.X);
                // A partition inside the room has 2 sides.
                foreach (var side in new[] { normal, -normal })
                    if (along != Vector3.Zero && space.Inside(from + line / 2 + side * 0.1f) > 0)
                        space.Faces.Add(new Face { Class = Wall, Normal = side, Start = from, Along = along, Length = line.Length() });
            }
            return space;
        }

        /// The room of each triangle, -1 outside of all rooms.
        public int[] FindRooms(Surface surface)
        {
            var rooms = new int[surface.Count];
            Parallel.For(0, rooms.Length, t =>
            {
                var p = surface.Centers[t];
                rooms[t] = -1;
                // Noise puts a wall a little behind its plane.
                var best = -0.08f;
                for (var r = 0; r < Spaces.Count; r++)
                    if (p.Y > Spaces[r].Level - 0.15f && p.Y < Spaces[r].Top + 0.15f)
                    {
                        var inside = Spaces[r].Inside(p);
                        if (inside > best)
                            (best, rooms[t]) = (inside, r);
                    }
            });
            return rooms;
        }

        /// Moves each plane to where the mesh has it.
        public void Fit(Surface surface, Vector3[] normals, int[] rooms)
        {
            var seen = Spaces.Select(s => s.Faces.Select(_ => new List<(float, float, float)>()).ToArray()).ToArray();
            for (var t = 0; t < rooms.Length; t++)
                if (rooms[t] >= 0)
                {
                    var faces = Spaces[rooms[t]].Faces;
                    for (var i = 0; i < faces.Count; i++)
                    {
                        var d = faces[i].Distance(surface.Centers[t]);
                        if (Math.Abs(d) < Reach / 100f && Vector3.Dot(normals[t], faces[i].Normal) > 0.9f && faces[i].Spans(surface.Centers[t], 0))
                            seen[rooms[t]][i].Add((Vector3.Dot(surface.Centers[t] - faces[i].Start, faces[i].Along), d, surface.Areas[t]));
                    }
                }
            for (var r = 0; r < seen.Length; r++)
                for (var i = 0; i < seen[r].Length; i++)
                    Spaces[r].Faces[i].Fit(seen[r][i]);
        }

        /// Whether a triangle belongs to a plane of its room, and how far it is from the nearest one.
        public (bool shell, float distance) Test(int room, Vector3 p, Vector3 normal, byte kind)
        {
            var (shell, nearest) = (false, float.MaxValue);
            foreach (var face in Spaces[room].Faces)
            {
                var d = face.Seen(p);
                if (d < -0.12f || !face.Spans(p, 0.05f))
                    continue;
                nearest = Math.Min(nearest, d);
                var alike = Vector3.Dot(normal, face.Normal);
                var reach = alike > 0.9f ? 0.04f : alike > 0.6f ? 0.03f : 0.012f;
                if (alike > 0.6f)
                    reach += kind == face.Class ? 0.015f : kind == Table || kind == Seat ? -0.01f : 0;
                shell |= d < reach;
            }
            return (shell, nearest);
        }
    }
}
