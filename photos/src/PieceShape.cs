using System.Numerics;
using Vistara.Core;

namespace Vistara.Photos;

/// Makes a model of a piece of furniture from one photo and its size.
sealed class PieceShape
{
    /// Points of the grid along each side of the cube.
    const int Count = 257;
    const float Cell = 2 * ShapeNetwork.Reach / (Count - 1);
    const int MostTriangles = 16000, MostPixels = 1024;

    readonly ShapeNetwork network;
    readonly float[] photo, share;
    readonly CancellationToken cancel;
    float[] field = [];
    (Vector2 By, Vector2 Off) fit;

    PieceShape(ShapeNetwork network, float[] photo, float[] share, CancellationToken cancel) =>
        (this.network, this.photo, this.share, this.cancel) = (network, photo, share, cancel);

    /// Stands upright with its front to positive z.
    public static byte[] Make((Image Picture, byte[]? Cover) from, Vec3 size, string folder, CancellationToken cancel)
    {
        var cover = from.Cover != null && from.Cover.Any(c => c < 255) ? from.Cover : CutoutNetwork.Cover(folder, from.Picture);
        // Nothing stands out, or everything is one thing.
        if (cover.Count(c => c > 127) is var many && (many < cover.Length / 200 || many > cover.Length * 0.98))
            throw new Problem("no_ground");
        var cut = new PhotoPiece(from.Picture.Width, from.Picture.Height, from.Picture.Pixels, cover);
        var (photo, share) = cut.Framed(ShapeNetwork.Side, ShapeNetwork.Fills);
        var grey = new float[photo.Length];
        for (var i = 0; i < grey.Length; i++)
            grey[i] = photo[i] * share[i / 3] + 0.5f * (1 - share[i / 3]);
        using var network = new ShapeNetwork(folder, grey);
        return new PieceShape(network, photo, share, cancel).Model(size);
    }

    static Vector3 At(int x, int y, int z) => new Vector3(x, y, z) * Cell - new Vector3(ShapeNetwork.Reach);

    /// Where the camera of the network sees a place, in pixels.
    static Vector2 Seen(Vector3 p) => new Vector2(ShapeNetwork.Side / 2f) + new Vector2(p.X, -p.Y) * (ShapeNetwork.Side / 2f / (ShapeNetwork.Slope * (ShapeNetwork.Away - p.Z)));

    /// The real camera was another one, so the shape is laid over the piece in the photo: a stretch and a shift.
    (Vector2 By, Vector2 Off) Fit(Vector3[] points)
    {
        var seen = points.Select(Seen).ToArray();
        var (low, high) = (seen.Aggregate(Vector2.Min), seen.Aggregate(Vector2.Max));
        var inside = Enumerable.Range(0, share.Length).Where(i => share[i] > 0.5f).Select(i => new Vector2(i % ShapeNetwork.Side, i / ShapeNetwork.Side)).ToArray();
        var (left, right) = (inside.Aggregate(Vector2.Min), inside.Aggregate(Vector2.Max) + Vector2.One);
        var by = Vector2.Clamp((right - left) / (high - low), new Vector2(0.8f), new Vector2(1.25f));
        return (by, (left + right) / 2 - (low + high) / 2 * by);
    }

    byte[] Model(Vec3 size)
    {
        field = Field();
        var (points, triangles) = Volume.Surface(field, Count, Cell, new Vector3(-ShapeNetwork.Reach));
        if (triangles.Length < 300)
            throw new Problem("no_shape");
        var flat = new float[points.Length * 3];
        for (var i = 0; i < points.Length; i++)
            points[i].CopyTo(flat, i * 3);
        fit = Fit(points);
        var real = new Vector3((float)size.X, (float)size.Y, (float)size.Z);
        var turn = Upright(points, triangles, real);
        var turned = points.Select(p => Vector3.Transform(p, turn)).ToArray();
        return PaintedPiece.Write(new Mesh(flat, triangles), MostTriangles, MostPixels, Colors,
            turn * Matrix4x4.CreateScale(real / (turned.Aggregate(Vector3.Max) - turned.Aggregate(Vector3.Min))));
    }

    /// The network leaves a piece as the camera saw it: turned to the side, and tilted if the photo was taken from above.
    /// Furniture has most of its surfaces along 3 directions, fills its box well, and the shop knows how the sides of the box compare.
    static Matrix4x4 Upright(Vector3[] points, int[] triangles, Vector3 size)
    {
        var step = Math.Max(1, triangles.Length / 3 / 4000);
        var faces = new List<(Vector3 Middle, Vector3 Normal)>();
        for (var t = 0; t < triangles.Length; t += 3 * step)
        {
            var (a, b, c) = (points[triangles[t]], points[triangles[t + 1]], points[triangles[t + 2]]);
            faces.Add(((a + b + c) / 3, Vector3.Cross(b - a, c - a)));
        }
        var all = faces.Sum(f => f.Normal.Length());
        var wanted = new Vector3(MathF.Log(size.X), MathF.Log(size.Y), MathF.Log(size.Z));

        static Matrix4x4 Turn(float yaw, float pitch) => Matrix4x4.CreateRotationX(pitch * MathF.PI / 180) * Matrix4x4.CreateRotationY(yaw * MathF.PI / 180);

        // Of its box only when the rough direction is still open: that is a little askew from the perspective.
        float Score(float yaw, float pitch, bool isRough)
        {
            var (turn, along, low, high) = (Turn(yaw, pitch), 0f, new Vector3(float.MaxValue), new Vector3(float.MinValue));
            foreach (var (middle, normal) in faces)
            {
                var (p, n) = (Vector3.Transform(middle, turn), Vector3.TransformNormal(normal, turn));
                (low, high) = (Vector3.Min(low, p), Vector3.Max(high, p));
                var length = n.Length();
                if (length <= 0)
                    continue;
                n = n * n / (length * length);
                along += length * Vector3.Dot(n, n);
            }
            if (!isRough)
                return along;
            var box = high - low;
            var off = new Vector3(MathF.Log(box.X), MathF.Log(box.Y), MathF.Log(box.Z)) - wanted;
            off -= new Vector3((off.X + off.Y + off.Z) / 3);
            return along / all - 0.2f * MathF.Log(box.X * box.Y * box.Z) - 0.3f * off.Length() - 0.0005f * (MathF.Abs(yaw) + MathF.Abs(pitch));
        }

        var tries = from yaw in Enumerable.Range(-18, 37) from pitch in Enumerable.Range(-3, 15) select (Yaw: yaw * 5f, Pitch: pitch * 5f);
        var best = tries.AsParallel().MaxBy(t => Score(t.Yaw, t.Pitch, true));
        foreach (var fine in new[] { 4f, 2f, 1f, 0.5f })
            best = (from yaw in Enumerable.Range(-2, 5) from pitch in Enumerable.Range(-2, 5) select (Yaw: best.Yaw + yaw * fine, Pitch: best.Pitch + pitch * fine)).AsParallel().MaxBy(t => Score(t.Yaw, t.Pitch, false));
        return Turn(best.Yaw, best.Pitch);
    }

    /// What the photo shows, and what the network guesses for the rest.
    Vector3[] Colors(Vector3[] points, Vector3[] normals)
    {
        var guessed = network.Ask(points, cancel).Colors;
        var seen = new (Vector3 Color, float Trust)[points.Length];
        Parallel.For(0, points.Length, i =>
        {
            var to = Vector3.Normalize(new Vector3(0, 0, ShapeNetwork.Away) - points[i]);
            var facing = Math.Clamp((Vector3.Dot(to, normals[i]) - 0.15f) / 0.35f, 0, 1);
            if (facing > 0 && !IsHidden(points[i] + normals[i] * Cell, to) && Pixel(points[i]) is var (color, share))
                seen[i] = (color, facing * share);
        });
        // The guess is a little too dark or has another tint.
        var tint = new float[3];
        var sure = Enumerable.Range(0, points.Length).Where(i => seen[i].Trust > 0.9f).ToArray();
        for (var c = 0; c < 3; c++)
            tint[c] = sure.Length < 100 ? 1 : Math.Clamp(sure.Sum(i => seen[i].Color[c]) / MathF.Max(sure.Sum(i => guessed[i][c]), 1e-3f), 0.7f, 1.5f);
        var by = new Vector3(tint[0], tint[1], tint[2]);
        return [.. guessed.Select((g, i) => Vector3.Lerp(g * by, seen[i].Color, seen[i].Trust))];
    }

    bool IsHidden(Vector3 from, Vector3 to)
    {
        for (var way = Cell; way < 2; way += Cell)
        {
            var at = (from + to * way + new Vector3(ShapeNetwork.Reach)) / Cell;
            var (x, y, z) = ((int)(at.X + 0.5f), (int)(at.Y + 0.5f), (int)(at.Z + 0.5f));
            if (x < 0 || y < 0 || z < 0 || x >= Count || y >= Count || z >= Count)
                return false;
            if (field[(z * Count + y) * Count + x] > 0)
                return true;
        }
        return false;
    }

    /// Next to the edge of the piece the photo is not trusted, as the shape does not fit it to the pixel.
    (Vector3 Color, float Share)? Pixel(Vector3 point)
    {
        const int Side = ShapeNetwork.Side, Edge = 4;
        var at = Seen(point) * fit.By + fit.Off;
        var (x, y) = (at.X - 0.5f, at.Y - 0.5f);
        var (x0, y0) = ((int)MathF.Floor(x), (int)MathF.Floor(y));
        if (x0 < Edge || y0 < Edge || x0 >= Side - Edge - 1 || y0 >= Side - Edge - 1)
            return null;
        var (color, least) = (Vector3.Zero, 1f);
        for (var k = 0; k < 4; k++)
        {
            var i = (y0 + (k >> 1)) * Side + x0 + (k & 1);
            var by = (1 - MathF.Abs(x - x0 - (k & 1))) * (1 - MathF.Abs(y - y0 - (k >> 1)));
            color += by * new Vector3(photo[i * 3], photo[i * 3 + 1], photo[i * 3 + 2]);
        }
        foreach (var (dx, dy) in new[] { (Edge, 0), (-Edge, 0), (0, Edge), (0, -Edge) })
            least = MathF.Min(least, 0.5f * (share[(y0 + dy) * Side + x0 + dx] + share[(y0 + dy / 2) * Side + x0 + dx / 2]));
        return (color, least);
    }

    /// How far inside each point is, in steps of the density. The whole grid would take long, so only what is near the surface is asked for.
    float[] Field()
    {
        const int Step = 2, Coarse = (Count - 1) / Step + 1;
        var rough = Ask([.. Enumerable.Range(0, Coarse * Coarse * Coarse).Select(i => At(i % Coarse * Step, i / Coarse % Coarse * Step, i / Coarse / Coarse * Step))]);
        var field = new float[Count * Count * Count];
        var fine = new bool[field.Length];
        Parallel.For(0, Coarse - 1, z =>
        {
            for (var y = 0; y < Coarse - 1; y++)
                for (var x = 0; x < Coarse - 1; x++)
                {
                    var (least, most) = (float.MaxValue, float.MinValue);
                    for (var k = 0; k < 8; k++)
                    {
                        var v = rough[((z + (k >> 2)) * Coarse + y + (k >> 1 & 1)) * Coarse + x + (k & 1)];
                        (least, most) = (MathF.Min(least, v), MathF.Max(most, v));
                    }
                    // A thin leg can lie between the points.
                    var isNear = least < 0 && most > -2.5f;
                    for (var c = z * Step; c <= (z + 1) * Step; c++)
                        for (var b = y * Step; b <= (y + 1) * Step; b++)
                            for (var a = x * Step; a <= (x + 1) * Step; a++)
                                if (isNear)
                                    fine[(c * Count + b) * Count + a] = true;
                                else if (!fine[(c * Count + b) * Count + a])
                                    field[(c * Count + b) * Count + a] = least < 0 ? -1 : 1;
                }
        });
        var asked = Enumerable.Range(0, fine.Length).Where(i => fine[i]).ToArray();
        var found = Ask([.. asked.Select(i => At(i % Count, i / Count % Count, i / Count / Count))]);
        for (var i = 0; i < asked.Length; i++)
            field[asked[i]] = found[i];
        return field;
    }

    float[] Ask(Vector3[] points) => [.. network.Ask(points, cancel).Density.Select(d => MathF.Log(MathF.Max(d, 1e-6f) / ShapeNetwork.Dense))];
}
