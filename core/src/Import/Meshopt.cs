using System;
using System.IO;

namespace Vistara.Core
{
    /// Unpacks what EXT_meshopt_compression has packed. The extension describes the format.
    static class Meshopt
    {
        public static byte[] Unpack(byte[] data, int count, int stride, string mode, string filter)
        {
            if (count < 0 || stride <= 0 || stride > 256 || (long)count * stride > int.MaxValue)
                throw new FormatException("The size of a compressed view is not valid.");
            // The best case is a quarter of a byte for 16 elements. Anything beyond that is a file that lies about its size.
            if (count / 256 > data.Length)
                throw new FormatException("A compressed view is too short.");
            var plain = mode switch
            {
                "ATTRIBUTES" => Attributes(data, count, stride),
                "TRIANGLES" => Triangles(data, count, stride),
                "INDICES" => Indices(data, count, stride),
                _ => throw new FormatException("Unknown compression."),
            };
            switch (filter)
            {
                case "NONE":
                    break;
                case "OCTAHEDRAL":
                    Octahedral(plain, stride);
                    break;
                case "EXPONENTIAL":
                    Exponential(plain);
                    break;
                case "QUATERNION":
                    // Only animations have it, and nothing is animated here.
                    break;
                default:
                    throw new FormatException("Unknown filter.");
            }
            return plain;
        }

        static byte[] Attributes(byte[] data, int count, int stride)
        {
            Require(data.Length > stride && data[0] == 0xa0);
            var plain = new byte[count * stride];
            var last = new byte[stride];
            Array.Copy(data, data.Length - stride, last, 0, stride);
            var at = 1;
            var most = Math.Min((8192 / stride) & ~15, 256);
            var deltas = new byte[16];
            for (var first = 0; first < count; first += most)
            {
                var elements = Math.Min(count - first, most);
                var groups = (elements + 15) / 16;
                for (var k = 0; k < stride; k++)
                {
                    var header = at;
                    at += (groups + 3) / 4;
                    var value = last[k];
                    for (var g = 0; g < groups; g++)
                    {
                        Group(data, ref at, data[header + g / 4] >> (g % 4 * 2) & 3, deltas);
                        for (var i = 0; i < 16 && g * 16 + i < elements; i++)
                        {
                            var delta = deltas[i];
                            value += (byte)((delta & 1) != 0 ? ~(delta >> 1) : delta >> 1);
                            plain[(first + g * 16 + i) * stride + k] = value;
                        }
                    }
                    last[k] = value;
                }
            }
            return plain;
        }

        static void Group(byte[] data, ref int at, int bits, byte[] deltas)
        {
            if (bits == 0)
            {
                Array.Clear(deltas, 0, 16);
                return;
            }
            if (bits == 3)
            {
                Array.Copy(data, at, deltas, 0, 16);
                at += 16;
                return;
            }
            // 2 or 4 bits each. All of them set means a whole byte after the group.
            var width = bits * 2;
            var each = 8 / width;
            var most = (1 << width) - 1;
            var more = at + 16 / each;
            for (var i = 0; i < 16; i++)
            {
                var delta = data[at + i / each] >> (8 - width - i % each * width) & most;
                deltas[i] = delta == most ? data[more++] : (byte)delta;
            }
            at = more;
        }

        static byte[] Triangles(byte[] data, int count, int stride)
        {
            Require(data.Length >= 1 + count / 3 + 16 && data[0] == 0xe1 && count % 3 == 0);
            var plain = new byte[count * stride];
            var write = new BinaryWriter(new MemoryStream(plain));
            var (code, at, table) = (1, 1 + count / 3, data.Length - 16);
            uint next = 0, last = 0;
            var edges = new (uint A, uint B)[16];
            var vertices = new uint[16];
            int edge = 0, vertex = 0;

            for (var t = 0; t < count / 3; t++)
            {
                var now = data[code++];
                var (x, y) = (now >> 4, now & 15);
                uint a, b, c;
                if (x < 15)
                {
                    (a, b) = edges[(edge - 1 - x) & 15];
                    if (y == 0)
                        c = next++;
                    else if (y < 13)
                        c = vertices[(vertex - 1 - y) & 15];
                    else
                        c = last = y == 13 ? last - 1 : y == 14 ? last + 1 : Index();
                    if (y == 0 || y >= 13)
                        Vertex(c);
                    Edge(c, b);
                    Edge(a, c);
                }
                else
                {
                    var both = y < 14 ? data[table + y] : data[at++];
                    if (y >= 14 && both == 0)
                        next = 0;
                    var (z, w) = (both >> 4, both & 15);
                    a = y < 15 ? next++ : Index();
                    b = z == 0 ? next++ : z < 15 || y < 14 ? vertices[(vertex - z) & 15] : Index();
                    c = w == 0 ? next++ : w < 15 || y < 14 ? vertices[(vertex - w) & 15] : Index();
                    Vertex(a);
                    if (z == 0 || z == 15)
                        Vertex(b);
                    if (w == 0 || w == 15)
                        Vertex(c);
                    Edge(b, a);
                    Edge(c, b);
                    Edge(a, c);
                }
                Put(write, a, stride);
                Put(write, b, stride);
                Put(write, c, stride);
            }
            return plain;

            void Edge(uint a, uint b) => edges[edge++ & 15] = (a, b);
            void Vertex(uint v) => vertices[vertex++ & 15] = v;
            uint Index()
            {
                var v = Number(data, ref at);
                return last += (v & 1) != 0 ? ~(v >> 1) : v >> 1;
            }
        }

        static byte[] Indices(byte[] data, int count, int stride)
        {
            Require(data.Length >= 1 + count + 4 && data[0] == 0xd1);
            var plain = new byte[count * stride];
            var write = new BinaryWriter(new MemoryStream(plain));
            var last = new uint[2];
            var at = 1;
            for (var i = 0; i < count; i++)
            {
                var v = Number(data, ref at);
                Put(write, last[v & 1] += (v & 2) != 0 ? ~(v >> 2) : v >> 2, stride);
            }
            return plain;
        }

        static uint Number(byte[] data, ref int at)
        {
            uint number = 0;
            for (var shift = 0; shift < 35; shift += 7)
            {
                var part = data[at++];
                number |= (uint)(part & 127) << shift;
                if (part < 128)
                    break;
            }
            return number;
        }

        static void Put(BinaryWriter write, uint index, int stride)
        {
            if (stride == 2)
                write.Write((ushort)index);
            else
                write.Write(index);
        }

        /// Directions that are stored as 2 numbers.
        static void Octahedral(byte[] data, int stride)
        {
            Require(stride == 4 || stride == 8);
            var wide = stride == 8;
            var most = wide ? short.MaxValue : sbyte.MaxValue;
            for (var i = 0; i < data.Length; i += stride)
            {
                float one = Math.Max(1, Read(i, 2));
                var (x, y) = (Read(i, 0) / one, Read(i, 1) / one);
                var z = 1 - Math.Abs(x) - Math.Abs(y);
                var t = Math.Min(z, 0);
                (x, y) = (x - (x < 0 ? -t : t), y - (y < 0 ? -t : t));
                var length = (float)Math.Sqrt(x * x + y * y + z * z);
                Write(i, 0, x / length);
                Write(i, 1, y / length);
                Write(i, 2, z / length);
            }

            int Read(int at, int k) => wide ? (short)(data[at + k * 2] | data[at + k * 2 + 1] << 8) : (sbyte)data[at + k];
            void Write(int at, int k, float value)
            {
                var number = (int)Math.Round(value * most);
                if (wide)
                    (data[at + k * 2], data[at + k * 2 + 1]) = ((byte)number, (byte)(number >> 8));
                else
                    data[at + k] = (byte)number;
            }
        }

        /// 8 bits exponent and 24 bits number, both signed.
        static void Exponential(byte[] data)
        {
            for (var i = 0; i + 3 < data.Length; i += 4)
            {
                var v = BitConverter.ToInt32(data, i);
                BitConverter.GetBytes((float)(Math.Pow(2, v >> 24) * (v << 8 >> 8))).CopyTo(data, i);
            }
        }

        static void Require(bool holds)
        {
            if (!holds)
                throw new FormatException("A compressed view is not valid.");
        }
    }
}
