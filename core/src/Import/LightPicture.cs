using System;
using System.IO;

namespace Vistara.Core
{
    /// A picture of a model as the graphics chip of a headset or phone wants it, with its smaller copies for far away. Made without the chip, so it can be done beside the frames.
    public sealed class LightPicture
    {
        public int Width { get; private set; }
        public int Height { get; private set; }
        /// In ETC2, with 4 bits per pixel, or 8 with alpha. Otherwise red, green, blue and alpha with 8 bit each.
        public bool IsPacked { get; private set; }
        /// Something shines through.
        public bool HasAlpha { get; private set; }
        /// The largest copy first, rows from the bottom.
        public byte[] Levels { get; private set; } = Array.Empty<byte>();

        /// Null for a kind of file that is not read here. The array can be longer than the file.
        public static LightPicture? Read(byte[] file, int length, bool packs)
        {
            byte[] from;
            int width, height, step = 3;
            try
            {
                if (length > 2 && file[0] == 0xFF)
                {
                    var photo = ColorFiles.ReadJpeg(file, length);
                    (from, width, height) = (photo.Rgb, photo.Width, photo.Height);
                }
                else
                    from = ColorFiles.ReadPng(file, length, "Picture", false, out width, out height, out step);
            }
            catch (FormatException)
            {
                return null;
            }
            var levels = Spare.Take(Size(width, height, 1, 4));
            for (var y = 0; y < height; y++)
                for (int x = 0, i = y * width * step, to = (height - 1 - y) * width * 4; x < width; x++, i += step, to += 4)
                    (levels[to], levels[to + 1], levels[to + 2], levels[to + 3]) = (from[i], from[i + 1], from[i + 2], step == 4 ? from[i + 3] : (byte)255);
            Spare.Give(from);
            return Of(levels, width, height, packs);
        }

        /// Pixels have 4 bytes, rows from the bottom. Afterwards the array belongs to somebody else.
        public static LightPicture Of(byte[] pixels, int width, int height, bool packs)
        {
            var (levels, size) = (pixels, Size(width, height, 1, 4));
            if (levels.Length < size)
                Buffer.BlockCopy(pixels, 0, levels = Spare.Take(size), 0, width * height * 4);
            var hasAlpha = false;
            for (var i = 3; i < width * height * 4 && !hasAlpha; i += 4)
                hasAlpha = levels[i] != 255;
            for (int w = width, h = height, at = 0; w > 1 || h > 1; at += w * h * 4, (w, h) = (Half(w), Half(h)))
                Shrink(levels, at, w, h);
            // The largest copy has to consist of whole blocks.
            packs &= width % 4 == 0 && height % 4 == 0;
            var made = packs ? Pack(levels, width, height, hasAlpha) : levels.Length == size ? levels : levels.AsSpan(0, size).ToArray();
            if (made != levels)
                Spare.Give(levels);
            return new LightPicture { Width = width, Height = height, IsPacked = packs, HasAlpha = hasAlpha, Levels = made };
        }

        /// Kind, width and height come before the levels.
        const int Head = 12;

        public void Write(Stream file)
        {
            foreach (var number in new[] { (IsPacked ? 1 : 0) | (HasAlpha ? 2 : 0), Width, Height })
                file.Write(BitConverter.GetBytes(number), 0, 4);
            file.Write(Levels, 0, Levels.Length);
        }

        /// What was written before. Null if it is not whole.
        public static LightPicture? Kept(Stream file)
        {
            if (file.Length < Head)
                return null;
            using var reader = new BinaryReader(file);
            var (kind, width, height) = (reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
            if (kind < 0 || kind > 3 || width < 1 || height < 1 || width > 8192 || height > 8192)
                return null;
            var (isPacked, hasAlpha) = ((kind & 1) != 0, (kind & 2) != 0);
            if (file.Length != Head + Size(width, height, isPacked ? 4 : 1, isPacked && !hasAlpha ? 8 : isPacked ? 16 : 4))
                return null;
            return new LightPicture { Width = width, Height = height, IsPacked = isPacked, HasAlpha = hasAlpha, Levels = reader.ReadBytes((int)file.Length - Head) };
        }

        static int Half(int side) => Math.Max(1, side / 2);

        static int Size(int width, int height, int side, int bytes)
        {
            var sum = 0;
            for (var (w, h) = (width, height); ; (w, h) = (Half(w), Half(h)))
            {
                sum += (w + side - 1) / side * ((h + side - 1) / side) * bytes;
                if (w == 1 && h == 1)
                    return sum;
            }
        }

        static byte[] Pack(byte[] levels, int width, int height, bool hasAlpha)
        {
            var packed = new byte[Size(width, height, 4, hasAlpha ? 16 : 8)];
            var block = new int[64];
            var (at, to) = (0, 0);
            for (var (w, h) = (width, height); ; at += w * h * 4, (w, h) = (Half(w), Half(h)))
                for (var y = 0; y < h; y += 4)
                    for (var x = 0; x < w; x += 4)
                    {
                        // Down the columns, as the chip counts. The smallest copies repeat their edge.
                        for (var i = 0; i < 16; i++)
                            for (int c = 0, from = at + (Math.Min(y + i % 4, h - 1) * w + Math.Min(x + i / 4, w - 1)) * 4; c < 4; c++)
                                block[c * 16 + i] = levels[from + c];
                        if (hasAlpha)
                            to = Etc.Put(packed, to, Etc.Alpha(block.AsSpan(48)));
                        to = Etc.Put(packed, to, Etc.Color(block));
                        if (to == packed.Length)
                            return packed;
                    }
        }

        static void Shrink(byte[] levels, int at, int width, int height)
        {
            var to = at + width * height * 4;
            for (var y = 0; y < Half(height); y++)
                for (var x = 0; x < Half(width); x++)
                {
                    var (right, up) = (width > 1 ? 4 : 0, height > 1 ? width * 4 : 0);
                    for (int i = at + (y * 2 * width + x * 2) * 4, end = to + 4; to < end; i++, to++)
                        levels[to] = (byte)((levels[i] + levels[i + right] + levels[i + up] + levels[i + right + up] + 2) >> 2);
                }
        }
    }
}