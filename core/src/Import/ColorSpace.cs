using System;
using System.Numerics;

namespace Vistara.Core
{
    /// Colours are linear with the primaries of sRGB, as Vector3, unless a name says otherwise.
    static class ColorSpace
    {
        public static readonly float[] Linear = MakeLinear();

        static float[] MakeLinear()
        {
            var table = new float[256];
            for (var i = 0; i < 256; i++)
            {
                var c = i / 255.0;
                table[i] = (float)(c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4));
            }
            return table;
        }

        public static byte Encode(float linear)
        {
            var c = linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1 / 2.4f) - 0.055f;
            return (byte)(Math.Min(1, Math.Max(0, c)) * 255 + 0.5f);
        }

        public static string Hex(Vector3 c) => $"#{Encode(c.X):x2}{Encode(c.Y):x2}{Encode(c.Z):x2}";

        public static float Luminance(Vector3 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;

        public static Vector3 Log(Vector3 c) => new Vector3(MathF.Log(Math.Max(c.X, 1e-6f)), MathF.Log(Math.Max(c.Y, 1e-6f)), MathF.Log(Math.Max(c.Z, 1e-6f)));
        public static Vector3 Exp(Vector3 c) => new Vector3(MathF.Exp(c.X), MathF.Exp(c.Y), MathF.Exp(c.Z));

        /// Colour of a light of this temperature with luminance 1 (Kang et al. 2002).
        public static Vector3 OfKelvin(double kelvin)
        {
            var t = Math.Min(25000, Math.Max(1667, kelvin));
            var x = t <= 4000
                ? -0.2661239e9 / (t * t * t) - 0.2343589e6 / (t * t) + 0.8776956e3 / t + 0.179910
                : -3.0258469e9 / (t * t * t) + 2.1070379e6 / (t * t) + 0.2226347e3 / t + 0.240390;
            var y = t <= 2222 ? -1.1063814 * x * x * x - 1.34811020 * x * x + 2.18555832 * x - 0.20219683
                : t <= 4000 ? -0.9549476 * x * x * x - 1.37418593 * x * x + 2.09137015 * x - 0.16748867
                : 3.0817580 * x * x * x - 5.87338670 * x * x + 3.75112997 * x - 0.37001483;
            double X = x / y, Z = (1 - x - y) / y;
            var c = new Vector3((float)(3.2404542 * X - 1.5371385 - 0.4985314 * Z), (float)(-0.9692660 * X + 1.8760108 + 0.0415560 * Z), (float)(0.0556434 * X - 0.2040259 + 1.0572252 * Z));
            return Vector3.Max(c, new Vector3(0.001f));
        }

        /// The temperature whose balance of red and blue is closest.
        public static double ToKelvin(Vector3 c)
        {
            if (c.X <= 0 || c.Z <= 0)
                return c.X > c.Z ? 2000 : 6500;
            double low = 1700, high = 15000;
            for (var i = 0; i < 30; i++)
            {
                var middle = (low + high) / 2;
                var of = OfKelvin(middle);
                if (of.X / of.Z > c.X / c.Z)
                    low = middle;
                else
                    high = middle;
            }
            return Math.Round(low / 10) * 10;
        }

        /// Difference between 2 colours as the eye sees it, roughly: CIE76 in Lab. 1 is just visible.
        public static float Difference(Vector3 a, Vector3 b) => (Lab(a) - Lab(b)).Length();

        public static Vector3 Lab(Vector3 c)
        {
            static float F(float t) => t > 0.008856f ? MathF.Pow(t, 1 / 3f) : 7.787f * t + 16 / 116f;
            var x = F((0.4124f * c.X + 0.3576f * c.Y + 0.1805f * c.Z) / 0.9505f);
            var y = F(0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z);
            var z = F((0.0193f * c.X + 0.1192f * c.Y + 0.9505f * c.Z) / 1.089f);
            return new Vector3(116 * y - 16, 500 * (x - y), 200 * (y - z));
        }
    }
}
