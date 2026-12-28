using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Vistara.Core
{
    /// A flat side of a room, divided into patches of about 12 cm. A window is one without patches.
    sealed class ColorSurface
    {
        public Vector3 Origin, U, V, Normal;
        public float Width, Height;
        public int Columns, Rows, First;
        public int Room, Wall = -1, Opening = -1;
        public bool IsFloor, IsCeiling, IsWindow;
        /// Whether a point of the surface, in metres from its origin, is part of the room and no opening.
        public Func<float, float, bool> Holds = (u, v) => true;
        /// Reflected share of the light, and what the model of the light leaves unexplained, as a logarithm.
        public Vector3 Albedo;
        public Vector3[] Rest = Array.Empty<Vector3>();

        public Vector3 At(float u, float v) => Origin + u * U + v * V;

        public int Patch(Vector3 point)
        {
            var d = point - Origin;
            var i = Math.Max(0, Math.Min(Columns - 1, (int)(Vector3.Dot(d, U) / Width * Columns)));
            var j = Math.Max(0, Math.Min(Rows - 1, (int)(Vector3.Dot(d, V) / Height * Rows)));
            return j * Columns + i;
        }

        /// Between the values of the patches, the first of which stands at the given place.
        public Vector3 Between(Vector3[] values, int first, Vector3 point)
        {
            if (values.Length == 0)
                return Vector3.Zero;
            var d = point - Origin;
            var x = Math.Max(0, Math.Min(Columns - 1, Vector3.Dot(d, U) / Width * Columns - 0.5f));
            var y = Math.Max(0, Math.Min(Rows - 1, Vector3.Dot(d, V) / Height * Rows - 0.5f));
            int i = (int)x, j = (int)y, k = Math.Min(i + 1, Columns - 1), l = Math.Min(j + 1, Rows - 1);
            return Vector3.Lerp(Vector3.Lerp(values[first + j * Columns + i], values[first + j * Columns + k], x - i), Vector3.Lerp(values[first + l * Columns + i], values[first + l * Columns + k], x - i), y - j);
        }
    }

    /// Everything light can meet: the measured mesh and the clean sides of the rooms, both divided into patches.
    sealed class ColorSurfaces
    {
        const float Cell = 0.12f;

        public readonly List<ColorSurface> Sides = new List<ColorSurface>();
        public readonly List<ColorSurface> Windows = new List<ColorSurface>();
        public readonly List<Vector3> Position = new List<Vector3>(), Normal = new List<Vector3>();
        /// The side of the room a patch belongs to, or -1.
        public readonly List<int> Side = new List<int>();
        public readonly ColorWorld World;
        /// Triangle to patch, or to a side as -1 - side, or to a window as -1 - sides - window.
        readonly int[] owner;
        readonly IReadOnlyList<Room> rooms;

        public ColorSurfaces(IReadOnlyList<Room> rooms, Mesh? mesh)
        {
            this.rooms = rooms;
            var points = new List<Vector3>();
            var triangles = new List<int>();
            var owners = new List<int>();
            for (var r = 0; r < rooms.Count; r++)
                AddRoom(rooms[r], r, mesh != null);
            for (var i = 0; i < Sides.Count; i++)
                Rectangles(Sides[i], (u0, v0, u1, v1) => Quad(Sides[i], u0, v0, u1, v1, -1 - i));
            for (var i = 0; i < Windows.Count; i++)
                Quad(Windows[i], 0, 0, Windows[i].Width, Windows[i].Height, -1 - Sides.Count - i);
            foreach (var side in Sides)
            {
                (side.Columns, side.Rows) = (Math.Max(1, (int)MathF.Ceiling(side.Width / Cell)), Math.Max(1, (int)MathF.Ceiling(side.Height / Cell)));
                side.First = Position.Count;
                for (var k = 0; k < side.Columns * side.Rows; k++)
                    AddPatch(side.At((k % side.Columns + 0.5f) * side.Width / side.Columns, (k / side.Columns + 0.5f) * side.Height / side.Rows), side.Normal, Sides.IndexOf(side));
            }
            if (mesh != null)
                AddMesh(mesh);
            World = new ColorWorld(points, triangles);
            owner = owners.ToArray();

            void Quad(ColorSurface s, float u0, float v0, float u1, float v1, int of)
            {
                // Triangles as large as a wall among those of the mesh would slow down every ray.
                const float most = 0.3f;
                int columns = Math.Max(1, (int)MathF.Ceiling((u1 - u0) / most)), rows = Math.Max(1, (int)MathF.Ceiling((v1 - v0) / most)), first = points.Count;
                for (var y = 0; y <= rows; y++)
                    for (var x = 0; x <= columns; x++)
                        points.Add(s.At(u0 + (u1 - u0) * x / columns, v0 + (v1 - v0) * y / rows));
                var flip = Vector3.Dot(Vector3.Cross(s.U, s.V), s.Normal) < 0;
                for (var y = 0; y < rows; y++)
                    for (var x = 0; x < columns; x++)
                    {
                        int a = first + y * (columns + 1) + x, b = a + 1, c = a + columns + 1, d = c + 1;
                        triangles.AddRange(flip ? new[] { a, c, b, b, c, d } : new[] { a, b, c, b, d, c });
                        owners.Add(of);
                        owners.Add(of);
                    }
            }

            void AddMesh(Mesh m)
            {
                var first = points.Count;
                for (var i = 0; i + 2 < m.Positions.Length; i += 3)
                    points.Add(new Vector3(m.Positions[i], m.Positions[i + 1], m.Positions[i + 2]));
                var cells = new Dictionary<(int, int, int, int), int>();
                var sums = new List<(Vector3 Position, Vector3 Normal, float Area)>();
                var start = Position.Count;
                for (var i = 0; i < m.Triangles.Length / 3; i++)
                {
                    var (ia, ib, ic) = (first + m.Triangles[3 * i], first + m.Triangles[3 * i + 1], first + m.Triangles[3 * i + 2]);
                    var (a, b, c) = (points[ia], points[ib], points[ic]);
                    var middle = (a + b + c) / 3;
                    var normal = Vector3.Cross(b - a, c - a) / 2;
                    var area = normal.Length();
                    if (area < 1e-10f || InWindow(middle))
                        continue;
                    var abs = Vector3.Abs(normal);
                    var axis = abs.X >= abs.Y && abs.X >= abs.Z ? normal.X > 0 ? 0 : 1 : abs.Y >= abs.Z ? normal.Y > 0 ? 2 : 3 : normal.Z > 0 ? 4 : 5;
                    var key = ((int)MathF.Floor(middle.X / Cell), (int)MathF.Floor(middle.Y / Cell), (int)MathF.Floor(middle.Z / Cell), axis);
                    if (!cells.TryGetValue(key, out var cell))
                    {
                        cells[key] = cell = sums.Count;
                        sums.Add(default);
                    }
                    var sum = sums[cell];
                    sums[cell] = (sum.Position + middle * area, sum.Normal + normal, sum.Area + area);
                    triangles.Add(ia);
                    triangles.Add(ib);
                    triangles.Add(ic);
                    owners.Add(start + cell);
                }
                foreach (var (position, normal, area) in sums)
                    AddPatch(position / area, Vector3.Normalize(normal), -1);
            }
        }

        void AddPatch(Vector3 position, Vector3 normal, int side)
        {
            Position.Add(position);
            Normal.Add(normal);
            Side.Add(side);
        }

        /// Patch of a triangle, or -1 - window.
        public int PatchOf(int triangle, Vector3 point)
        {
            var o = owner[triangle];
            if (o >= 0)
                return o;
            var side = -1 - o;
            return side < Sides.Count ? Sides[side].First + Sides[side].Patch(point) : -1 - (side - Sides.Count);
        }

        /// The clean side of a room a point lies on.
        public ColorSurface? SideAt(Vector3 point, Vector3 normal)
        {
            ColorSurface? best = null;
            var closest = 0.06f;
            foreach (var s in Sides)
            {
                if (Vector3.Dot(normal, s.Normal) < 0.85f)
                    continue;
                var d = point - s.Origin;
                float away = Math.Abs(Vector3.Dot(d, s.Normal)), u = Vector3.Dot(d, s.U), v = Vector3.Dot(d, s.V);
                if (away < closest && u > -0.05f && v > -0.05f && u < s.Width + 0.05f && v < s.Height + 0.05f && s.Holds(u, v))
                    (best, closest) = (s, away);
            }
            return best;
        }

        public bool InWindow(Vector3 point, float around = 0) => Windows.Any(w =>
        {
            var d = point - w.Origin;
            float u = Vector3.Dot(d, w.U), v = Vector3.Dot(d, w.V);
            return Math.Abs(Vector3.Dot(d, w.Normal)) < 0.15f + around && u > -around && v > -around && u < w.Width + around && v < w.Height + around;
        });

        public bool InRoom(Vector3 p) => rooms.Count == 0 || rooms.Any(r => p.Y > r.Level - 0.05 && p.Y < r.Level + r.Height + 0.05 && Inside(r.Floor, p.X, p.Z));

        public static bool Inside(IReadOnlyList<Vec2> corners, double x, double z)
        {
            var inside = false;
            for (int i = 0, j = corners.Count - 1; i < corners.Count; j = i++)
                if (corners[i].Y > z != corners[j].Y > z && x < (corners[j].X - corners[i].X) * (z - corners[i].Y) / (corners[j].Y - corners[i].Y) + corners[i].X)
                    inside = !inside;
            return inside;
        }

        void AddRoom(Room room, int index, bool measured)
        {
            float x0 = (float)room.Floor.Min(c => c.X), x1 = (float)room.Floor.Max(c => c.X), z0 = (float)room.Floor.Min(c => c.Y), z1 = (float)room.Floor.Max(c => c.Y);
            float level = (float)room.Level, height = (float)room.Height;
            // Beyond the walls the rectangle is hidden anyway, so it needs no exact outline.
            bool Holds(float u, float v) => Inside(room.Floor, x0 + u, z0 + v);
            Sides.Add(new ColorSurface { Origin = new Vector3(x0, level, z0), U = Vector3.UnitX, V = Vector3.UnitZ, Normal = Vector3.UnitY, Width = x1 - x0, Height = z1 - z0, Room = index, IsFloor = true, Holds = Holds });
            Sides.Add(new ColorSurface { Origin = new Vector3(x0, level + height, z0), U = Vector3.UnitX, V = Vector3.UnitZ, Normal = -Vector3.UnitY, Width = x1 - x0, Height = z1 - z0, Room = index, IsCeiling = true, Holds = Holds });
            for (var i = 0; i < room.Walls.Count; i++)
            {
                var wall = room.Walls[i];
                var side = Upright(room, wall, 0, 0, null, height);
                (side.Room, side.Wall) = (index, i);
                var openings = wall.Openings;
                side.Holds = (u, v) => !openings.Any(o => u > o.Offset && u < o.Offset + o.Width && v > o.Sill && v < o.Sill + o.Height);
                Sides.Add(side);
                for (var k = 0; k < openings.Count; k++)
                {
                    var o = openings[k];
                    if (o.Kind == OpeningKind.Passage || o.Kind == OpeningKind.Door && measured)
                        continue;
                    var opening = Upright(room, wall, (float)o.Offset, (float)o.Sill, (float)o.Width, (float)o.Height);
                    (opening.Room, opening.Wall, opening.Opening, opening.IsWindow) = (index, i, k, o.Kind == OpeningKind.Window);
                    (opening.IsWindow ? Windows : Sides).Add(opening);
                }
            }
        }

        public static ColorSurface Upright(Room room, Wall wall, float offset, float sill, float? width, float height)
        {
            var start = new Vector3((float)wall.Start.X, (float)room.Level, (float)wall.Start.Y);
            var end = new Vector3((float)wall.End.X, (float)room.Level, (float)wall.End.Y);
            var along = Vector3.Normalize(end - start);
            var normal = Vector3.Cross(along, Vector3.UnitY);
            var middle = (start + end) / 2;
            bool Within(Vector3 n) => Inside(room.Floor, middle.X + 0.05f * n.X, middle.Z + 0.05f * n.Z);
            if (Within(-normal) && !Within(normal))
                normal = -normal;
            return new ColorSurface { Origin = start + offset * along + sill * Vector3.UnitY, U = along, V = Vector3.UnitY, Normal = normal, Width = width ?? (end - start).Length(), Height = height };
        }

        /// Cuts a side into rectangles that leave out its openings.
        void Rectangles(ColorSurface side, Action<float, float, float, float> add)
        {
            List<float> us = new List<float> { 0, side.Width }, vs = new List<float> { 0, side.Height };
            if (side.Wall >= 0 && side.Opening < 0)
                foreach (var o in rooms[side.Room].Walls[side.Wall].Openings)
                {
                    us.AddRange(new[] { (float)o.Offset, (float)(o.Offset + o.Width) });
                    vs.AddRange(new[] { (float)o.Sill, (float)(o.Sill + o.Height) });
                }
            us = us.Select(u => Math.Max(0, Math.Min(side.Width, u))).Distinct().OrderBy(u => u).ToList();
            vs = vs.Select(v => Math.Max(0, Math.Min(side.Height, v))).Distinct().OrderBy(v => v).ToList();
            for (var i = 0; i + 1 < us.Count; i++)
                for (var j = 0; j + 1 < vs.Count; j++)
                    if (side.IsFloor || side.IsCeiling || side.Holds((us[i] + us[i + 1]) / 2, (vs[j] + vs[j + 1]) / 2))
                        add(us[i], vs[j], us[i + 1], vs[j + 1]);
        }
    }
}
