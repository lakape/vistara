using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Vistara.Core;

namespace Vistara.App
{
    /// The surfaces of a room. All of them face inwards only, so a room can be seen from outside like a doll's house.
    public static class RoomMesh
    {
        /// How deep an opening goes into the wall. The thickness of a wall is not known.
        const float Depth = 0.12f;

        public static UnityEngine.Mesh Floor(Room room, IReadOnlyList<Stairs.Hole> holes) => Flat(room, room.Level, true, holes);

        public static UnityEngine.Mesh Ceiling(Room room, IReadOnlyList<Stairs.Hole> holes) => Flat(room, room.Level + room.Height, false, holes);

        /// Never seen: a shadow starts only a few centimetres behind what throws it, on a headset and a phone more than on a PC,
        /// so under the ceiling alone the sun would shine on the top of the walls.
        public static UnityEngine.Mesh Lid(Room room, IReadOnlyList<Stairs.Hole> holes) => Flat(room, room.Level + room.Height + Above, true, holes);

        const float Above = 0.12f;

        static UnityEngine.Mesh Flat(Room room, double y, bool up, IReadOnlyList<Stairs.Hole> holes)
        {
            var corners = room.Floor.Select(c => c.ToUnity(y)).ToArray();
            var build = new Builder();
            foreach (var (a, b, c) in Triangles(corners))
            {
                IEnumerable<Vec2[]> parts = new[] { new[] { room.Floor[a], room.Floor[b], room.Floor[c] } };
                foreach (var hole in holes)
                    parts = parts.SelectMany(p => Stairs.Cut(p, hole.Outline)).ToArray();
                foreach (var part in parts)
                    for (var i = 2; i < part.Length; i++)
                        build.Triangle(part[0].ToUnity(y), part[i - 1].ToUnity(y), part[i].ToUnity(y), up ? Vector3.up : Vector3.down, p => new Vector2(p.x, p.z));
            }
            return build.Mesh();
        }

        /// The sides of the opening for stairs in this floor, down to the ceiling below. Null without stairs.
        public static UnityEngine.Mesh? Well(Room room, IReadOnlyList<Stairs.Hole> holes)
        {
            var build = new Builder();
            foreach (var hole in holes.Where(h => h.Low < room.Level))
            {
                var middle = new Vec2(hole.Outline.Average(c => c.X), hole.Outline.Average(c => c.Y));
                for (var i = 0; i < hole.Outline.Length; i++)
                {
                    var side = new Wall { Start = hole.Outline[i], End = hole.Outline[(i + 1) % hole.Outline.Length] };
                    var length = Tracing.Distance(side.Start, side.End);
                    // Where the next opening begins there is no side.
                    var cuts = holes.SelectMany(h => h.Outline).Select(c => Tracing.Beside(side, c)).Where(c => c.Away < 0.01).Select(c => c.Along).Append(0).Append(length).Where(c => c >= 0 && c <= length).OrderBy(c => c).ToArray();
                    for (var n = 1; n < cuts.Length; n++)
                    {
                        if (cuts[n] - cuts[n - 1] < 0.001)
                            continue;
                        var at = Tracing.At(side, (cuts[n] + cuts[n - 1]) / 2);
                        var away = Tracing.Distance(at, middle);
                        var beyond = new Vec2(at.X + (at.X - middle.X) / away * 0.01, at.Y + (at.Y - middle.Y) / away * 0.01);
                        if (holes.Any(h => Tracing.Contains(new Room { Floor = h.Outline }, beyond)))
                            continue;
                        var (a, b) = (Tracing.At(side, cuts[n - 1]), Tracing.At(side, cuts[n]));
                        var normal = Vector3.Cross(b.ToUnity(0) - a.ToUnity(0), Vector3.up).normalized;
                        if (Vector3.Dot(normal, middle.ToUnity(0) - at.ToUnity(0)) < 0)
                            normal = -normal;
                        build.Quad(a.ToUnity(hole.Low), b.ToUnity(hole.Low), b.ToUnity(room.Level), a.ToUnity(room.Level), normal, _ => Vector2.zero);
                    }
                }
            }
            return build.Empty ? null : build.Mesh();
        }

        const float Board = 0.04f;

        /// The boards to walk on, and what carries them, from the middle of the piece.
        public static (UnityEngine.Mesh Boards, UnityEngine.Mesh Body) Steps(StairsShape shape, Vec3 size)
        {
            const float Thick = 0.32f;
            var (boards, body) = (new Builder(), new Builder());
            foreach (var tile in Stairs.Tiles(shape, size))
            {
                var (top, low) = ((float)(tile.Top - size.Y / 2), (float)(-size.Y / 2));
                var corner = new Vec2(tile.Left, tile.Back).ToUnity(top - Board);
                var (x, z) = (new Vec2(tile.Right - tile.Left, 0).ToUnity(0), new Vec2(0, tile.Front - tile.Back).ToUnity(0));
                boards.Box(corner, x, Vector3.up * Board, z);
                var under = Mathf.Max(low, top - Thick);
                corner.y = under;
                body.Box(corner, x, Vector3.up * (top - Board - under), z);
            }
            return (boards.Mesh(), body.Mesh());
        }

        /// The wall with holes, and the inner sides of the holes.
        public static UnityEngine.Mesh Wall(Room room, Wall wall)
        {
            var (start, along, length, inward) = Frame(room, wall);
            var height = (float)room.Height;
            var build = new Builder();
            Vector3 At(float s, float y, float depth = 0) => start + along * s + Vector3.up * y - inward * depth;
            // In a hole the pattern goes on around the corner.
            void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, float aside = 0, float up = 0) =>
                build.Quad(a, b, c, d, normal, p => new Vector2(Vector3.Dot(p - start, along - inward * aside), p.y - Vector3.Dot(p - start, inward) * up));

            var holes = Holes(wall, length, height);
            foreach (var part in Around(holes, 0, length, 0, height))
                Quad(At(part.xMin, part.yMin), At(part.xMax, part.yMin), At(part.xMax, part.yMax), At(part.xMin, part.yMax), inward);
            foreach (var h in holes)
            {
                Quad(At(h.xMin, h.yMin), At(h.xMin, h.yMax), At(h.xMin, h.yMax, Depth), At(h.xMin, h.yMin, Depth), along, 1);
                Quad(At(h.xMax, h.yMin), At(h.xMax, h.yMax), At(h.xMax, h.yMax, Depth), At(h.xMax, h.yMin, Depth), -along, -1);
                Quad(At(h.xMin, h.yMin), At(h.xMax, h.yMin), At(h.xMax, h.yMin, Depth), At(h.xMin, h.yMin, Depth), Vector3.up, 0, -1);
                Quad(At(h.xMin, h.yMax), At(h.xMax, h.yMax), At(h.xMax, h.yMax, Depth), At(h.xMin, h.yMax, Depth), Vector3.down, 0, 1);
            }
            return build.Mesh();
        }

        /// Never seen: overlaps the neighbouring walls, the floor and the ceiling, so that no sun shines through the seams.
        public static UnityEngine.Mesh Shade(Room room, Wall wall)
        {
            // Closer to the wall the shadow of a headset, with points of 2 cm, lets a low sun in along the floor.
            const float behind = 0.12f, over = 0.2f;
            var (start, along, length, inward) = Frame(room, wall);
            var height = (float)room.Height;
            var build = new Builder();
            Vector3 At(float s, float y, float depth) => start + along * s + Vector3.up * y - inward * depth;
            // The sun comes from any side, and only the front of a surface throws a shadow.
            void Both(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal)
            {
                build.Quad(a, b, c, d, normal, _ => Vector2.zero);
                build.Quad(a, b, c, d, -normal, _ => Vector2.zero);
            }
            foreach (var part in Around(Holes(wall, length, height), -over, length + over, -over, height + over))
                Both(At(part.xMin, part.yMin, behind), At(part.xMax, part.yMin, behind), At(part.xMax, part.yMax, behind), At(part.xMin, part.yMax, behind), inward);
            foreach (var y in new[] { -0.02f, height + Above })
                Both(At(-over, y, -over), At(length + over, y, -over), At(length + over, y, over), At(-over, y, over), Vector3.up);
            return build.Mesh();
        }

        static Rect[] Holes(Wall wall, float length, float height) =>
            wall.Openings.Select(o => Hole(o, length, height)).Where(h => h.width > 0 && h.height > 0).ToArray();

        /// The wall in upright strips, without its holes.
        static IEnumerable<Rect> Around(Rect[] holes, float start, float end, float low, float high)
        {
            var cuts = holes.SelectMany(h => new[] { h.xMin, h.xMax }).Concat(new[] { start, end }).Distinct().OrderBy(x => x).ToArray();
            for (var i = 0; i + 1 < cuts.Length; i++)
            {
                var (left, right, from) = (cuts[i], cuts[i + 1], low);
                foreach (var hole in holes.Where(h => h.xMin < right && h.xMax > left).OrderBy(h => h.yMin))
                {
                    if (hole.yMin > from)
                        yield return Rect.MinMaxRect(left, from, right, hole.yMin);
                    from = Mathf.Max(from, hole.yMax);
                }
                if (from < high)
                    yield return Rect.MinMaxRect(left, from, right, high);
            }
        }

        /// The panes of the windows, seen from both sides. Null if there are none.
        public static UnityEngine.Mesh? Glass(Room room, Wall wall)
        {
            var (start, along, length, inward) = Frame(room, wall);
            var build = new Builder();
            foreach (var o in wall.Openings.Where(o => o.Kind == OpeningKind.Window))
            {
                var h = Hole(o, length, (float)room.Height);
                Vector3 At(float s, float y) => start + along * s + Vector3.up * y - inward * (Depth / 2);
                foreach (var normal in new[] { inward, -inward })
                    build.Quad(At(h.xMin, h.yMin), At(h.xMax, h.yMin), At(h.xMax, h.yMax), At(h.xMin, h.yMax), normal, _ => Vector2.zero);
            }
            return build.Empty ? null : build.Mesh();
        }

        /// The leaves of the doors that open into this room, standing open. Null if there are none.
        public static UnityEngine.Mesh? Doors(Room room, Wall wall)
        {
            var (start, along, length, inward) = Frame(room, wall);
            var build = new Builder();
            foreach (var o in wall.Openings.Where(o => o.Kind == OpeningKind.Door && o.OpensInward && o.Hinge != Hinge.None))
            {
                var h = Hole(o, length, (float)room.Height);
                var side = o.Hinge == Hinge.Start ? 1 : -1;
                var low = start + along * (side > 0 ? h.xMin : h.xMax) + Vector3.up * (h.yMin + 0.005f);
                build.Box(low, along * (side * 0.04f), Vector3.up * (h.height - 0.01f), inward * h.width);
            }
            return build.Empty ? null : build.Mesh();
        }

        static (Vector3 Start, Vector3 Along, float Length, Vector3 Inward) Frame(Room room, Wall wall)
        {
            var (start, end) = (wall.Start.ToUnity(room.Level), wall.End.ToUnity(room.Level));
            var along = (end - start).normalized;
            var inward = Vector3.Cross(Vector3.up, along);
            var probe = (start + end) / 2 + inward * 0.05f;
            return (start, along, Vector3.Distance(start, end), Inside(room, probe) ? inward : -inward);
        }

        /// A scan can put an opening a little outside its wall.
        static Rect Hole(Opening o, float length, float height)
        {
            var (left, low) = (Mathf.Max(0, (float)o.Offset), Mathf.Max(0, (float)o.Sill));
            return Rect.MinMaxRect(left, low, Mathf.Min(length, (float)(o.Offset + o.Width)), Mathf.Min(height, (float)(o.Sill + o.Height)));
        }

        public static bool Inside(Room room, Vector3 point)
        {
            var (p, inside) = (point.ToVistara(), false);
            for (int i = 0, j = room.Floor.Count - 1; i < room.Floor.Count; j = i++)
            {
                var (a, b) = (room.Floor[j], room.Floor[i]);
                if (a.Y > p.Z != b.Y > p.Z && p.X < (b.X - a.X) * (p.Z - a.Y) / (b.Y - a.Y) + a.X)
                    inside = !inside;
            }
            return inside;
        }

        /// Where a person can stand, or a piece of this size, as near to the middle as possible.
        public static Vector3 FreeSpot(Room room, Vector3? size = null)
        {
            Physics.SyncTransforms();
            var corners = room.Floor.Select(c => c.ToUnity(room.Level)).ToArray();
            var (low, high) = (corners.Aggregate(Vector3.Min), corners.Aggregate(Vector3.Max));
            var middle = (low + high) / 2;
            var free = middle;
            var best = float.MaxValue;
            for (var x = low.x + 0.3f; x < high.x; x += 0.25f)
                for (var z = low.z + 0.3f; z < high.z; z += 0.25f)
                {
                    var spot = new Vector3(x, (float)room.Level, z);
                    if (Inside(room, spot) && Vector3.Distance(spot, middle) < best && IsFree(spot))
                        (best, free) = (Vector3.Distance(spot, middle), spot);
                }
            // Too big for the room, but a person fits in.
            return best == float.MaxValue && size != null ? FreeSpot(room) : free;

            // The floor itself is not in the way.
            bool IsFree(Vector3 spot) => size is { } s ? !Physics.CheckBox(spot + Vector3.up * (s.y / 2 + 0.02f), Vector3.Max(s / 2 - Vector3.one * 0.01f, Vector3.one * 0.005f))
                : !Physics.CheckCapsule(spot + Vector3.up * 0.3f, spot + Vector3.up * 1.6f, 0.25f);
        }

        /// Cuts off one ear after the other. Floors have few corners.
        public static IEnumerable<(int, int, int)> Triangles(Vector3[] corners)
        {
            static float Cross(Vector3 a, Vector3 b, Vector3 c) => (b.x - a.x) * (c.z - a.z) - (b.z - a.z) * (c.x - a.x);
            var left = Enumerable.Range(0, corners.Length).ToList();
            var area = left.Sum(i => corners[i].x * corners[(i + 1) % corners.Length].z - corners[(i + 1) % corners.Length].x * corners[i].z);
            if (area < 0)
                left.Reverse();
            while (left.Count > 3)
            {
                var ear = Enumerable.Range(0, left.Count).FirstOrDefault(i =>
                {
                    var (a, b, c) = (left[(i + left.Count - 1) % left.Count], left[i], left[(i + 1) % left.Count]);
                    return Cross(corners[a], corners[b], corners[c]) > 0 && left.All(p => p == a || p == b || p == c
                        || Cross(corners[a], corners[b], corners[p]) < 0 || Cross(corners[b], corners[c], corners[p]) < 0 || Cross(corners[c], corners[a], corners[p]) < 0);
                });
                yield return (left[(ear + left.Count - 1) % left.Count], left[ear], left[(ear + 1) % left.Count]);
                left.RemoveAt(ear);
            }
            yield return (left[0], left[1], left[2]);
        }

        sealed class Builder
        {
            readonly List<Vector3> points = new List<Vector3>();
            readonly List<Vector3> normals = new List<Vector3>();
            readonly List<Vector2> uvs = new List<Vector2>();
            readonly List<int> triangles = new List<int>();

            public bool Empty => points.Count == 0;

            public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, Func<Vector3, Vector2> uv)
            {
                Triangle(a, b, c, normal, uv);
                Triangle(a, c, d, normal, uv);
            }

            public void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector3 normal, Func<Vector3, Vector2> uv)
            {
                if (Vector3.Dot(Vector3.Cross(b - a, c - a), normal) < 0)
                    (b, c) = (c, b);
                foreach (var p in new[] { a, b, c })
                {
                    triangles.Add(points.Count);
                    points.Add(p);
                    normals.Add(normal);
                    uvs.Add(uv(p));
                }
            }

            public void Box(Vector3 low, Vector3 x, Vector3 y, Vector3 z)
            {
                foreach (var (u, v, w) in new[] { (x, y, z), (y, z, x), (z, x, y) })
                {
                    Quad(low, low + u, low + u + v, low + v, -w.normalized, _ => Vector2.zero);
                    Quad(low + w, low + w + u, low + w + u + v, low + w + v, w.normalized, _ => Vector2.zero);
                }
            }

            public UnityEngine.Mesh Mesh()
            {
                var mesh = new UnityEngine.Mesh();
                mesh.SetVertices(points);
                mesh.SetNormals(normals);
                mesh.SetUVs(0, uvs);
                mesh.SetTriangles(triangles, 0);
                mesh.RecalculateTangents();
                return mesh;
            }
        }
    }
}
