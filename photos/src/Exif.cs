using System.Buffers.Binary;
using System.Text;

namespace Vistara.Photos;

/// What a photo says about itself. It is used in memory only and never written or shown.
sealed record Exif
{
    /// 1 to 8, as the standard counts them. 1 is upright.
    public int Orientation { get; init; } = 1;
    /// Relative to the diagonal of the photo, so it survives a change of size.
    public double? Focal { get; init; }
    /// Latitude, longitude and height in metres.
    public (double Latitude, double Longitude, double Height)? Place { get; init; }
    /// Photos with the same camera share one calibration.
    public string Camera { get; init; } = "";

    public static readonly Exif None = new();

    /// The diagonal of a 35 mm frame in millimetres.
    const double Diagonal = 43.267;

    public static Exif Read(byte[] jpeg)
    {
        try
        {
            foreach (var (kind, start, length) in Jpeg.Segments(jpeg))
                if (kind == 0xE1 && length > 14 && Encoding.ASCII.GetString(jpeg, start, 4) == "Exif")
                    return new Tiff(jpeg.AsMemory(start + 6, length - 6)).Read();
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or FormatException or OverflowException)
        {
            // Broken metadata is no metadata.
        }
        return None;
    }

    sealed class Tiff(ReadOnlyMemory<byte> data)
    {
        readonly bool little = data.Span[0] == (byte)'I';

        public Exif Read()
        {
            var main = Tags(Int(4));
            var photo = main.TryGetValue(0x8769, out var at) ? Tags((int)Number(at)) : [];
            double? Of(Dictionary<int, int> tags, int tag) => tags.TryGetValue(tag, out var entry) ? Number(entry) : null;

            var (width, height) = (Of(photo, 0xA002) ?? 0, Of(photo, 0xA003) ?? 0);
            double? focal = Of(photo, 0xA405) is > 0 and var full ? full / Diagonal : null;
            if (focal == null && Of(photo, 0x920A) is > 0 and var millimetres && Of(photo, 0xA20E) is > 0 and var perUnit && width > 0 && height > 0)
                focal = millimetres * perUnit / (Of(photo, 0xA210) == 3 ? 10 : 25.4) / Math.Sqrt(width * width + height * height);

            (double, double, double)? place = null;
            if (main.TryGetValue(0x8825, out var gps) && Tags((int)Number(gps)) is var where && where.ContainsKey(2) && where.ContainsKey(4))
            {
                double Degrees(int tag, int side, char negative) =>
                    (Number(where[tag]) + Number(where[tag], 1) / 60 + Number(where[tag], 2) / 3600) * (where.TryGetValue(side, out var s) && data.Span[s + 8] == negative ? -1 : 1);
                var (latitude, longitude) = (Degrees(2, 1, 'S'), Degrees(4, 3, 'W'));
                var level = where.TryGetValue(6, out var h) ? Number(h) : 0;
                if (double.IsFinite(latitude + longitude + level) && (latitude != 0 || longitude != 0))
                    place = (latitude, longitude, level);
            }
            return new Exif
            {
                Orientation = Of(main, 0x0112) is >= 1 and <= 8 and var o ? (int)o : 1,
                Focal = focal is > 0.2 and < 20 ? focal : null,
                Place = place,
                Camera = $"{Text(main, 0x010F)}|{Text(main, 0x0110)}|{focal:0.00}",
            };
        }

        /// Where the entry of each tag starts.
        Dictionary<int, int> Tags(int at)
        {
            var tags = new Dictionary<int, int>();
            for (var i = 0; i < Short(at); i++)
                tags[Short(at + 2 + i * 12)] = at + 2 + i * 12;
            return tags;
        }

        double Number(int entry, int index = 0)
        {
            var (kind, count) = (Short(entry + 2), Int(entry + 4));
            var size = kind switch { 3 => 2, 4 or 9 => 4, 5 or 10 => 8, _ => 1 };
            var at = (count * size <= 4 ? entry + 8 : Int(entry + 8)) + index * size;
            return kind switch
            {
                3 => Short(at),
                4 or 9 => Int(at),
                5 or 10 => (double)Int(at) / Int(at + 4),
                _ => data.Span[at],
            };
        }

        string Text(Dictionary<int, int> tags, int tag)
        {
            if (!tags.TryGetValue(tag, out var entry))
                return "";
            var count = Int(entry + 4);
            return Encoding.ASCII.GetString(data.Span.Slice(count <= 4 ? entry + 8 : Int(entry + 8), count)).Trim('\0', ' ');
        }

        int Short(int at) => little ? BinaryPrimitives.ReadUInt16LittleEndian(data.Span[at..]) : BinaryPrimitives.ReadUInt16BigEndian(data.Span[at..]);
        int Int(int at) => little ? BinaryPrimitives.ReadInt32LittleEndian(data.Span[at..]) : BinaryPrimitives.ReadInt32BigEndian(data.Span[at..]);
    }
}

static class Jpeg
{
    const byte Scan = 0xDA, End = 0xD9;

    /// Kind, start and length of the content of each segment, up to the end of the picture. Compressed pixels follow a segment of the kind Scan.
    /// A file that ends before the picture does is refused.
    public static IEnumerable<(byte Kind, int Start, int Length)> Segments(byte[] jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
            throw new FormatException("Not a JPEG file.");
        for (var at = 2; ; at = Next(jpeg, at))
        {
            if (at + 1 < jpeg.Length && jpeg[at] == 0xFF && jpeg[at + 1] == End)
                yield break;
            var length = at + 4 <= jpeg.Length && jpeg[at] == 0xFF ? BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(at + 2)) : 0;
            if (length < 2 || at + 2 + length > jpeg.Length)
                throw new FormatException("The picture ends early.");
            yield return (jpeg[at + 1], at + 4, length - 2);
            at += 2 + length;
        }
    }

    /// The next marker. In compressed pixels 0xFF is followed by 0 or by a number that only restarts the decoder.
    static int Next(byte[] jpeg, int at)
    {
        while (at + 1 < jpeg.Length && (jpeg[at] != 0xFF || jpeg[at + 1] is 0 or 0xFF or >= 0xD0 and <= 0xD7))
            at++;
        return at;
    }

    /// The same picture without metadata: every segment that does not describe the pixels is left out, and so is what follows the picture.
    public static byte[] Strip(byte[] jpeg)
    {
        using var clean = new MemoryStream(jpeg.Length);
        clean.Write([0xFF, 0xD8]);
        foreach (var (kind, start, length) in Segments(jpeg))
        {
            // Adobe's marker, 12 bytes, says how the colours are stored.
            var colours = kind == 0xEE && length == 12 && jpeg.AsSpan(start, 5).SequenceEqual("Adobe"u8);
            if (kind is >= 0xE0 and <= 0xEF or 0xFE && !colours)
                continue;
            clean.Write(jpeg, start - 4, (kind == Scan ? Next(jpeg, start + length) : start + length) - start + 4);
        }
        clean.Write([0xFF, End]);
        return clean.ToArray();
    }
}
