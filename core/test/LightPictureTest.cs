using Vistara.Core;
using Xunit;

public class LightPictureTest
{
    static readonly int[] Steps = [2, 8, 5, 17, 9, 29, 13, 42, 18, 60, 24, 80, 33, 106, 47, 183];

    [Fact]
    public void A_headset_sees_nearly_the_same_picture()
    {
        const int side = 256;
        var rgb = new byte[side * side * 3];
        var random = new Random(1);
        for (var i = 0; i < rgb.Length; i++)
            rgb[i] = (byte)(128 + 90 * Math.Sin(i / 3 % side * 0.05 + i % 3) * Math.Cos(i / 3 / side * 0.03) + ((i / 3 % side / 32 + i / 3 / side / 32) % 2) * 25 + random.Next(6));
        var file = ColorFiles.WritePng(new Vistara.Core.Picture(side, side, rgb));

        var plain = LightPicture.Read(file, file.Length, false)!;
        // The last row of the file is the first one here.
        Assert.Equal([.. rgb.AsSpan((side - 1) * side * 3, 3), 255], plain.Levels[..4]);
        Assert.Equal((side * side * 4 - 1) / 3 * 4, plain.Levels.Length);
        var packed = LightPicture.Read(file, file.Length, true)!;
        Assert.Equal((true, false, plain.Levels.Length / 8 + 14), (packed.IsPacked, packed.HasAlpha, packed.Levels.Length));
        Assert.InRange(Likeness(packed.Levels, plain.Levels, side, false), 36, 99);

        // A smooth surface must not get steps.
        var smooth = new byte[side * side * 4];
        for (var i = 0; i < smooth.Length; i++)
            smooth[i] = (byte)(i % 4 == 3 ? 255 : 90 + (i % 4 + 1) * (i / 4 % side) / 8 + (2 - i % 4) * (i / 4 / side) / 5);
        Assert.InRange(Likeness(LightPicture.Of([.. smooth], side, side, true).Levels, smooth, side, false), 46, 99);

        // An edge that shines through, and even parts that have to stay exact.
        for (var i = 0; i < side * side; i++)
            plain.Levels[i * 4 + 3] = (byte)Math.Clamp((i % side - i / side) * 6, 0, 255);
        packed = LightPicture.Of([.. plain.Levels], side, side, true);
        Assert.True(packed.HasAlpha);
        Assert.InRange(Likeness(packed.Levels, plain.Levels, side, true), 36, 99);

        using var kept = new MemoryStream();
        packed.Write(kept);
        Assert.Equal(packed.Levels, LightPicture.Kept(new MemoryStream(kept.ToArray()))!.Levels);
        Assert.Null(LightPicture.Kept(new MemoryStream(kept.ToArray()[..^1])));
        Assert.Null(LightPicture.Read(file, 1000, true));
    }

    /// In decibels, for the largest copy.
    static double Likeness(byte[] packed, byte[] plain, int side, bool hasAlpha)
    {
        double sum = 0;
        var (at, count) = (0, 0);
        for (var y = 0; y < side; y += 4)
            for (var x = 0; x < side; x += 4)
            {
                if (hasAlpha)
                    at += 8;
                var pixels = Unpack(packed.AsSpan(at, 8));
                at += 8;
                for (var i = 0; i < 48; i++, count++)
                    sum += Math.Pow(pixels[i] - plain[((y + i / 3 % 4) * side + x + i / 3 / 4) * 4 + i % 3], 2);
            }
        return 10 * Math.Log10(255 * 255 / (sum / count));
    }

    static int[] Unpack(ReadOnlySpan<byte> b)
    {
        var bits = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(b[4..]);
        var pixels = new int[48];
        var blue = (b[2] >> 3) + ((b[2] & 7) << 29 >> 29);
        if ((b[3] & 2) != 0 && blue is < 0 or > 31)
        {
            var all = System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(b);
            int Bits(int from, int count) => (int)(all >> from & (1ul << count) - 1);
            int[] codes = [Bits(57, 6), Bits(56, 1) << 6 | Bits(49, 6), Bits(48, 1) << 5 | Bits(43, 2) << 3 | Bits(39, 3), Bits(34, 5) << 1 | Bits(32, 1), Bits(25, 7), Bits(19, 6), Bits(13, 6), Bits(6, 7), Bits(0, 6)];
            var ends = codes.Select((c, i) => i % 3 == 1 ? c << 1 | c >> 6 : c << 2 | c >> 4).ToArray();
            for (var i = 0; i < 48; i++)
                pixels[i] = Math.Clamp((i / 12 * (ends[3 + i % 3] - ends[i % 3]) + i / 3 % 4 * (ends[6 + i % 3] - ends[i % 3]) + 4 * ends[i % 3] + 2) >> 2, 0, 255);
            return pixels;
        }
        for (var i = 0; i < 16; i++)
        {
            var second = (b[3] & 1) == 0 ? i / 8 : i % 4 / 2;
            var table = second == 0 ? b[3] >> 5 : b[3] >> 2 & 7;
            var step = Steps[table * 2 + (int)(bits >> i & 1)] * ((bits >> (16 + i) & 1) != 0 ? -1 : 1);
            for (var c = 0; c < 3; c++)
            {
                var alike = (b[c] >> 3) + second * ((b[c] & 7) << 29 >> 29);
                Assert.InRange(alike, 0, (b[3] & 2) != 0 ? 31 : 99);
                var start = (b[3] & 2) != 0 ? alike << 3 | alike >> 2 : (second == 0 ? b[c] >> 4 : b[c] & 15) * 17;
                pixels[i * 3 + c] = Math.Clamp(start + step, 0, 255);
            }
        }
        return pixels;
    }
}
