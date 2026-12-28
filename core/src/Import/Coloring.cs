using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace Vistara.Core
{
    /// What came in through a window while the rooms were scanned: the light on the glass in lux.
    public sealed record WindowLight(string Room, int Wall, int Opening, double Lux, double Kelvin);

    /// A mesh with its texture. Seen is the share of the surface that a photo shows, the rest is a guess.
    public sealed record ColoredMesh(Mesh Mesh, byte[] Png, double Seen);

    /// Gives the surfaces of a scan their colours, without the light of the day of the scan.
    /// Everything is in the coordinates of the scan. One call at a time.
    public sealed class Coloring
    {
        const int MaxTexture = 2048;

        readonly Scan scan;
        readonly ColorPainter painter;
        readonly ColorLight light;
        readonly ParallelOptions parallel;

        /// Reads all photos once. The surroundings are the whole mesh of the scan: they hide things and throw shadows.
        /// Throws FormatException if a photo or a depth picture is not what the scan says.
        public Coloring(Scan scan, string folder, Mesh? surroundings = null, IProgress<double>? progress = null, CancellationToken cancel = default)
        {
            Rules.Check(scan);
            this.scan = scan;
            parallel = new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = Math.Max(1, Math.Min(8, Environment.ProcessorCount)) };
            var views = scan.Frames.Select(f => new ColorView(f, folder)).ToArray();
            var done = 0;
            try
            {
                Parallel.For(0, views.Length, parallel, i =>
                {
                    views[i].Load(folder);
                    progress?.Report(0.6 * Interlocked.Increment(ref done) / views.Length);
                });
            }
            catch (AggregateException e) when (e.Flatten().InnerExceptions.OfType<FormatException>().FirstOrDefault() is { } broken)
            {
                throw new FormatException(broken.Message, e);
            }
            var sharp = views.Select(v => v.Sharpness).OrderBy(s => s).ToArray();
            foreach (var view in views)
                view.Sharpness /= sharp[sharp.Length / 2];
            var surfaces = new ColorSurfaces(scan.Rooms, surroundings);
            Parallel.ForEach(views, parallel, v => v.Complete(surfaces.World));
            progress?.Report(0.65);
            light = new ColorLight(surfaces, views, parallel, p => progress?.Report(0.65 + 0.35 * p));
            painter = new ColorPainter(views, light, parallel);
            Lights = light.Lights(scan);
            Windows = light.WindowLights(scan.Rooms);
        }

        /// The lamps that were on. With them the room first looks similar to the scan.
        public IReadOnlyList<Light> Lights { get; }
        public IReadOnlyList<WindowLight> Windows { get; }

        /// Keeps the triangles and their order, and splits vertices where the texture is cut.
        /// With keepLight the texture shows the surface as it was lit during the scan.
        /// Texel is the size of a pixel in metres. It grows if the texture would get larger than 2048 pixels.
        public ColoredMesh Color(Mesh mesh, bool keepLight = false, double texel = 0.002, CancellationToken cancel = default)
        {
            parallel.CancellationToken = cancel;
            var atlas = new ColorAtlas(mesh, (float)texel, MaxTexture);
            var painted = painter.Paint(atlas, keepLight);
            int all = 0, seen = 0;
            var rgb = new byte[atlas.Owner.Length * 3];
            for (var i = 0; i < atlas.Owner.Length; i++)
            {
                if (atlas.Owner[i] >= 0)
                {
                    all++;
                    seen += painted[i].W > 0 ? 1 : 0;
                }
                (rgb[3 * i], rgb[3 * i + 1], rgb[3 * i + 2]) = (ColorSpace.Encode(painted[i].X), ColorSpace.Encode(painted[i].Y), ColorSpace.Encode(painted[i].Z));
            }
            return new ColoredMesh(atlas.Mesh, ColorFiles.WritePng(new Picture(atlas.Width, atlas.Height, rgb)), all == 0 ? 0 : (double)seen / all);
        }
    }
}
