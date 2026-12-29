using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace Vistara.Core
{
    /// What came in through a window while the rooms were scanned: the light on the glass in lux.
    public sealed record WindowLight(string Room, int Wall, int Opening, double Lux, double Kelvin);

    /// A mesh with its texture. Seen is the share of the surface that a photo shows, the rest is a guess.
    public sealed record ColoredMesh(Mesh Mesh, byte[] Png, double Seen);

    /// The rooms with the ids of their materials. Textures holds the png of each texture by the name ProjectFolder.AddAsset gives it.
    /// A texture starts at the upper left corner of a wall, seen from the room, and at the lowest x and z of a floor or ceiling.
    public sealed record RoomMaterials(IReadOnlyList<Room> Rooms, IReadOnlyList<Material> Materials, IReadOnlyDictionary<string, byte[]> Textures);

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
            catch (AggregateException e)
            {
                // The caller cares about the broken photo, not about how many were read at once.
                ExceptionDispatchInfo.Capture(e.Flatten().InnerExceptions[0]).Throw();
            }
            var sharp = views.Select(v => v.Sharpness).OrderBy(s => s).ElementAtOrDefault(views.Length / 2);
            foreach (var view in views)
                view.Sharpness /= sharp;
            var surfaces = new ColorSurfaces(scan.Rooms, surroundings);
            Parallel.ForEach(views, parallel, v => v.Complete(surfaces.World));
            progress?.Report(0.65);
            light = new ColorLight(surfaces, views, parallel, p => progress?.Report(0.65 + 0.35 * p));
            painter = new ColorPainter(surfaces.World, views, light, parallel);
            Lights = light.Lights(scan);
            Windows = light.WindowLights(scan.Rooms);
        }

        /// The lamps that were on. With them the room first looks similar to the scan.
        public IReadOnlyList<Light> Lights { get; }
        public IReadOnlyList<WindowLight> Windows { get; }

        /// Keeps the triangles and their order, and splits vertices where the texture is cut.
        /// With keepLight the texture shows the surface as it was lit during the scan.
        /// Texel is the size of a pixel in metres. It grows if the texture would get larger than so many pixels.
        /// Encode writes another kind of picture than png from width, height and rgb.
        public ColoredMesh Color(Mesh mesh, bool keepLight = false, double texel = 0.002, CancellationToken cancel = default, int most = MaxTexture, Func<int, int, byte[], byte[]>? encode = null)
        {
            parallel.CancellationToken = cancel;
            var atlas = new ColorAtlas(mesh, (float)texel, most);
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
            return new ColoredMesh(atlas.Mesh, encode?.Invoke(atlas.Width, atlas.Height, rgb) ?? ColorFiles.WritePng(new Picture(atlas.Width, atlas.Height, rgb)), all == 0 ? 0 : (double)seen / all);
        }

        /// Paint or a repeating texture for each wall, floor and ceiling. Paint that looks the same becomes one material.
        /// A surface no photo shows stays without one.
        public RoomMaterials Materials(IReadOnlyList<Room> rooms, IProgress<double>? progress = null, CancellationToken cancel = default)
        {
            parallel.CancellationToken = cancel;
            var finder = new ColorMaterials(painter);
            var sides = new ColorSurfaces(rooms, null).Sides.Where(s => s.Opening < 0).ToList();
            var found = new ColorMaterials.Found?[sides.Count];
            for (var i = 0; i < found.Length; i++)
            {
                found[i] = finder.Find(sides[i]);
                progress?.Report((i + 1.0) / found.Length);
            }

            var materials = new List<Material>();
            var textures = new Dictionary<string, byte[]>();
            var ids = new string?[sides.Count];
            foreach (var i in Enumerable.Range(0, sides.Count).Where(i => found[i] != null).OrderByDescending(i => found[i]!.Area).ThenBy(i => i))
            {
                if (ids[i] != null)
                    continue;
                var first = found[i]!;
                var same = Enumerable.Range(0, sides.Count).Where(j => ids[j] == null && found[j] is { } other && Same(first, other)).ToArray();
                var material = new Material { Id = Part.NewId() };
                if (first.Pattern is { } pattern)
                {
                    var png = ColorFiles.WritePng(pattern);
                    var name = ColorMaterials.NameOf(png);
                    textures[name] = png;
                    material = material with { Texture = name, TextureSize = first.Size };
                }
                else
                    material = material with { Color = ColorSpace.Hex(same.Aggregate(Vector3.Zero, (sum, j) => sum + found[j]!.Area * found[j]!.Color) / same.Sum(j => found[j]!.Area)) };
                materials.Add(material);
                foreach (var j in same)
                    ids[j] = material.Id;
            }

            string? Of(int room, Func<ColorSurface, bool> which) => Enumerable.Range(0, sides.Count).Where(i => sides[i].Room == room && which(sides[i])).Select(i => ids[i]).FirstOrDefault();
            return new RoomMaterials(rooms.Select((room, r) => room with
            {
                FloorMaterial = Of(r, s => s.IsFloor),
                CeilingMaterial = Of(r, s => s.IsCeiling),
                Walls = room.Walls.Select((wall, w) => wall with { Material = Of(r, s => s.Wall == w) }).ToArray(),
            }).ToArray(), materials, textures);
        }

        static bool Same(ColorMaterials.Found a, ColorMaterials.Found b) =>
            a == b || ColorSpace.Difference(a.Color, b.Color) < 3 && a.Pattern == null == (b.Pattern == null)
                && Math.Abs(a.PeriodX - b.PeriodX) < 2 && Math.Abs(a.PeriodY - b.PeriodY) < 2;
    }
}
