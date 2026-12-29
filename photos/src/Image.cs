using System.Buffers.Binary;
using System.IO.Compression;
using StbImageSharp;
using StbImageWriteSharp;

namespace Vistara.Photos;

/// 3 bytes per pixel, red, green, blue.
sealed record Image(int Width, int Height, byte[] Pixels)
{
    /// JPEG or PNG. The decoder waits forever for the rest of a file that ends early, so that is looked at first.
    public static Image Decode(byte[] file)
    {
        if (file.AsSpan().StartsWith(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }))
        {
            if (file.AsSpan().LastIndexOf("IEND"u8) < 0)
                throw new FormatException("The picture ends early.");
        }
        else
            file = Jpeg.Strip(file);
        var read = ImageResult.FromMemory(file, StbImageSharp.ColorComponents.RedGreenBlue);
        return new Image(read.Width, read.Height, read.Data);
    }

    /// With white behind what is clear, and how much each pixel covers if the file can say that.
    public static (Image Picture, byte[]? Cover) OnWhite(byte[] file)
    {
        var picture = Decode(file);
        if (file[0] != 0x89)
            return (picture, null);
        var clear = ImageResult.FromMemory(file, StbImageSharp.ColorComponents.RedGreenBlueAlpha).Data;
        for (var i = 0; i < picture.Pixels.Length; i++)
            picture.Pixels[i] = (byte)((clear[i / 3 * 4 + i % 3] * clear[i / 3 * 4 + 3] + 255 * (255 - clear[i / 3 * 4 + 3])) / 255);
        return (picture, [.. Enumerable.Range(0, picture.Width * picture.Height).Select(i => clear[i * 4 + 3])]);
    }

    public void SaveJpeg(string file)
    {
        using var stream = File.Create(file);
        new ImageWriter().WriteJpg(Pixels, Width, Height, StbImageWriteSharp.ColorComponents.RedGreenBlue, stream, 95);
    }

    public void SavePng(string file)
    {
        using var stream = File.Create(file);
        new ImageWriter().WritePng(Pixels, Width, Height, StbImageWriteSharp.ColorComponents.RedGreenBlue, stream);
    }

    /// Turns the picture upright. Orientation is that of Exif.
    public Image Upright(int orientation)
    {
        if (orientation is < 2 or > 8)
            return this;
        var (w, h) = orientation >= 5 ? (Height, Width) : (Width, Height);
        var turned = new byte[Pixels.Length];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var (sx, sy) = orientation switch
                {
                    2 => (w - 1 - x, y),
                    3 => (w - 1 - x, h - 1 - y),
                    4 => (x, h - 1 - y),
                    5 => (y, x),
                    6 => (y, w - 1 - x),
                    7 => (h - 1 - y, w - 1 - x),
                    _ => (h - 1 - y, x),
                };
                Pixels.AsSpan((sy * Width + sx) * 3, 3).CopyTo(turned.AsSpan((y * w + x) * 3));
            }
        return new Image(w, h, turned);
    }

    /// Each new pixel is the mean of the area it covers.
    public Image Resize(int width, int height)
    {
        if (width == Width && height == Height)
            return this;
        var (columns, rows) = (Cover(Width, width), Cover(Height, height));
        var narrow = new float[width * Height * 3];
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < width; x++)
                foreach (var (from, share) in columns[x])
                    for (var c = 0; c < 3; c++)
                        narrow[(y * width + x) * 3 + c] += share * Pixels[(y * Width + from) * 3 + c];
        var small = new byte[width * height * 3];
        var line = new float[width * 3];
        for (var y = 0; y < height; y++)
        {
            Array.Clear(line);
            foreach (var (from, share) in rows[y])
                for (var i = 0; i < line.Length; i++)
                    line[i] += share * narrow[from * line.Length + i];
            for (var i = 0; i < line.Length; i++)
                small[y * line.Length + i] = (byte)Math.Clamp(line[i] + 0.5f, 0, 255);
        }
        return new Image(width, height, small);
    }

    /// Fits into a square of this size. A smaller picture stays as it is.
    public Image Shrink(int size)
    {
        var scale = (double)size / Math.Max(Width, Height);
        return scale >= 1 ? this : Resize(Math.Max(1, (int)Math.Round(Width * scale)), Math.Max(1, (int)Math.Round(Height * scale)));
    }

    public float[] Grey()
    {
        var grey = new float[Width * Height];
        for (var i = 0; i < grey.Length; i++)
            grey[i] = 0.299f * Pixels[i * 3] + 0.587f * Pixels[i * 3 + 1] + 0.114f * Pixels[i * 3 + 2];
        return grey;
    }

    static (int From, float Share)[][] Cover(int from, int to)
    {
        var step = (double)from / to;
        return [.. Enumerable.Range(0, to).Select(i =>
        {
            var (low, high) = (i * step, (i + 1) * step);
            if (step < 1)
            {
                // Larger than before: between the 2 nearest pixels.
                var middle = Math.Clamp((low + high) / 2 - 0.5, 0, from - 1);
                var (first, part) = ((int)middle, (float)(middle - (int)middle));
                return new[] { (first, 1 - part), (Math.Min(first + 1, from - 1), part) };
            }
            return [.. Enumerable.Range((int)low, Math.Min(from, (int)Math.Ceiling(high)) - (int)low)
                .Select(k => (k, (float)((Math.Min(k + 1, high) - Math.Max(k, low)) / step)))];
        })];
    }

    /// depth/<name>.png: 16 bit grey, millimetres, 0 is unknown.
    public static void SaveDepth(string file, int width, int height, float[] metres)
    {
        var rows = new byte[height * (1 + width * 2)];
        for (var y = 0; y < height; y++)
        {
            var row = rows.AsSpan(y * (1 + width * 2), 1 + width * 2);
            // Differences to the row above pack far better.
            row[0] = 2;
            for (var x = 0; x < width; x++)
            {
                var (now, above) = (Millimetres(metres[y * width + x]), y > 0 ? Millimetres(metres[(y - 1) * width + x]) : 0);
                row[1 + x * 2] = (byte)((now >> 8) - (above >> 8));
                row[2 + x * 2] = (byte)((now & 255) - (above & 255));
            }
        }
        using var png = File.Create(file);
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, width);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), height);
        head[8] = 16;
        Chunk("IHDR"u8, head);
        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.Optimal, true))
            zip.Write(rows);
        Chunk("IDAT"u8, packed.ToArray());
        Chunk("IEND"u8, []);

        // What lies farther away than 65 m has no place in the file.
        static int Millimetres(float metres) => metres is > 0 and < 65.5f ? (int)(metres * 1000 + 0.5f) : 0;

        void Chunk(ReadOnlySpan<byte> type, byte[] data)
        {
            byte[] body = [.. type, .. data];
            var number = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
            png.Write(number);
            png.Write(body);
            var crc = uint.MaxValue;
            foreach (var b in body)
            {
                crc ^= b;
                for (var k = 0; k < 8; k++)
                    crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
            }
            BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
            png.Write(number);
        }
    }
}
