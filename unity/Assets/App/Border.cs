using UnityEngine;
using UnityEngine.Rendering;
using Vistara.Core;

namespace Vistara.App
{
    /// The only place where Vistara (right-handed) and Unity (left-handed) meet. X is mirrored, as glTFast does with models.
    public static class Border
    {
        public static Vector3 ToUnity(this Vec3 v) => new Vector3(-(float)v.X, (float)v.Y, (float)v.Z);

        public static Vec3 ToVistara(this Vector3 v) => new Vec3(-v.x, v.y, v.z);

        /// A corner of a floor: X and Z at a height.
        public static Vector3 ToUnity(this Vec2 v, double y) => new Vector3(-(float)v.X, (float)y, (float)v.Y);

        public static Quaternion ToUnity(this Rotation r) => new Quaternion((float)r.X, -(float)r.Y, -(float)r.Z, (float)r.W);

        public static Rotation ToVistara(this Quaternion q) => new Rotation(q.x, -q.y, -q.z, q.w);

        /// A size has no direction.
        public static Vector3 SizeToUnity(this Vec3 v) => new Vector3((float)v.X, (float)v.Y, (float)v.Z);

        public static UnityEngine.Mesh ToUnity(this Core.Mesh mesh)
        {
            var points = new Vector3[mesh.Positions.Length / 3];
            for (var i = 0; i < points.Length; i++)
                points[i] = new Vector3(-mesh.Positions[3 * i], mesh.Positions[3 * i + 1], mesh.Positions[3 * i + 2]);
            var result = new UnityEngine.Mesh { indexFormat = points.Length > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16, vertices = points };
            if (mesh.Uvs is { } uvs)
            {
                var uv = new Vector2[points.Length];
                for (var i = 0; i < uv.Length; i++)
                    uv[i] = new Vector2(uvs[2 * i], 1 - uvs[2 * i + 1]);
                result.uv = uv;
            }
            // Unity wants the front clockwise.
            var triangles = (int[])mesh.Triangles.Clone();
            for (var i = 0; i < triangles.Length; i += 3)
                (triangles[i + 1], triangles[i + 2]) = (triangles[i + 2], triangles[i + 1]);
            result.triangles = triangles;
            result.RecalculateNormals();
            result.RecalculateBounds();
            return result;
        }
    }
}
