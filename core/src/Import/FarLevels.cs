using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace Vistara.Core
{
    /// The same model with fewer triangles, for when it is far away. It uses the corners the model has, and a few more where the texture had to be pulled.
    public sealed class FarLevels
    {
        /// Triangles, first a quarter of the model and then a sixteenth. It can be more if the shape does not allow it.
        public IReadOnlyList<int[]> Triangles { get; private set; } = Array.Empty<int[]>();
        /// The new corners come after those of the model. Each is like one of them, with another place in the texture.
        public int[] Like { get; private set; } = Array.Empty<int>();
        public Vector2[] Texture { get; private set; } = Array.Empty<Vector2>();

        public static FarLevels Of(Vector3[] positions, Vector2[] texture, int[] triangles)
        {
            var corners = new Dictionary<(Vector3, Vector2), int>();
            var places = new Dictionary<Vector3, int>();
            for (var i = positions.Length - 1; i >= 0; i--)
                corners[(positions[i], texture[i])] = places[positions[i]] = i;
            var (like, uvs) = (new List<int>(), new List<Vector2>());
            var simple = new Simplifier(positions, texture, triangles, new int[triangles.Length / 3]);
            int Find(int corner)
            {
                var key = (simple.PlaceOf(corner), simple.UvOf(corner));
                if (corners.TryGetValue(key, out var known))
                    return known;
                like.Add(places[key.Item1]);
                uvs.Add(key.Item2);
                return corners[key] = positions.Length + like.Count - 1;
            }
            var levels = new List<int[]>();
            foreach (var part in new[] { 4, 16 })
            {
                simple.Run(triangles.Length / 3 / part);
                levels.Add(Array.ConvertAll(simple.Corners, Find));
            }
            return new FarLevels { Triangles = levels, Like = like.ToArray(), Texture = uvs.ToArray() };
        }

        public byte[] Write()
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            foreach (var length in new[] { Like.Length, Triangles[0].Length, Triangles[1].Length })
                writer.Write(length);
            foreach (var number in Like.Concat(Triangles[0]).Concat(Triangles[1]))
                writer.Write(number);
            foreach (var uv in Texture)
            {
                writer.Write(uv.X);
                writer.Write(uv.Y);
            }
            writer.Flush();
            return stream.ToArray();
        }

        /// Null if it is damaged or does not belong to a model with so many corners.
        public static FarLevels? Read(byte[] file, int corners)
        {
            if (file.Length < 12)
                return null;
            using var reader = new BinaryReader(new MemoryStream(file));
            var (more, near, far) = (reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
            if (more < 0 || near < 0 || far < 0 || near % 3 != 0 || far % 3 != 0 || 12 + 12L * more + 4L * near + 4L * far != file.Length)
                return null;
            int[] Numbers(int count) => Enumerable.Range(0, count).Select(_ => reader.ReadInt32()).ToArray();
            var read = new FarLevels { Like = Numbers(more), Triangles = new[] { Numbers(near), Numbers(far) } };
            read.Texture = Enumerable.Range(0, more).Select(_ => new Vector2(reader.ReadSingle(), reader.ReadSingle())).ToArray();
            return read.Like.All(c => c >= 0 && c < corners) && read.Triangles.All(l => l.All(c => c >= 0 && c < corners + more)) ? read : null;
        }
    }
}