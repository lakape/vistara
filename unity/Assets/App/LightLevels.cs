using System.Linq;
using UnityEngine;
using Vistara.Core;

namespace Vistara.App
{
    /// From lux and lumen to what a screen can show. Like an eye, it adapts to a room, but not completely: a night stays darker than a day.
    public readonly struct LightLevels
    {
        /// The share of the light of the sky that arrives inside a room with windows.
        const double DaylightFactor = 0.02;

        public LightLevels(Project project)
        {
            Sun = Core.Sun.At(project.Daylight);
            Ambient = Sun.SkyLux * DaylightFactor;
            var floor = project.Rooms.Sum(r => Area(r));
            var lamps = floor > 0 ? project.Lights.Where(l => l.On).Sum(l => l.Lumen) * 0.5 / floor : 0;
            // Light that has been reflected by the walls.
            Reflected = lamps * 0.3;
            Exposure = (float)(0.4 * System.Math.Pow(System.Math.Max(2, Ambient + lamps), -0.85));
        }

        public Sun Sun { get; }
        public double Ambient { get; }
        /// How bright it looks outside: 0 at night, 1 by day.
        public float Sky => Mathf.Sqrt(Mathf.Clamp01((float)Sun.SkyLux / 8000));
        public double Reflected { get; }
        /// Multiplied with lux it gives the brightness of a white surface.
        public float Exposure { get; }

        /// A patch of sun is up to 500 times brighter than the room. The screen shows it as bright, not as a white hole.
        public float SunIntensity => Mathf.Min(1.6f, (float)Sun.Lux * Exposure);

        /// Candela of a point light. Unity's lights fall off with the square of the distance, as lux does.
        public float Point(double lumen) => (float)(lumen / (4 * System.Math.PI)) * Exposure * 2;

        /// The eye takes most of the tint out of a light it stays in.
        public static Color Tint(double kelvin) =>
            Color.Lerp(Color.white, Mathf.CorrelatedColorTemperatureToRGB(Mathf.Clamp((float)kelvin, 1000, 20000)), 0.45f);

        static double Area(Room room)
        {
            var sum = 0.0;
            for (var i = 0; i < room.Floor.Count; i++)
            {
                var (a, b) = (room.Floor[i], room.Floor[(i + 1) % room.Floor.Count]);
                sum += a.X * b.Y - b.X * a.Y;
            }
            return System.Math.Abs(sum) / 2;
        }
    }
}
