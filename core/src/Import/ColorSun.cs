using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace Vistara.Core
{
    /// The sun that shone through the windows during the scan.
    ///
    /// Nobody says where it stood. But what it lit is many times brighter than the rest and has the shape of the windows, and only
    /// one direction puts these patches where the photos show them.
    sealed class ColorSun
    {
        /// Fewer patches of 12 cm could be anything bright.
        const int Fewest = 12;
        /// The share of the patches the sun should reach that have to be bright.
        const float Agreed = 0.6f;
        /// How far windows, walls and photos may be beside their place.
        const float Slack = 0.06f;

        readonly ColorSurfaces surfaces;
        /// A house or a tree may stand in front of some windows.
        readonly bool[] open;
        /// Towards the sun.
        readonly Vector3 direction;

        ColorSun(ColorSurfaces surfaces, bool[] open, Vector3 direction) => (this.surfaces, this.open, this.direction) = (surfaces, open, direction);

        /// Its light on a surface that faces it, divided by pi, in cd/m².
        public Vector3 Power { get; set; }

        /// Bright is 1 for patches that are much brighter than all other light explains, -1 for those that are not, and 0 where nobody knows.
        public static ColorSun? Find(ColorSurfaces surfaces, IReadOnlyList<int> bright, ParallelOptions parallel)
        {
            var known = Enumerable.Range(0, bright.Count).Where(p => bright[p] != 0).ToArray();
            var all = known.Count(p => bright[p] > 0);
            if (surfaces.Windows.Count == 0 || all < Fewest)
                return null;

            // How much more likely a patch is to be bright, or to be dark, if the sun reaches it.
            var usual = Math.Min(0.5f, (float)all / known.Length);
            float gain = MathF.Log(0.8f / usual), loss = MathF.Log(0.2f / (1 - usual));

            (float Score, Vector3 Direction, bool[] Open) best = (0, default, Array.Empty<bool>());
            // Directions 3 degrees apart over the whole sky, then closer and closer around the best one.
            var sky = new List<Vector3>();
            for (var up = 4f; up < 80; up += 3)
                for (var around = 0f; around < 360; around += 3 / MathF.Cos(up * MathF.PI / 180))
                    sky.Add(At(around, up));
            Try(sky);
            for (var step = 1.5f; best.Score > 0 && step > 0.1f; step /= 2)
            {
                var (around, up) = (MathF.Atan2(best.Direction.Z, best.Direction.X) * 180 / MathF.PI, MathF.Asin(best.Direction.Y) * 180 / MathF.PI);
                Try((from i in Enumerable.Range(-2, 5) from j in Enumerable.Range(-2, 5) select At(around + i * step / MathF.Cos(up * MathF.PI / 180), up + j * step)).ToList());
            }
            return best.Score <= 0 ? null : new ColorSun(surfaces, best.Open, best.Direction);

            static Vector3 At(float around, float up)
            {
                float a = around * MathF.PI / 180, b = up * MathF.PI / 180;
                return new Vector3(MathF.Cos(b) * MathF.Cos(a), MathF.Sin(b), MathF.Cos(b) * MathF.Sin(a));
            }

            void Try(IReadOnlyList<Vector3> directions)
            {
                var scores = new (float Score, bool[] Open)[directions.Count];
                Parallel.For(0, directions.Count, parallel, i => scores[i] = Judge(directions[i]));
                for (var i = 0; i < scores.Length; i++)
                    if (scores[i].Score > best.Score)
                        best = (scores[i].Score, directions[i], scores[i].Open);
            }

            (float, bool[]) Judge(Vector3 d)
            {
                var (right, wrong) = (new int[surfaces.Windows.Count], new int[surfaces.Windows.Count]);
                foreach (var p in known)
                {
                    // Where it only grazes a surface it hardly shows.
                    if (Vector3.Dot(surfaces.Normal[p], d) < 0.1f)
                        continue;
                    var window = Through(surfaces, surfaces.Position[p] + 0.012f * surfaces.Normal[p], d);
                    if (window >= 0)
                        (bright[p] > 0 ? right : wrong)[window]++;
                }
                // Bright patches that the sun does not explain do not count against it: lamps and polished things make some too.
                var open = right.Select((r, w) => r >= Agreed * (r + wrong[w]) && r > 0).ToArray();
                int hit = right.Where((_, w) => open[w]).Sum(), missed = wrong.Where((_, w) => open[w]).Sum();
                return (hit < Fewest ? 0 : hit * gain + missed * loss, open);
            }
        }

        /// The window a ray leaves the rooms through, or -1. The rectangles are much faster than all surfaces, so they come first.
        static int Through(ColorSurfaces surfaces, Vector3 point, Vector3 direction)
        {
            var result = -1;
            var nearest = float.MaxValue;
            for (var i = 0; i < surfaces.Windows.Count; i++)
            {
                var w = surfaces.Windows[i];
                var toward = -Vector3.Dot(direction, w.Normal);
                if (toward < 0.02f)
                    continue;
                var far = Vector3.Dot(point - w.Origin, w.Normal) / toward;
                var on = point + far * direction - w.Origin;
                float u = Vector3.Dot(on, w.U), v = Vector3.Dot(on, w.V);
                if (far > 0 && far < nearest && u > 0 && v > 0 && u < w.Width && v < w.Height)
                    (result, nearest) = (i, far);
            }
            return result >= 0 && surfaces.World.Trace(point, direction, nearest - 0.03f, out _) < 0 ? result : -1;
        }

        public float Facing(Vector3 normal) => Math.Max(0, Vector3.Dot(normal, direction));

        /// How much of the sun reaches the surroundings of a point: 0 none of it, 1 all, and between if a shadow ends here.
        public float Share(Vector3 point, Vector3 normal)
        {
            if (Facing(normal) <= 0.02f)
                return 0;
            var side = Vector3.Normalize(Vector3.Cross(Math.Abs(normal.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX, normal));
            var other = Vector3.Cross(normal, side);
            point += 0.012f * normal;
            var lit = 0;
            const int around = 6;
            for (var k = 0; k <= around; k++)
            {
                var a = k * 2 * MathF.PI / around;
                var from = k == around ? point : point + Slack * (MathF.Cos(a) * side + MathF.Sin(a) * other);
                var window = Through(surfaces, from, direction);
                lit += window >= 0 && open[window] ? 1 : 0;
            }
            return lit / (around + 1f);
        }
    }
}
