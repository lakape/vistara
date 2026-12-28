using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Vistara.Core
{
    /// mesh.ply as docs/architecture.md describes it. The file comes from another device, so nothing in it is trusted.
    public static class Ply
    {
        const int VertexBytes = 12;
        const int FaceBytes = 1 + 12 + 1;
        const int Block = 4096;
        /// No home is larger, and a wild number would stretch every grid the import builds.
        const float Farthest = 1000;

        public static Mesh Read(string file)
        {
            using var stream = File.OpenRead(file);
            return Read(stream);
        }

        /// The stream needs a length: the counts of the header are checked against it before anything is allocated.
        public static Mesh Read(Stream stream)
        {
            var (vertices, faces) = ReadHeader(stream);
            if (vertices > int.MaxValue / 3 || faces > int.MaxValue / 3
                || stream.Length - stream.Position != vertices * VertexBytes + faces * FaceBytes)
                throw new FormatException("mesh.ply: the counts do not match the file.");

            var positions = new float[vertices * 3];
            ReadBlocks(stream, (int)vertices, VertexBytes, (bytes, at, i) =>
            {
                for (var k = 0; k < 3; k++)
                {
                    var value = BitConverter.ToSingle(bytes, at + k * 4);
                    // Also false for NaN.
                    if (!(Math.Abs(value) <= Farthest))
                        throw new FormatException("mesh.ply: a vertex is out of range.");
                    positions[i * 3 + k] = value;
                }
            });
            var triangles = new int[faces * 3];
            var classes = new byte[faces];
            ReadBlocks(stream, (int)faces, FaceBytes, (bytes, at, i) =>
            {
                if (bytes[at] != 3)
                    throw new FormatException("mesh.ply: a face is not a triangle.");
                for (var k = 0; k < 3; k++)
                {
                    var corner = BitConverter.ToInt32(bytes, at + 1 + k * 4);
                    if (corner < 0 || corner >= vertices)
                        throw new FormatException("mesh.ply: a face names a missing vertex.");
                    triangles[i * 3 + k] = corner;
                }
                // A class of a later version is no class.
                classes[i] = bytes[at + 13] <= 7 ? bytes[at + 13] : (byte)0;
            });
            return new Mesh(positions, triangles, null, classes);
        }

        public static void Write(Stream stream, Mesh mesh)
        {
            var faces = mesh.Triangles.Length / 3;
            var header = Encoding.ASCII.GetBytes(string.Join("\n", Header(mesh.Positions.Length / 3, faces)) + "\n");
            stream.Write(header, 0, header.Length);
            using var writer = new BinaryWriter(stream, Encoding.ASCII, true);
            foreach (var p in mesh.Positions)
                writer.Write(p);
            for (var i = 0; i < faces; i++)
            {
                writer.Write((byte)3);
                for (var k = 0; k < 3; k++)
                    writer.Write(mesh.Triangles[i * 3 + k]);
                writer.Write(mesh.Classes?[i] ?? 0);
            }
        }

        static string[] Header(long vertices, long faces) => new[]
        {
            "ply", "format binary_little_endian 1.0",
            "element vertex " + vertices, "property float x", "property float y", "property float z",
            "element face " + faces, "property list uchar int vertex_indices", "property uchar class",
            "end_header",
        };

        static (long vertices, long faces) ReadHeader(Stream stream)
        {
            var lines = new string[Header(0, 0).Length];
            for (var i = 0; i < lines.Length;)
            {
                var line = ReadLine(stream);
                if (!line.StartsWith("comment", StringComparison.Ordinal))
                    lines[i++] = line;
            }
            var (vertices, faces) = (Count(lines[2]), Count(lines[6]));
            if (!lines.SequenceEqual(Header(vertices, faces)))
                throw new FormatException("mesh.ply: unknown header.");
            return (vertices, faces);

            static long Count(string line) => uint.TryParse(line.Split(' ').Last(), out var count) ? count : 0;
        }

        static string ReadLine(Stream stream)
        {
            var line = new StringBuilder();
            for (var c = stream.ReadByte(); c != '\n'; c = stream.ReadByte())
            {
                if (c < 0 || line.Length > 200)
                    throw new FormatException("mesh.ply: no header.");
                line.Append((char)c);
            }
            return line.ToString();
        }

        static void ReadBlocks(Stream stream, int count, int size, Action<byte[], int, int> read)
        {
            var bytes = new byte[Block * size];
            for (var i = 0; i < count; i += Block)
            {
                var items = Math.Min(Block, count - i);
                for (var have = 0; have < items * size;)
                {
                    var got = stream.Read(bytes, have, items * size - have);
                    if (got == 0)
                        throw new FormatException("mesh.ply: the file ends early.");
                    have += got;
                }
                for (var k = 0; k < items; k++)
                    read(bytes, k * size, i + k);
            }
        }
    }
}
