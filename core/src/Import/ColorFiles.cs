using System;
using System.IO;
using System.IO.Compression;
using BitMiracle.LibJpeg.Classic;

namespace Vistara.Core
{
    /// 8 bit per channel, red first, rows from the top.
    sealed class Picture
    {
        public Picture(int width, int height, byte[] rgb) => (Width, Height, Rgb) = (width, height, rgb);
        public int Width { get; }
        public int Height { get; }
        public byte[] Rgb { get; }
    }

    /// Reads and writes the pictures of a scan. A file may come from another device: nothing is allocated by its header alone.
    static class ColorFiles
    {
        const int MaxSide = 8192;
        const int MaxPixels = 32_000_000;
        const long MaxFile = 64_000_000;

        public static Picture ReadJpeg(string file, int width, int height)
        {
            if (width > MaxSide || height > MaxSide || (long)width * height > MaxPixels)
                throw new FormatException("Photo is too large.");
            var bytes = ReadFile(file);
            return ReadJpeg(bytes, bytes.Length, (width, height));
        }

        /// Of any size, unless one is given.
        public static Picture ReadJpeg(byte[] bytes, int length, (int, int)? size = null)
        {
            try
            {
                var jpeg = new jpeg_decompress_struct(new Strict());
                jpeg.jpeg_stdio_src(new MemoryStream(bytes, 0, length, false));
                jpeg.jpeg_read_header(true);
                var (width, height) = (jpeg.Image_width, jpeg.Image_height);
                if (size != null && size != (width, height))
                    throw new FormatException("Photo has another size than the scan says.");
                if (width > MaxSide || height > MaxSide || (long)width * height > MaxPixels)
                    throw new FormatException("Photo is too large.");
                jpeg.Out_color_space = J_COLOR_SPACE.JCS_RGB;
                jpeg.jpeg_start_decompress();
                if (jpeg.Output_width != width || jpeg.Output_height != height || jpeg.Output_components != 3)
                    throw new FormatException("Photo is not a colour picture.");
                var rgb = new byte[width * height * 3];
                var row = new[] { new byte[width * 3] };
                for (var y = 0; y < height; y++)
                {
                    jpeg.jpeg_read_scanlines(row, 1);
                    Buffer.BlockCopy(row[0], 0, rgb, y * width * 3, width * 3);
                }
                jpeg.jpeg_finish_decompress();
                return new Picture(width, height, rgb);
            }
            // The decoder answers broken data with many kinds of exceptions.
            catch (Exception e) when (!(e is FormatException || e is OutOfMemoryException))
            {
                throw new FormatException("Photo is broken.", e);
            }
        }

        /// The decoder only warns about missing data and leaves grey areas.
        sealed class Strict : jpeg_error_mgr
        {
            public override void error_exit() => throw new FormatException("Photo is broken.");
            public override void emit_message(int level)
            {
                if (level < 0)
                    throw new FormatException("Photo is broken.");
            }
            public override void output_message() { }
        }

        static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };

        /// 16 bit grey, not interlaced: the depth of a scan.
        public static ushort[] ReadDepth(string file, out int width, out int height)
        {
            var bytes = ReadFile(file);
            var raw = ReadPng(bytes, bytes.Length, "Depth", true, out width, out height, out _);
            var depth = new ushort[width * height];
            for (var i = 0; i < depth.Length; i++)
                depth[i] = (ushort)(raw[2 * i] << 8 | raw[2 * i + 1]);
            Spare.Give(raw);
            return depth;
        }

        /// The bytes of the pixels, rows from the top: 16 bit grey for a depth, otherwise red, green, blue and perhaps alpha with 8 bit. Not interlaced. The array is a spare one and can be longer.
        public static byte[] ReadPng(byte[] bytes, int size, string name, bool isDepth, out int width, out int height, out int step)
        {
            width = height = step = 0;
            var (packed, count) = (Spare.Take(size), 0);
            var ended = false;
            if (size < 8 || !bytes.AsSpan(0, 8).SequenceEqual(Signature))
                throw new FormatException(name + " is not a PNG.");
            for (var at = 8; at < size && !ended;)
            {
                if (at + 12 > size)
                    throw new FormatException(name + " is cut off.");
                long length = Number(bytes, at);
                if (length > size - at - 12)
                    throw new FormatException(name + " is cut off.");
                var n = (int)length;
                if (Crc(bytes, at + 4, n + 4) != Number(bytes, at + 8 + n))
                    throw new FormatException(name + " is damaged.");
                var kind = Number(bytes, at + 4);
                if (kind == Kind("IHDR"))
                {
                    if (n != 13 || Number(bytes, at + 8) > MaxSide || Number(bytes, at + 12) > MaxSide)
                        throw new FormatException(name + " has a wrong size.");
                    (width, height) = ((int)Number(bytes, at + 8), (int)Number(bytes, at + 12));
                    step = (bytes[at + 16], bytes[at + 17]) switch { (16, 0) => 2, (8, 2) => 3, (8, 6) => 4, _ => 0 };
                    if (step == 0 || isDepth != (step == 2) || bytes[at + 20] != 0)
                        throw new FormatException(name + " is of another kind.");
                }
                else if (kind == Kind("tRNS") && !isDepth)
                    throw new FormatException(name + " is of another kind.");
                else if (kind == Kind("IDAT"))
                {
                    Buffer.BlockCopy(bytes, at + 8, packed, count, n);
                    count += n;
                }
                else if (kind == Kind("IEND"))
                    ended = true;
                at += n + 12;
            }
            // Deflate shrinks at most 1032 times, so a small file cannot ask for much memory.
            var stride = width * step;
            if (!ended || width == 0 || height == 0 || (stride + 1L) * height > count * 1032L)
                throw new FormatException(name + " is cut off.");
            if ((long)width * height > MaxPixels)
                throw new FormatException(name + " is too large.");
            var pixels = Spare.Take(stride * height);
            // Each row comes after a byte that says how it was filtered.
            var (row, above) = (new byte[stride + 1], new byte[stride]);
            try
            {
                using var inflate = new DeflateStream(new MemoryStream(packed, 2, Math.Max(0, count - 2)), CompressionMode.Decompress);
                for (var y = 0; y < height; y++)
                {
                    for (var at = 0; at < row.Length;)
                    {
                        var read = inflate.Read(row, at, row.Length - at);
                        if (read == 0)
                            throw new FormatException(name + " is cut off.");
                        at += read;
                    }
                    var filter = row[0];
                    if (filter > 4)
                        throw new FormatException(name + " is broken.");
                    for (var x = 0; x < stride && filter > 0; x++)
                    {
                        int left = x >= step ? row[x + 1 - step] : 0, up = above[x], corner = x >= step ? above[x - step] : 0;
                        row[x + 1] += (byte)(filter switch { 1 => left, 2 => up, 3 => (left + up) / 2, _ => Paeth(left, up, corner) });
                    }
                    Buffer.BlockCopy(row, 1, above, 0, stride);
                    Buffer.BlockCopy(row, 1, pixels, y * stride, stride);
                }
            }
            catch (InvalidDataException e)
            {
                throw new FormatException(name + " is broken.", e);
            }
            Spare.Give(packed);
            return pixels;
        }

        public static byte[] WritePng(Picture picture) => WritePng(picture.Width, picture.Height, 8, 2, 3, picture.Rgb);

        public static byte[] WriteDepth(int width, int height, ushort[] depth)
        {
            var bytes = new byte[depth.Length * 2];
            for (var i = 0; i < depth.Length; i++)
                (bytes[2 * i], bytes[2 * i + 1]) = ((byte)(depth[i] >> 8), (byte)depth[i]);
            return WritePng(width, height, 16, 0, 2, bytes);
        }

        static byte[] WritePng(int width, int height, byte bits, byte colors, int step, byte[] pixels)
        {
            var file = new MemoryStream();
            file.Write(Signature, 0, 8);
            var header = new byte[13];
            Number(header, 0, (uint)width);
            Number(header, 4, (uint)height);
            (header[8], header[9]) = (bits, colors);
            Chunk(file, "IHDR", header, 13);

            var data = new MemoryStream();
            data.WriteByte(0x78);
            data.WriteByte(0x9c);
            uint a = 1, b = 0;
            using (var deflate = new DeflateStream(data, CompressionLevel.Optimal, true))
            {
                var stride = width * step;
                var row = new byte[stride + 1];
                row[0] = 4;
                for (var y = 0; y < height; y++)
                {
                    for (var x = 0; x < stride; x++)
                    {
                        var i = y * stride + x;
                        int left = x >= step ? pixels[i - step] : 0, up = y > 0 ? pixels[i - stride] : 0, corner = x >= step && y > 0 ? pixels[i - stride - step] : 0;
                        row[x + 1] = (byte)(pixels[i] - Paeth(left, up, corner));
                    }
                    deflate.Write(row, 0, row.Length);
                    for (var i = 0; i < row.Length;)
                    {
                        for (var end = Math.Min(row.Length, i + 5000); i < end; i++)
                            b += a += row[i];
                        a %= 65521;
                        b %= 65521;
                    }
                }
            }
            var sum = new byte[4];
            Number(sum, 0, b << 16 | a);
            data.Write(sum, 0, 4);
            Chunk(file, "IDAT", data.GetBuffer(), (int)data.Length);
            Chunk(file, "IEND", sum, 0);
            return file.ToArray();
        }

        static byte[] ReadFile(string file)
        {
            using var stream = File.OpenRead(file);
            if (stream.Length > MaxFile)
                throw new FormatException("Picture is too large.");
            var bytes = new byte[stream.Length];
            for (var at = 0; at < bytes.Length;)
            {
                var read = stream.Read(bytes, at, bytes.Length - at);
                if (read == 0)
                    throw new EndOfStreamException();
                at += read;
            }
            return bytes;
        }

        static int Paeth(int left, int up, int corner)
        {
            int a = Math.Abs(up - corner), b = Math.Abs(left - corner), c = Math.Abs(left + up - 2 * corner);
            return a <= b && a <= c ? left : b <= c ? up : corner;
        }

        static void Chunk(Stream file, string kind, byte[] data, int length)
        {
            var chunk = new byte[length + 12];
            Number(chunk, 0, (uint)length);
            Number(chunk, 4, Kind(kind));
            Buffer.BlockCopy(data, 0, chunk, 8, length);
            Number(chunk, length + 8, Crc(chunk, 4, length + 4));
            file.Write(chunk, 0, chunk.Length);
        }

        static uint Kind(string name) => (uint)(name[0] << 24 | name[1] << 16 | name[2] << 8 | name[3]);

        static uint Number(byte[] bytes, int at) => (uint)(bytes[at] << 24 | bytes[at + 1] << 16 | bytes[at + 2] << 8 | bytes[at + 3]);

        static void Number(byte[] bytes, int at, uint value) =>
            (bytes[at], bytes[at + 1], bytes[at + 2], bytes[at + 3]) = ((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);

        static readonly uint[] CrcTable = MakeCrcTable();

        static uint[] MakeCrcTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                var c = n;
                for (var k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xedb88320 ^ c >> 1 : c >> 1;
                table[n] = c;
            }
            return table;
        }

        static uint Crc(byte[] bytes, int start, int length)
        {
            var c = 0xffffffff;
            for (var i = start; i < start + length; i++)
                c = CrcTable[(c ^ bytes[i]) & 255] ^ c >> 8;
            return ~c;
        }
    }
}
