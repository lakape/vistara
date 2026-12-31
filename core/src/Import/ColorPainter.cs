using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace Vistara.Core
{
    /// Paints an atlas from the photos.
    ///
    /// Each spot takes its fine detail from the photo that shows it best, so that nothing gets blurred or doubled. Everything
    /// coarser than about 8 pixels also gets a share of the others and fades over a few centimetres, so that no edge shows.
    sealed class ColorPainter
    {
        const int Averaged = 4, AtOnce = 3;
        /// Weight of the other photos in the average. The positions of the photos differ by a centimetre, so equal weights would blur.
        const float Others = 0.12f;

        readonly ColorWorld world;
        readonly IReadOnlyList<ColorView> views;
        readonly ColorLight light;
        readonly ParallelOptions parallel;
        readonly Cache photos;
        readonly Vector3 average;

        public ColorPainter(ColorWorld world, IReadOnlyList<ColorView> views, ColorLight light, ParallelOptions parallel)
        {
            (this.world, this.views, this.light, this.parallel) = (world, views, light, parallel);
            photos = new Cache(views, 100_000_000);
            average = light.Average();
        }

        /// The colours of the surface itself, or with keepLight as the photos show them. W is above 0 where a photo shows the pixel.
        /// With single it is all from one photo, or empty if none shows everything.
        public Vector4[] Paint(ColorAtlas atlas, bool keepLight, bool single = false)
        {
            var nodes = atlas.Position.Count;
            var chosen = single ? One(atlas) : Choose(atlas);
            if (single && chosen.Length == 0)
                return Array.Empty<Vector4>();
            var score = new float[nodes * chosen.Length];
            var part = new float[nodes * chosen.Length];
            Parallel.For(0, nodes, parallel, n =>
            {
                for (var k = 0; k < chosen.Length; k++)
                    score[n * chosen.Length + k] = Score(chosen[k], atlas.Position[n], atlas.Normal[n]);
            });
            var best = Label(atlas, score, chosen.Length);
            // The average needs only a few photos.
            Parallel.For(0, nodes, parallel, n =>
            {
                for (var i = 0; i < Math.Min(Averaged, chosen.Length); i++)
                {
                    var top = -1;
                    for (var k = 0; k < chosen.Length; k++)
                        if (part[n * chosen.Length + k] == 0 && score[n * chosen.Length + k] > (top < 0 ? 0 : score[n * chosen.Length + top]))
                            top = k;
                    if (top >= 0)
                        part[n * chosen.Length + top] = Others * score[n * chosen.Length + top];
                }
                if (best[n] >= 0)
                    part[n * chosen.Length + best[n]] = score[n * chosen.Length + best[n]];
            });

            var pixels = atlas.Width * atlas.Height;
            Vector4[] coarse = new Vector4[pixels], fine = new Vector4[pixels];
            for (var k = 0; k < chosen.Length; k++)
            {
                photos.Prepare(chosen.Skip(k).Take(AtOnce), parallel);
                var (view, picture, index) = (views[chosen[k]], photos.Get(chosen[k]), k);
                float Part(int n) => part[n * chosen.Length + index];
                var used = new List<int>();
                for (var f = 0; f < atlas.Faces.Count; f++)
                    if (Part(atlas.Faces[f].A) + Part(atlas.Faces[f].B) + Part(atlas.Faces[f].C) > 0)
                        used.Add(f);
                Parallel.For(0, (used.Count + 63) / 64, parallel, block =>
                {
                    for (var u = block * 64; u < Math.Min(used.Count, block * 64 + 64); u++)
                    {
                        var f = used[u];
                        var face = atlas.Faces[f];
                        Vector3 pa = atlas.Position[face.A], pb = atlas.Position[face.B], pc = atlas.Position[face.C];
                        var normal = Vector3.Normalize(atlas.Normal[face.A] + atlas.Normal[face.B] + atlas.Normal[face.C]);
                        float wa = Part(face.A), wb = Part(face.B), wc = Part(face.C);
                        float ba = best[face.A] == index ? 1 : 0, bb = best[face.B] == index ? 1 : 0, bc = best[face.C] == index ? 1 : 0;
                        ColorAtlas.Raster(face.Ua, face.Ub, face.Uc, atlas.Width, atlas.Height, (x, y, a, b, c) =>
                        {
                            var at = y * atlas.Width + x;
                            if (atlas.Owner[at] != f)
                                return;
                            var point = a * pa + b * pb + c * pc;
                            if (!view.Project(point, out var px, out var py, out var distance))
                                return;
                            var to = view.Position - point;
                            var sees = view.Sees(point, px, py, distance, Vector3.Dot(normal, to) / to.Length());
                            if (sees <= 0)
                                return;
                            var weight = sees * (a * wa + b * wb + c * wc) + 1e-7f;
                            var clear = view.Small(px, py, out var low);
                            var high = Sample(picture, px, py, atlas.Texel * (float)view.Frame.Focal.X / distance, out var full);
                            if (!clear)
                                (weight, low) = (weight * 0.001f, high);
                            coarse[at] += new Vector4(low * view.Gain, 1) * weight;
                            var own = a * ba + b * bb + c * bc;
                            own = Math.Max(0, Math.Min(1, (own - 0.5f) * 3 + 0.5f));
                            weight = sees * (own + 0.001f) * (clear && !full ? 1 : 0.001f);
                            fine[at] += new Vector4((high - low) * view.Gain, 1) * weight;
                        });
                    }
                });
            }

            var arrives = new Vector3[nodes];
            var little = 0.01f * average;
            if (keepLight)
                Array.Fill(arrives, Usual());
            else
                Parallel.For(0, nodes, parallel, n => arrives[n] = light.At(atlas.Position[n], atlas.Normal[n]) + little);
            Soften(atlas, arrives);
            Finish(atlas, coarse, fine, arrives, keepLight ? null : Shine(atlas));
            return coarse;
        }

        /// The sun at each node: how much of it arrives, and its light where all of it does. Null if it reaches none.
        (float Share, Vector3 Light)[]? Shine(ColorAtlas atlas)
        {
            if (light.Sun is not { } sun)
                return null;
            var result = new (float Share, Vector3 Light)[atlas.Position.Count];
            Parallel.For(0, result.Length, parallel, n => result[n] = (sun.Share(atlas.Position[n], atlas.Normal[n]), sun.Facing(atlas.Normal[n]) * sun.Power));
            return result.Any(r => r.Share > 0) ? result : null;
        }

        /// What turns a pixel of most photos into light. Divided by it, the picture is as bright as they are.
        Vector3 Usual()
        {
            float Middle(Func<Vector3, float> of) => views.Select(v => of(v.Gain)).OrderBy(g => g).ElementAt(views.Count / 2);
            return new Vector3(Middle(g => g.X), Middle(g => g.Y), Middle(g => g.Z));
        }

        /// Next to the foot of a sofa the depth is right for both the sofa and the floor. The mesh tells them apart.
        float Score(int view, Vector3 point, Vector3 normal)
        {
            var score = views[view].Score(point, normal, out _, out _);
            if (score <= 0)
                return 0;
            var way = point - views[view].Position;
            var length = way.Length();
            way /= length;
            var near = 0.02f + 0.02f / Math.Max(0.12f, -Vector3.Dot(way, normal));
            return world.Trace(views[view].Position, way, length - near, out _, 0) < 0 ? score : 0.02f * score;
        }

        int[] One(ColorAtlas atlas)
        {
            var (best, most) = (-1, 0f);
            for (var v = 0; v < views.Count; v++)
            {
                var sum = 0f;
                for (var n = 0; n < atlas.Position.Count; n++)
                {
                    var score = views[v].Score(atlas.Position[n], atlas.Normal[n], out _, out _);
                    if (score < 0.01f)
                    {
                        sum = 0;
                        break;
                    }
                    sum += score;
                }
                if (sum > most)
                    (best, most) = (v, sum);
            }
            return best < 0 ? Array.Empty<int>() : new[] { best };
        }

        /// Few photos that together show everything well.
        int[] Choose(ColorAtlas atlas)
        {
            var every = Math.Max(1, atlas.Position.Count / 3000);
            var count = (atlas.Position.Count + every - 1) / every;
            var scores = new float[views.Count][];
            Parallel.For(0, views.Count, parallel, v =>
            {
                var all = new float[count];
                for (var i = 0; i < count; i++)
                    all[i] = views[v].Score(atlas.Position[i * every], atlas.Normal[i * every], out _, out _);
                scores[v] = all;
            });
            var (first, second) = (new float[count], new float[count]);
            var chosen = new List<int>();
            var enough = 0f;
            while (chosen.Count < views.Count)
            {
                var (top, gain) = (-1, 0f);
                for (var v = 0; v < views.Count; v++)
                {
                    var sum = 0f;
                    if (!chosen.Contains(v))
                        for (var i = 0; i < count; i++)
                            sum += Math.Max(0, scores[v][i] - first[i]) + 0.3f * Math.Max(0, Math.Min(scores[v][i], first[i]) - second[i]);
                    if (sum > gain)
                        (top, gain) = (v, sum);
                }
                if (top < 0 || gain < 0.004f * enough)
                    break;
                enough += gain;
                chosen.Add(top);
                for (var i = 0; i < count; i++)
                {
                    var s = scores[top][i];
                    if (s > first[i])
                        (first[i], second[i]) = (s, first[i]);
                    else if (s > second[i])
                        second[i] = s;
                }
            }
            chosen.Sort();
            return chosen.ToArray();
        }

        /// The photo for the detail at each node. Neighbours prefer the same one, so that few borders remain.
        static int[] Label(ColorAtlas atlas, float[] score, int count)
        {
            var nodes = atlas.Position.Count;
            var beside = Beside(atlas);
            var label = new int[nodes];
            for (var n = 0; n < nodes; n++)
            {
                label[n] = -1;
                for (var k = 0; k < count; k++)
                    if (score[n * count + k] > (label[n] < 0 ? 0 : score[n * count + label[n]]))
                        label[n] = k;
            }
            var votes = new float[count];
            for (var round = 0; round < 10; round++)
                for (var n = 0; n < nodes; n++)
                {
                    if (label[n] < 0)
                        continue;
                    var most = 0f;
                    for (var k = 0; k < count; k++)
                        most = Math.Max(most, score[n * count + k]);
                    foreach (var other in beside[n])
                        if (label[other] >= 0)
                            votes[label[other]] += 1f / beside[n].Count;
                    var (top, value) = (label[n], 0f);
                    for (var k = 0; k < count; k++)
                        if (score[n * count + k] > 0 && score[n * count + k] / most + 0.6f * votes[k] is var sum && sum > value)
                            (top, value) = (k, sum);
                    label[n] = top;
                    foreach (var other in beside[n])
                        if (label[other] >= 0)
                            votes[label[other]] = 0;
                }
            return label;
        }

        /// The border of a shadow is never known exactly. A soft one that is a little wrong shows less than a sharp one.
        static void Soften(ColorAtlas atlas, Vector3[] arrives)
        {
            for (var round = 0; round < 4; round++)
            {
                var (sums, counts) = (new Vector3[arrives.Length], new int[arrives.Length]);
                foreach (var f in atlas.Faces)
                {
                    var sum = arrives[f.A] + arrives[f.B] + arrives[f.C];
                    (sums[f.A], sums[f.B], sums[f.C]) = (sums[f.A] + sum, sums[f.B] + sum, sums[f.C] + sum);
                    (counts[f.A], counts[f.B], counts[f.C]) = (counts[f.A] + 3, counts[f.B] + 3, counts[f.C] + 3);
                }
                for (var n = 0; n < arrives.Length; n++)
                    if (counts[n] > 0)
                        arrives[n] = sums[n] / counts[n];
            }
        }

        static List<int>[] Beside(ColorAtlas atlas)
        {
            var beside = new List<int>[atlas.Position.Count];
            for (var n = 0; n < beside.Length; n++)
                beside[n] = new List<int>(6);
            void Link(int a, int b)
            {
                if (a == b || beside[a].Contains(b))
                    return;
                beside[a].Add(b);
                beside[b].Add(a);
            }
            foreach (var f in atlas.Faces)
            {
                Link(f.A, f.B);
                Link(f.B, f.C);
                Link(f.C, f.A);
            }
            var first = new Dictionary<int, int>();
            for (var n = 0; n < beside.Length; n++)
                if (first.TryGetValue(atlas.Point[n], out var other))
                    Link(n, other);
                else
                    first[atlas.Point[n]] = n;
            return beside;
        }

        /// The full photo between its pixels, averaged if the texture is coarser. Full: too bright to be known.
        static Vector3 Sample(Picture p, float x, float y, float spread, out bool full)
        {
            var side = Math.Max(1, Math.Min(4, (int)(spread + 0.5f)));
            var sum = Vector3.Zero;
            full = false;
            for (var k = 0; k < side * side; k++)
            {
                var u = Math.Max(0, Math.Min(p.Width - 1.001f, x - 0.5f + ((k % side + 0.5f) / side - 0.5f) * (side > 1 ? spread : 0)));
                var v = Math.Max(0, Math.Min(p.Height - 1.001f, y - 0.5f + ((k / side + 0.5f) / side - 0.5f) * (side > 1 ? spread : 0)));
                int i = (int)u, j = (int)v;
                (u, v) = (u - i, v - j);
                int a = (j * p.Width + i) * 3, b = a + 3, c = a + p.Width * 3, d = c + 3;
                if (p.Width == 1)
                    (b, d) = (a, c);
                if (p.Height == 1)
                    (c, d) = (a, b);
                float wa = (1 - u) * (1 - v), wb = u * (1 - v), wc = (1 - u) * v, wd = u * v;
                var (rgb, linear) = (p.Rgb, ColorSpace.Linear);
                sum += new Vector3(
                    linear[rgb[a]] * wa + linear[rgb[b]] * wb + linear[rgb[c]] * wc + linear[rgb[d]] * wd,
                    linear[rgb[a + 1]] * wa + linear[rgb[b + 1]] * wb + linear[rgb[c + 1]] * wc + linear[rgb[d + 1]] * wd,
                    linear[rgb[a + 2]] * wa + linear[rgb[b + 2]] * wb + linear[rgb[c + 2]] * wc + linear[rgb[d + 2]] * wd);
                full |= rgb[a] >= ColorView.Full || rgb[a + 1] >= ColorView.Full || rgb[a + 2] >= ColorView.Full;
            }
            return sum / (side * side);
        }

        /// Takes the light out and fills what no photo shows. The result replaces coarse: textures are the largest thing in memory.
        void Finish(ColorAtlas atlas, Vector4[] coarse, Vector4[] fine, Vector3[] arrives, (float Share, Vector3 Light)[]? sun)
        {
            var nodes = atlas.Position.Count;
            var beside = sun == null ? Array.Empty<float>() : Shaded(atlas, coarse, arrives, sun);
            var sums = new Vector4[nodes];
            var trusted = new float[nodes];
            for (var f = 0; f < atlas.Faces.Count; f++)
                Each(f, (at, a, b, c) =>
                {
                    if (coarse[at].W <= 0)
                        return;
                    var weight = coarse[at].W;
                    var color = new Vector3(coarse[at].X, coarse[at].Y, coarse[at].Z) / weight;
                    if (fine[at].W > 0)
                        color += new Vector3(fine[at].X, fine[at].Y, fine[at].Z) / fine[at].W;
                    var face = atlas.Faces[f];
                    var arriving = a * arrives[face.A] + b * arrives[face.B] + c * arrives[face.C];
                    if (sun != null && a * sun[face.A].Share + b * sun[face.B].Share + c * sun[face.C].Share is var share && share > 0)
                    {
                        var full = a * sun[face.A].Light + b * sun[face.B].Light + c * sun[face.C].Light;
                        var known = beside[face.A] > 0 && beside[face.B] > 0 && beside[face.C] > 0 ? a * beside[face.A] + b * beside[face.B] + c * beside[face.C] : 0;
                        var part = InSun(ColorSpace.Luminance(color), ColorSpace.Luminance(arriving), ColorSpace.Luminance(full), share, known);
                        // Too bright for every photo, or the border of a shadow: the surroundings know better.
                        if (part < 0 || part > 0 && weight < Trusted)
                        {
                            coarse[at] = Vector4.Zero;
                            return;
                        }
                        arriving += part * full;
                    }
                    color = Vector3.Max(color, Vector3.Zero) / arriving;
                    // Brighter than white is a highlight or a mistake in the light. Keep the tone.
                    var top = Math.Max(color.X, Math.Max(color.Y, color.Z));
                    color = top > 0.95f ? color * (0.95f / top) : color;
                    coarse[at] = new Vector4(color, weight);
                    var value = new Vector4(color, 1) * Math.Min(weight, Trusted);
                    var trust = weight >= Trusted ? 1 : 0;
                    (sums[face.A], sums[face.B], sums[face.C]) = (sums[face.A] + a * value, sums[face.B] + b * value, sums[face.C] + c * value);
                    (trusted[face.A], trusted[face.B], trusted[face.C]) = (trusted[face.A] + a * trust, trusted[face.B] + b * trust, trusted[face.C] + c * trust);
                });
            var replace = Fill(atlas, sums, trusted);
            Parallel.For(0, atlas.Faces.Count, parallel, f =>
            {
                var face = atlas.Faces[f];
                Each(f, (at, a, b, c) =>
                {
                    var weight = coarse[at].W;
                    // Close to well seen parts a doubtful pixel is filled. Elsewhere, on a thin leg, it is all there is.
                    var doubt = a * (replace[face.A] ? 1 : 0) + b * (replace[face.B] ? 1 : 0) + c * (replace[face.C] ? 1 : 0);
                    var share = Math.Min(1, weight / (Trusted * (0.002f + 0.998f * Math.Min(1, 2 * doubt))));
                    if (share < 1)
                    {
                        var fill = a * sums[face.A] + b * sums[face.B] + c * sums[face.C];
                        coarse[at] = fill + share * (coarse[at] - fill);
                    }
                    coarse[at].W = share;
                });
            });
            Bleed(atlas, coarse);

            void Each(int f, Action<int, float, float, float> pixel)
            {
                var face = atlas.Faces[f];
                ColorAtlas.Raster(face.Ua, face.Ub, face.Uc, atlas.Width, atlas.Height, (x, y, a, b, c) =>
                {
                    if (atlas.Owner[y * atlas.Width + x] == f)
                        pixel(y * atlas.Width + x, a, b, c);
                });
            }
        }

        /// How much of the sun shines on a pixel, or -1 if that cannot be told. The windows say where it should shine, but a frame, a
        /// blind or a tree throws shadows nobody knows about. So the brightness decides, as long as it fits the colour close by.
        static float InSun(float bright, float shade, float sun, float share, float beside)
        {
            var step = MathF.Log(1 + sun / Math.Max(1e-6f, shade));
            // In a flat light both sides look alike, and a border does not show.
            if (step < 0.7f)
                return share;
            if (beside <= 0)
                return share > 0.99f ? 1 : -1;
            // 0 is the brightness of the surroundings in the shade, 1 the same in the sun.
            var at = MathF.Log(Math.Max(1e-6f, bright) / (beside * shade)) / step;
            var middle = share > 0.99f ? 0.42f : 0.5f;
            return at > middle + 0.13f ? 1 : at < middle - 0.13f ? 0 : -1;
        }

        /// How bright the surface itself is at each node, from the closest places the sun does not reach. 0 if there are none.
        float[] Shaded(ColorAtlas atlas, Vector4[] coarse, Vector3[] arrives, (float Share, Vector3 Light)[] sun)
        {
            var (sums, weights) = (new float[sun.Length], new float[sun.Length]);
            for (var f = 0; f < atlas.Faces.Count; f++)
            {
                var face = atlas.Faces[f];
                if (sun[face.A].Share + sun[face.B].Share + sun[face.C].Share > 0)
                    continue;
                ColorAtlas.Raster(face.Ua, face.Ub, face.Uc, atlas.Width, atlas.Height, (x, y, a, b, c) =>
                {
                    var pixel = coarse[y * atlas.Width + x];
                    if (atlas.Owner[y * atlas.Width + x] != f || pixel.W < Trusted)
                        return;
                    var own = ColorSpace.Luminance(new Vector3(pixel.X, pixel.Y, pixel.Z)) / pixel.W / ColorSpace.Luminance(a * arrives[face.A] + b * arrives[face.B] + c * arrives[face.C]);
                    (sums[face.A], sums[face.B], sums[face.C]) = (sums[face.A] + a * own, sums[face.B] + b * own, sums[face.C] + c * own);
                    (weights[face.A], weights[face.B], weights[face.C]) = (weights[face.A] + a, weights[face.B] + b, weights[face.C] + c);
                });
            }
            var beside = Beside(atlas);
            var queue = new Queue<int>();
            for (var n = 0; n < sums.Length; n++)
                if (weights[n] > 0)
                {
                    sums[n] /= weights[n];
                    queue.Enqueue(n);
                }
            var order = new List<int>();
            while (queue.Count > 0)
                foreach (var other in beside[queue.Dequeue()])
                    if (weights[other] <= 0 && sums[other] == 0)
                    {
                        sums[other] = beside[other].Where(o => sums[o] > 0).Average(o => sums[o]);
                        order.Add(other);
                        queue.Enqueue(other);
                    }
            for (var round = 0; round < 60; round++)
                foreach (var n in order)
                    sums[n] = beside[n].Average(o => sums[o]);
            return sums;
        }

        /// The weight of a pixel that at least one photo shows away from any edge.
        const float Trusted = 0.003f;

        /// Spreads the colours of the well seen nodes to the others. True for nodes that lost their own colour.
        bool[] Fill(ColorAtlas atlas, Vector4[] sums, float[] trusted)
        {
            const int close = 3;
            var beside = Beside(atlas);
            var steps = new int[sums.Length];
            var queue = new Queue<int>();
            for (var n = 0; n < sums.Length; n++)
            {
                steps[n] = trusted[n] > 0.5f ? 0 : int.MaxValue;
                if (steps[n] == 0)
                    queue.Enqueue(n);
            }
            while (queue.Count > 0)
            {
                var n = queue.Dequeue();
                foreach (var other in beside[n])
                    if (steps[n] < close && steps[other] == int.MaxValue)
                    {
                        steps[other] = steps[n] + 1;
                        queue.Enqueue(other);
                    }
            }
            var known = new bool[sums.Length];
            for (var n = 0; n < sums.Length; n++)
            {
                known[n] = sums[n].W > 0 && (steps[n] == 0 || steps[n] == int.MaxValue);
                sums[n] = known[n] ? sums[n] / sums[n].W : Vector4.Zero;
                if (known[n])
                    queue.Enqueue(n);
            }
            var reached = (bool[])known.Clone();
            var order = new List<int>();
            while (queue.Count > 0)
            {
                var n = queue.Dequeue();
                if (!known[n])
                {
                    sums[n] = Mean(n);
                    order.Add(n);
                }
                foreach (var other in beside[n])
                    if (!reached[other])
                    {
                        reached[other] = true;
                        queue.Enqueue(other);
                    }
            }
            for (var round = 0; round < 60; round++)
                foreach (var n in order)
                    sums[n] = Mean(n);

            Vector4 Mean(int n)
            {
                var sum = Vector4.Zero;
                foreach (var other in beside[n])
                    sum += sums[other];
                return sum / Math.Max(1e-6f, sum.W);
            }

            // Parts that hang together with nothing seen take the closest colour.
            var from = Enumerable.Range(0, sums.Length).Where(n => known[n]).ToArray();
            var every = Math.Max(1, from.Length / 500);
            Parallel.For(0, sums.Length, parallel, n =>
            {
                if (reached[n])
                    return;
                var (closest, far) = (new Vector4(0.4f, 0.4f, 0.4f, 1), float.MaxValue);
                for (var i = 0; i < from.Length; i += every)
                    if ((atlas.Position[from[i]] - atlas.Position[n]).LengthSquared() is var d && d < far)
                        (closest, far) = (sums[from[i]], d);
                sums[n] = closest;
            });
            return known.Select(k => !k).ToArray();
        }

        /// Continues each chart a few pixels, or its border would show when the texture is drawn smaller.
        public static void Bleed(ColorAtlas atlas, Vector4[] colors)
        {
            var (w, h) = (atlas.Width, atlas.Height);
            var filled = new bool[atlas.Owner.Length];
            for (var i = 0; i < filled.Length; i++)
                filled[i] = atlas.Owner[i] >= 0;
            var edge = new List<int>();
            for (var i = 0; i < filled.Length; i++)
                if (!filled[i])
                    edge.Add(i);
            for (var round = 0; round < 8 && edge.Count > 0; round++)
            {
                var set = new List<(int, Vector4)>();
                var left = new List<int>();
                foreach (var i in edge)
                {
                    var (sum, count) = (Vector4.Zero, 0);
                    if (i % w > 0 && filled[i - 1])
                        (sum, count) = (sum + colors[i - 1], count + 1);
                    if (i % w < w - 1 && filled[i + 1])
                        (sum, count) = (sum + colors[i + 1], count + 1);
                    if (i >= w && filled[i - w])
                        (sum, count) = (sum + colors[i - w], count + 1);
                    if (i + w < filled.Length && filled[i + w])
                        (sum, count) = (sum + colors[i + w], count + 1);
                    if (count > 0)
                        set.Add((i, sum / count));
                    else
                        left.Add(i);
                }
                foreach (var (i, color) in set)
                    (colors[i], filled[i]) = (color, true);
                edge = left;
            }
        }

        /// Keeps the photos used last. All of them together would need gigabytes.
        sealed class Cache
        {
            readonly IReadOnlyList<ColorView> views;
            readonly long limit;
            readonly Dictionary<int, Picture> held = new Dictionary<int, Picture>();
            readonly List<int> used = new List<int>();

            public Cache(IReadOnlyList<ColorView> views, long limit) => (this.views, this.limit) = (views, limit);

            public Picture Get(int view)
            {
                used.Remove(view);
                used.Add(view);
                return held[view];
            }

            /// Reads what is missing at the same time.
            public void Prepare(IEnumerable<int> wanted, ParallelOptions parallel)
            {
                var all = wanted.ToArray();
                if (held.ContainsKey(all[0]))
                    return;
                var missing = all.Where(v => !held.ContainsKey(v)).ToArray();
                var read = new Picture[missing.Length];
                Parallel.For(0, missing.Length, parallel, i => read[i] = views[missing[i]].ReadPhoto());
                for (var i = 0; i < missing.Length; i++)
                {
                    held[missing[i]] = read[i];
                    used.Add(missing[i]);
                }
                while (used.Count > all.Length && held.Values.Sum(p => (long)p.Rgb.Length) > limit)
                {
                    var oldest = used.First(v => !all.Contains(v));
                    used.Remove(oldest);
                    held.Remove(oldest);
                }
            }
        }
    }
}
