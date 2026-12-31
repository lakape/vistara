using System;

namespace Vistara.Core
{
    /// Packs 4 by 4 pixels into 8 bytes for the graphics chip. Of what ETC2 has more than ETC1 it uses the even slopes: without them smooth surfaces get steps.
    /// https://registry.khronos.org/DataFormat/specs/1.3/dataformat.1.3.html#ETC2
    static class Etc
    {
        /// How much lighter or darker than its half of the block a pixel can be.
        static readonly int[] Small = { 2, 5, 9, 13, 18, 24, 33, 47 }, Large = { 8, 17, 29, 42, 60, 80, 106, 183 };

        static readonly int[] Shine =
        {
            -3, -6, -9, -15, 2, 5, 8, 14, -3, -7, -10, -13, 2, 6, 9, 12, -2, -5, -8, -13, 1, 4, 7, 12, -2, -4, -6, -13, 1, 3, 5, 12,
            -3, -6, -8, -12, 2, 5, 7, 11, -3, -7, -9, -11, 2, 6, 8, 10, -4, -7, -8, -11, 3, 6, 7, 10, -3, -5, -8, -11, 2, 4, 7, 10,
            -2, -6, -8, -10, 1, 5, 7, 9, -2, -5, -8, -10, 1, 4, 7, 9, -2, -4, -8, -10, 1, 3, 7, 9, -2, -5, -7, -10, 1, 4, 6, 9,
            -3, -4, -7, -10, 2, 3, 6, 9, -1, -2, -3, -10, 0, 1, 2, 9, -4, -6, -8, -9, 3, 5, 7, 8, -3, -5, -7, -9, 2, 4, 6, 8,
        };

        public static int Put(byte[] into, int at, ulong block)
        {
            for (var shift = 56; shift >= 0; shift -= 8)
                into[at++] = (byte)(block >> shift);
            return at;
        }

        /// 16 pixels of red, then green, then blue, down the columns.
        public static ulong Color(ReadOnlySpan<int> pixels)
        {
            var (best, least) = (0ul, int.MaxValue);
            for (var flip = 0; flip < 2; flip++)
            {
                Span<int> sums = stackalloc int[6], codes = stackalloc int[6];
                for (var i = 0; i < 48; i++)
                    sums[Part(i, flip) * 3 + i / 16] += pixels[i];
                // Both halves have 5 bits per colour if they are alike, otherwise 4.
                var isAlike = true;
                for (var c = 0; c < 3; c++)
                {
                    (codes[c], codes[c + 3]) = (Code(sums[c], 31), Code(sums[c + 3], 31));
                    isAlike &= codes[c + 3] - codes[c] >= -4 && codes[c + 3] - codes[c] <= 3;
                }
                var block = (ulong)((isAlike ? 2 : 0) | flip) << 32;
                for (var c = 0; c < 3; c++)
                    if (isAlike)
                        block |= (ulong)(codes[c] << 3 | ((codes[c + 3] - codes[c]) & 7)) << (56 - c * 8);
                    else
                        block |= (ulong)((codes[c] = Code(sums[c], 15)) << 4 | (codes[c + 3] = Code(sums[c + 3], 15))) << (56 - c * 8);
                for (var c = 0; c < 6; c++)
                    codes[c] = isAlike ? codes[c] << 3 | codes[c] >> 2 : codes[c] * 17;
                var error = 0;
                for (var part = 0; part < 2 && error < least; part++)
                    error += Shades(pixels, flip, part, codes[part * 3], codes[part * 3 + 1], codes[part * 3 + 2], ref block);
                if (error < least)
                    (best, least) = (block, error);
            }
            var (slope, off) = Slope(pixels);
            return off < least ? slope : best;
        }

        /// The colours at a corner and a block further to both sides, and everything between them even.
        static (ulong Block, int Error) Slope(ReadOnlySpan<int> pixels)
        {
            var error = 0;
            Span<ulong> codes = stackalloc ulong[9];
            for (var c = 0; c < 3; c++)
            {
                float sum = 0, right = 0, up = 0;
                for (var i = 0; i < 16; i++)
                {
                    var value = pixels[c * 16 + i];
                    (sum, right, up) = (sum + value, right + (i / 4 - 1.5f) * value, up + (i % 4 - 1.5f) * value);
                }
                (sum, right, up) = (sum / 16, right / 20, up / 20);
                var corner = sum - 1.5f * (right + up);
                var most = c == 1 ? 127 : 63;
                Span<int> ends = stackalloc int[3];
                for (var e = 0; e < 3; e++)
                {
                    var code = Math.Max(0, Math.Min(most, (int)((corner + (e == 1 ? 4 * right : e == 2 ? 4 * up : 0)) * most / 255 + 0.5f)));
                    codes[e * 3 + c] = (ulong)code;
                    ends[e] = c == 1 ? code << 1 | code >> 6 : code << 2 | code >> 4;
                }
                for (var i = 0; i < 16; i++)
                {
                    var away = Math.Max(0, Math.Min(255, (i / 4 * (ends[1] - ends[0]) + i % 4 * (ends[2] - ends[0]) + 4 * ends[0] + 2) >> 2)) - pixels[c * 16 + i];
                    error += away * away;
                }
            }
            var (r, g, b) = (codes[0], codes[1], codes[2]);
            var block = r << 57 | (g >> 6) << 56 | (g & 63) << 49 | (b >> 5) << 48 | (b >> 3 & 3) << 43 | (b & 7) << 39
                | (codes[3] >> 1) << 34 | 1ul << 33 | (codes[3] & 1) << 32 | codes[4] << 25 | codes[5] << 19 | codes[6] << 13 | codes[7] << 6 | codes[8];
            // The chip knows it by a blue that is out of range, while red and green are not.
            block |= (block >> 58 & 1) << 63 | (block >> 50 & 1) << 55;
            block |= (block >> 43 & 3) + (block >> 40 & 3) > 3 ? 7ul << 45 : 1ul << 42;
            return (block, error);
        }

        /// The left or right half, or the lower or upper one.
        static int Part(int i, int flip) => flip == 0 ? i % 16 / 8 : i % 4 / 2;

        /// The mean of 8 pixels in steps of a colour.
        static int Code(int sum, int most) => (sum * most + 1020) / 2040;

        /// All colours get lighter by the same amount, so only the sum of the three counts.
        static int Shades(ReadOnlySpan<int> pixels, int flip, int part, int red, int green, int blue, ref ulong block)
        {
            Span<int> away = stackalloc int[8], place = stackalloc int[8];
            var (error, n) = (0, 0);
            for (var i = 0; i < 16; i++)
            {
                if (Part(i, flip) != part)
                    continue;
                int r = pixels[i] - red, g = pixels[i + 16] - green, b = pixels[i + 32] - blue;
                error += r * r + g * g + b * b;
                (away[n], place[n++]) = (r + g + b, i);
            }
            var (table, least) = (0, int.MaxValue);
            for (var t = 0; t < 8; t++)
            {
                var sum = 0;
                foreach (var a in away)
                {
                    var far = Math.Abs(a);
                    sum += Math.Min(Small[t] * (3 * Small[t] - 2 * far), Large[t] * (3 * Large[t] - 2 * far));
                }
                if (sum < least)
                    (table, least) = (t, sum);
            }
            block |= (ulong)table << (part == 0 ? 37 : 34);
            for (var i = 0; i < 8; i++)
            {
                var far = Math.Abs(away[i]);
                if (away[i] < 0)
                    block |= 1ul << (16 + place[i]);
                if (Large[table] * (3 * Large[table] - 2 * far) < Small[table] * (3 * Small[table] - 2 * far))
                    block |= 1ul << place[i];
            }
            return error + least;
        }

        public static ulong Alpha(ReadOnlySpan<int> pixels)
        {
            var (low, high) = (255, 0);
            foreach (var a in pixels)
                (low, high) = (Math.Min(low, a), Math.Max(high, a));
            // This table has a step of 0, so an even block is exact.
            if (low == high)
                return (ulong)low << 56 | 0x1dul << 48 | 0x924924924924ul;
            var (best, least) = (0ul, int.MaxValue);
            for (var table = 0; table < 16; table++)
            {
                var steps = Shine.AsSpan(table * 8, 8);
                var times = Math.Max(1, Math.Min(15, (high - low + (steps[7] - steps[3]) / 2) / (steps[7] - steps[3])));
                var middle = Math.Max(0, Math.Min(255, (low + high - (steps[7] + steps[3]) * times) / 2));
                var (block, error) = ((ulong)(middle << 8 | times << 4 | table) << 48, 0);
                for (var i = 0; i < 16 && error < least; i++)
                {
                    var (near, step) = (int.MaxValue, 0);
                    for (var s = 0; s < 8; s++)
                    {
                        var away = Math.Max(0, Math.Min(255, middle + steps[s] * times)) - pixels[i];
                        if (away * away < near)
                            (near, step) = (away * away, s);
                    }
                    error += near;
                    block |= (ulong)step << (45 - 3 * i);
                }
                if (error < least)
                    (best, least) = (block, error);
            }
            return best;
        }
    }
}