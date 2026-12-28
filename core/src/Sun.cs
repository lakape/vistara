using System;
using System.Globalization;

namespace Vistara.Core
{
    /// Where the sun stands and what light it gives under a clear sky.
    public sealed record Sun
    {
        /// From the room towards the sun, length 1. Below the horizon at night.
        public Vec3 Direction { get; init; }
        /// Degrees above the horizon as seen, so with the bending of light in the air.
        public double Height { get; init; }
        /// The sun itself, on a surface facing it. 0 lux while it is below the horizon.
        public double Kelvin { get; init; }
        public double Lux { get; init; }
        /// The rest of the sky, on level ground. Never less than a night with a full moon, so a night can still be drawn.
        public double SkyKelvin { get; init; }
        public double SkyLux { get; init; }

        static readonly DateTime Year2000 = new DateTime(2000, 1, 1, 12, 0, 0);

        // Meeus, Astronomical Algorithms, chapter 25, the version with 0.01 degrees.
        public static Sun At(Daylight daylight)
        {
            var local = DateTime.ParseExact(daylight.Time, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
            var days = (local - Year2000).TotalDays - daylight.UtcOffset / 24;
            var centuries = days / 36525;

            var anomaly = 357.52911 + 35999.05029 * centuries;
            var node = 125.04 - 1934.136 * centuries;
            var longitude = 280.46646 + 36000.76983 * centuries
                + (1.914602 - 0.004817 * centuries) * Sin(anomaly) + 0.019993 * Sin(2 * anomaly) + 0.000289 * Sin(3 * anomaly)
                - 0.00569 - 0.00478 * Sin(node);
            var tilt = 23.439291 - 0.0130042 * centuries + 0.00256 * Cos(node);
            var ascension = Degrees(Math.Atan2(Cos(tilt) * Sin(longitude), Cos(longitude)));
            var sinDeclination = Sin(tilt) * Sin(longitude);
            var cosDeclination = Math.Sqrt(1 - sinDeclination * sinDeclination);
            var hour = 280.46061837 + 360.98564736629 * days + daylight.Longitude - ascension;

            var east = -cosDeclination * Sin(hour);
            var north = Cos(daylight.Latitude) * sinDeclination - Sin(daylight.Latitude) * cosDeclination * Cos(hour);
            var up = Sin(daylight.Latitude) * sinDeclination + Cos(daylight.Latitude) * cosDeclination * Cos(hour);

            var height = Degrees(Math.Asin(Math.Max(-1, Math.Min(1, up))));
            height += Refraction(height);
            var bearing = Degrees(Math.Atan2(east, north)) + daylight.North;
            var air = AirMass(Math.Max(0, height));
            return new Sun
            {
                Direction = new Vec3(Sin(bearing) * Cos(height), Sin(height), -Cos(bearing) * Cos(height)),
                Height = height,
                Kelvin = 1e6 / (170 + 8.7 * air),
                Lux = height > 0 ? 127500 * Math.Exp(-0.21 * air) : 0,
                SkyKelvin = 7500 + 4500 * Math.Max(0, Math.Min(1, (20 - height) / 26)),
                SkyLux = Sky(height),
            };
        }

        // Saemundsson's formula. It ends at the horizon, so it fades out below.
        static double Refraction(double height)
        {
            var h = Math.Max(-1, height);
            return Math.Max(0, 1.02 / 60 / Math.Tan(Radians(h + 10.3 / (h + 5.11)))) * Math.Max(0, Math.Min(1, (height + 6) / 5));
        }

        // Kasten and Young: 1 overhead, 38 at the horizon.
        static double AirMass(double height) => 1 / (Sin(height) + 0.50572 * Math.Pow(height + 6.07995, -1.6364));

        // By day the clear sky of the IES handbook, 800 + 15500 * sqrt(sin), without its jump at the horizon. At the end of civil twilight, 6 degrees below the horizon, 3.4 lux are left.
        static double Sky(double height) => height >= 0
            ? 800 + 15500 * Sin(height) / Math.Sqrt(Sin(height) + 0.02)
            : Math.Max(0.25, 800 * Math.Pow(3.4 / 800, height / -6));

        static double Radians(double degrees) => degrees * Math.PI / 180;
        static double Degrees(double radians) => radians * 180 / Math.PI;
        static double Sin(double degrees) => Math.Sin(Radians(degrees));
        static double Cos(double degrees) => Math.Cos(Radians(degrees));
    }
}
