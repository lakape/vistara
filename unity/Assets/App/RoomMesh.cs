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

        public static UnityEngine.Mesh Floor(Room room) => Flat(room, room.Level, true);

        public static UnityEngine.Mesh Ceiling(Room room) => Flat(room, room.Level + room.Height, false);

        /// Never seen: a shadow starts only a few centimetres behind what throws it, on a headset and a phone more than on a PC,
        /// so under the ceiling alone the sun would shine on the top of the walls.
        public static UnityEngine.Mesh Lid(Room room) => Flat(room, room.Level + room.Height + Above, true);

        const float Above = 0.12f;

        static UnityEngine.Mesh Flat(Room room, double y, bool up)
        {
            var corners = room.Floor.Select(c => c.ToUnity(y)).ToArray();
            var build = new Builder();
            foreach (var (a, b, c) in Triangles(corners))
                build.Triangle(corners[a], corners[b], corners[c], up ? Vector3.up : Vector3.down, p => new Vector2(p.x, p.z));
            return build.Mesh();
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
            const float behind = 0.07f, over = 0.15f;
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
