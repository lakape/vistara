using System;
using System.IO;
using System.Numerics;

namespace Vistara.Core
{
    /// A photo with its camera, reduced so that all of them fit into memory.
    sealed class ColorView
    {
        const int SmallWidth = 240, DepthWidth = 320;
        const ushort Clipped = 65535;
        /// Around the edge of an object a photo is not trusted: position and depth are a little wrong.
        const float EdgeShare = 0.008f;

        readonly string photo;
        Vector3 right, up, back;
        /// Turn and shift since the scan, in the axes of the camera.
        Vector3 turned, shifted;
        readonly float fx, fy, cx, cy;
        ushort[] small = Array.Empty<ushort>();
        ushort[] depth = Array.Empty<ushort>(), near = Array.Empty<ushort>(), far = Array.Empty<ushort>();
        int step, smallWidth, smallHeight, depthWidth, depthHeight;

        public ColorView(Frame frame, string folder)
        {
            Frame = frame;
            photo = Path.Combine(folder, frame.Photo);
            Position = new Vector3((float)frame.Position.X, (float)frame.Position.Y, (float)frame.Position.Z);
            var q = Quaternion.Normalize(new Quaternion((float)frame.Rotation.X, (float)frame.Rotation.Y, (float)frame.Rotation.Z, (float)frame.Rotation.W));
            (right, up, back) = (Vector3.Transform(Vector3.UnitX, q), Vector3.Transform(Vector3.UnitY, q), Vector3.Transform(Vector3.UnitZ, q));
            (fx, fy, cx, cy) = ((float)frame.Focal.X, (float)frame.Focal.Y, (float)frame.Center.X, (float)frame.Center.Y);
            Prior = Gain = FirstGain(frame);
        }

        public Frame Frame { get; }
        public Vector3 Position { get; private set; }
        /// Turns a pixel into light in the room, in cd/m².
        public Vector3 Gain { get; set; }
        public Vector3 Prior { get; }
        /// Compared with the other photos, 1 is usual.
        public float Sharpness { get; set; } = 1;
        public int SmallCount => smallWidth * smallHeight;

        /// A sensor is full at 78 · f-number² / (time · ISO), ISO 12232. Phones have about f/1.8.
        static Vector3 FirstGain(Frame f)
        {
            var amount = f.Exposure > 0 && f.Iso > 0 && f.Exposure * f.Iso < 1e6 ? 78 * 1.8 * 1.8 / (f.Exposure.Value * f.Iso.Value) : 250;
            var white = f.Kelvin >= 1000 && f.Kelvin <= 20000 ? ColorSpace.OfKelvin(f.Kelvin.Value) : new Vector3(1);
            return (float)Math.Min(1e7, amount) * white;
        }

        public Picture ReadPhoto() => ColorFiles.ReadJpeg(photo, Frame.Width, Frame.Height);

        public void Load(string folder)
        {
            var picture = ReadPhoto();
            Reduce(picture);
            Sharpness = Measure(picture);
            if (Frame.Depth == null)
                return;
            var read = ColorFiles.ReadDepth(Path.Combine(folder, Frame.Depth), out var w, out var h);
            var skip = (w + DepthWidth - 1) / DepthWidth;
            (depthWidth, depthHeight) = (Math.Max(1, w / skip), Math.Max(1, h / skip));
            depth = new ushort[depthWidth * depthHeight];
            for (var y = 0; y < depthHeight; y++)
                for (var x = 0; x < depthWidth; x++)
                    depth[y * depthWidth + x] = read[Math.Min(h - 1, y * skip + skip / 2) * w + Math.Min(w - 1, x * skip + skip / 2)];
        }

        void Reduce(Picture p)
        {
            step = Math.Max(1, (p.Width + SmallWidth / 2) / SmallWidth);
            (smallWidth, smallHeight) = (Math.Max(1, p.Width / step), Math.Max(1, p.Height / step));
            small = new ushort[smallWidth * smallHeight * 3];
            int spanX = Math.Min(step, p.Width), spanY = Math.Min(step, p.Height);
            for (var y = 0; y < smallHeight; y++)
                for (var x = 0; x < smallWidth; x++)
                {
                    float r = 0, g = 0, b = 0;
                    var full = 0;
                    for (var j = 0; j < spanY; j++)
                        for (int i = ((y * step + j) * p.Width + x * step) * 3, end = i + spanX * 3; i < end; i += 3)
                        {
                            byte pr = p.Rgb[i], pg = p.Rgb[i + 1], pb = p.Rgb[i + 2];
                            (r, g, b) = (r + ColorSpace.Linear[pr], g + ColorSpace.Linear[pg], b + ColorSpace.Linear[pb]);
                            if (pr >= Full || pg >= Full || pb >= Full)
                                full++;
                        }
                    var scale = 65534f / (spanX * spanY);
                    var at = (y * smallWidth + x) * 3;
                    (small[at], small[at + 1], small[at + 2]) = full * 4 > spanX * spanY
                        ? (Clipped, Clipped, Clipped)
                        : ((ushort)(r * scale), (ushort)(g * scale), (ushort)(b * scale));
                }
        }

        /// From here a pixel may have been brighter than the photo can show.
        public const byte Full = 252;

        /// How much of the detail at the edges is finer than 2 pixels. Blur by a moving hand lowers it.
        static float Measure(Picture p)
        {
            float fine = 1, coarse = 1;
            for (var y = 4; y < p.Height - 4; y += 3)
                for (var x = 4; x < p.Width - 4; x += 3)
                {
                    var i = (y * p.Width + x) * 3 + 1;
                    var row = p.Width * 3;
                    int far = Math.Abs(p.Rgb[i + 12] - p.Rgb[i - 12]) + Math.Abs(p.Rgb[i + 4 * row] - p.Rgb[i - 4 * row]);
                    if (far < 40)
                        continue;
                    coarse += far;
                    fine += Math.Max(Math.Abs(p.Rgb[i + 3] - p.Rgb[i - 3]), Math.Abs(p.Rgb[i + row] - p.Rgb[i - row]));
                }
            return fine / coarse;
        }

        /// Fills what the depth sensor did not see from the mesh, and prepares the tests near edges.
        public void Complete(ColorWorld world)
        {
            if (depth.Length == 0)
            {
                (depthWidth, depthHeight) = (128, Math.Max(1, 128 * Frame.Height / Frame.Width));
                depth = new ushort[depthWidth * depthHeight];
            }
            for (var y = 0; y < depthHeight; y++)
                for (var x = 0; x < depthWidth; x++)
                    if (depth[y * depthWidth + x] == 0)
                    {
                        var ray = ((x + 0.5f) * Frame.Width / depthWidth - cx) / fx * right - ((y + 0.5f) * Frame.Height / depthHeight - cy) / fy * up - back;
                        if (world.Trace(Position, ray, 60, out var t, 0) >= 0)
                            depth[y * depthWidth + x] = (ushort)(t * 1000);
                    }
            var r = Reach;
            (near, far) = (new ushort[depth.Length], new ushort[depth.Length]);
            var (rowMin, rowMax) = (new ushort[depth.Length], new ushort[depth.Length]);
            Extremes(depth, depth, rowMin, rowMax, 1, 0);
            Extremes(rowMin, rowMax, near, far, 0, 1);

            void Extremes(ushort[] lows, ushort[] highs, ushort[] min, ushort[] max, int dx, int dy)
            {
                for (var y = 0; y < depthHeight; y++)
                    for (var x = 0; x < depthWidth; x++)
                    {
                        ushort a = 65535, b = 0;
                        for (var k = -r; k <= r; k++)
                        {
                            int u = x + k * dx, v = y + k * dy;
                            if (u < 0 || v < 0 || u >= depthWidth || v >= depthHeight)
                                continue;
                            a = Math.Min(a, lows[v * depthWidth + u]);
                            b = Math.Max(b, highs[v * depthWidth + u]);
                        }
                        (min[y * depthWidth + x], max[y * depthWidth + x]) = (a, b);
                    }
            }
        }

        int Reach => Math.Max(1, (int)(EdgeShare * depthWidth + 0.5f));

        /// Where a point of the room lies in the photo, in pixels.
        public bool Project(Vector3 point, out float x, out float y, out float distance)
        {
            var d = point - Position;
            distance = -Vector3.Dot(d, back);
            if (distance < 0.05f)
            {
                x = y = 0;
                return false;
            }
            x = cx + fx * Vector3.Dot(d, right) / distance;
            y = cy - fy * Vector3.Dot(d, up) / distance;
            return x >= 0 && y >= 0 && x < Frame.Width && y < Frame.Height;
        }

        /// The point of the room behind a pixel of the reduced photo.
        public Vector3 Point(int index, out bool known)
        {
            float x = (index % smallWidth + 0.5f) * step, y = (index / smallWidth + 0.5f) * step;
            var d = depth[DepthAt(x, y)] / 1000f;
            known = d > 0;
            return Position + d * ((x - cx) / fx * right - (y - cy) / fy * up - back);
        }

        /// Turns the camera around its own axes and shifts it along them.
        public void Move(Vector3 turn, Vector3 shift)
        {
            (turned, shifted) = (turned + turn, shifted + shift);
            Position += shift.X * right + shift.Y * up + shift.Z * back;
            var axis = turn.X * right + turn.Y * up + turn.Z * back;
            var angle = axis.Length();
            if (angle < 1e-9f)
                return;
            var q = Quaternion.CreateFromAxisAngle(axis / angle, angle);
            (right, up, back) = (Vector3.Transform(right, q), Vector3.Transform(up, q), Vector3.Transform(back, q));
        }

        public float Moved(int axis) => axis switch { 0 => turned.X, 1 => turned.Y, 2 => turned.Z, 3 => shifted.X, 4 => shifted.Y, _ => shifted.Z };

        /// How the value at a point changes with each turn and shift, from its slope in the picture.
        public void Slopes(Vector3 point, float dx, float dy, float[] result)
        {
            var d = point - Position;
            float x = Vector3.Dot(d, right), y = Vector3.Dot(d, up), z = Vector3.Dot(d, back);
            // The point as the camera sees it moves against the camera: by p x turn and by -shift.
            Set(0, 0, z, -y);
            Set(1, -z, 0, x);
            Set(2, y, -x, 0);
            Set(3, -1, 0, 0);
            Set(4, 0, -1, 0);
            Set(5, 0, 0, -1);

            void Set(int i, float mx, float my, float mz)
            {
                var px = fx * (mx / -z + x * mz / (z * z));
                var py = -fy * (my / -z + y * mz / (z * z));
                result[i] = dx * px + dy * py;
            }
        }

        /// Logarithm of the brightness in the room for each pixel of the reduced photo, averaged over its surroundings.
        public float[] Brightness(int blur)
        {
            var result = new float[SmallCount];
            for (var i = 0; i < result.Length; i++)
                result[i] = MathF.Log(Math.Max(0.002f, ColorSpace.Luminance(new Vector3(small[3 * i], small[3 * i + 1], small[3 * i + 2]) / 65534f * Gain) / ColorSpace.Luminance(Gain))) + MathF.Log(ColorSpace.Luminance(Gain));
            if (blur > 0)
                for (var pass = 0; pass < 2; pass++)
                {
                    Average(1, 0);
                    Average(0, 1);
                }
            return result;

            void Average(int dx, int dy)
            {
                var from = (float[])result.Clone();
                for (var y = 0; y < smallHeight; y++)
                    for (var x = 0; x < smallWidth; x++)
                    {
                        var (sum, n) = (0f, 0);
                        for (var k = -blur; k <= blur; k++)
                            if (x + k * dx is var u && y + k * dy is var v && u >= 0 && v >= 0 && u < smallWidth && v < smallHeight)
                                (sum, n) = (sum + from[v * smallWidth + u], n + 1);
                        result[y * smallWidth + x] = sum / n;
                    }
            }
        }

        /// A value of such a picture and its slope for each pixel of the full photo.
        public float Read(float[] picture, float x, float y, out float dx, out float dy)
        {
            float u = Math.Max(1, Math.Min(smallWidth - 2.001f, x / step - 0.5f)), v = Math.Max(1, Math.Min(smallHeight - 2.001f, y / step - 0.5f));
            int i = (int)u, j = (int)v;
            (u, v) = (u - i, v - j);
            float At(int a, int b) => picture[Math.Max(0, Math.Min(smallHeight - 1, j + b)) * smallWidth + Math.Max(0, Math.Min(smallWidth - 1, i + a))];
            float Mix(int a, int b) => (At(a, b) * (1 - u) + At(a + 1, b) * u) * (1 - v) + (At(a, b + 1) * (1 - u) + At(a + 1, b + 1) * u) * v;
            (dx, dy) = ((Mix(1, 0) - Mix(-1, 0)) / (2 * step), (Mix(0, 1) - Mix(0, -1)) / (2 * step));
            return Mix(0, 0);
        }

        public bool IsClipped(int index) => small[index * 3] == Clipped;

        int DepthAt(float x, float y) => Math.Min(depthHeight - 1, (int)(y * depthHeight / Frame.Height)) * depthWidth + Math.Min(depthWidth - 1, (int)(x * depthWidth / Frame.Width));

        /// 1: the photo shows this point. 0.02: it does, but close to the edge of something. 0: something else is there.
        public float Sees(Vector3 point, float x, float y, float distance, float cosine)
        {
            var at = DepthAt(x, y);
            var measured = depth[at] / 1000f;
            if (measured == 0)
                return 0.02f;
            var slope = Math.Min(4, MathF.Sqrt(Math.Max(0, 1 - cosine * cosine)) / Math.Max(0.05f, cosine)) * distance * Frame.Width / (fx * depthWidth);
            var slack = 0.04f + 0.015f * distance;
            if (Math.Abs(measured - distance) > slack + slope)
                return 0;
            slack += slope * (Reach + 0.5f);
            return near[at] / 1000f < distance - slack || far[at] / 1000f > distance + slack ? 0.02f : 1;
        }

        /// How well the photo shows a surface, 0 if it does not.
        public float Score(Vector3 point, Vector3 normal, out float x, out float y)
        {
            if (!Project(point, out x, out y, out var distance))
                return 0;
            var to = Position - point;
            var cosine = Vector3.Dot(normal, to) / to.Length();
            if (cosine < 0.12f)
                return 0;
            var detail = fx / distance;
            var border = Math.Min(Math.Min(x, Frame.Width - x) / Frame.Width, Math.Min(y, Frame.Height - y) / Frame.Height);
            return Sees(point, x, y, distance, cosine) * cosine * detail / (detail + 500) * Math.Min(1, 0.05f + border * 12) * Math.Min(1.5f, Sharpness);
        }

        /// The reduced photo between its pixels. False where it is too bright to be known.
        public bool Small(float x, float y, out Vector3 color)
        {
            float u = Math.Max(0, Math.Min(smallWidth - 1.001f, x / step - 0.5f)), v = Math.Max(0, Math.Min(smallHeight - 1.001f, y / step - 0.5f));
            int i = (int)u, j = (int)v;
            (u, v) = (u - i, v - j);
            int a = (j * smallWidth + i) * 3, b = a + (smallWidth > 1 ? 3 : 0), c = a + (smallHeight > 1 ? smallWidth * 3 : 0), d = c + b - a;
            float wa = (1 - u) * (1 - v), wb = u * (1 - v), wc = (1 - u) * v, wd = u * v;
            color = new Vector3(
                small[a] * wa + small[b] * wb + small[c] * wc + small[d] * wd,
                small[a + 1] * wa + small[b + 1] * wb + small[c + 1] * wc + small[d + 1] * wd,
                small[a + 2] * wa + small[b + 2] * wb + small[c + 2] * wc + small[d + 2] * wd) / 65534f;
            return small[a] != Clipped && small[b] != Clipped && small[c] != Clipped && small[d] != Clipped;
        }
    }
}
