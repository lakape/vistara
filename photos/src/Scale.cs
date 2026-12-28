using System.Numerics;
using System.Text.Json;

namespace Vistara.Photos;

/// A pixel in a photo as it is shown upright, from its upper left corner.
sealed record Mark(string Photo, double X, double Y);

/// One distance the user measured. Each of its 2 points is marked in at least 2 photos.
sealed record Measured(double Metres, IReadOnlyList<IReadOnlyList<Mark>> Points)
{
    /// { "metres": 2.5, "points": [[{ "photo": "a.jpg", "x": 1, "y": 2 }, ...], [...]] }
    public static Measured Read(string file)
    {
        try
        {
            var read = JsonSerializer.Deserialize<Measured>(File.ReadAllText(file), new JsonSerializerOptions(JsonSerializerDefaults.Web) { AllowTrailingCommas = true });
            if (read is { Metres: > 0 and < 10000, Points.Count: 2 } && read.Points.All(p => p != null && p.Select(m => m.Photo).Distinct().Count() >= 2))
                return read;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // The same answer as for a wrong content.
        }
        throw new Problem("distance_malformed");
    }
}

static class Scale
{
    /// Metres per unit of the model. Views carry the calibration of the photos as they were taken.
    /// Find gives the view of a photo and how many pixels of it make one pixel of the view, or null if the photo has no place.
    public static float FromDistance(Measured distance, Func<string, (View View, double Shrink)?> find)
    {
        var points = distance.Points.Select(marks => Meet([.. marks.Select(m =>
        {
            var (view, shrink) = find(m.Photo) ?? throw new Problem("distance_photo", m.Photo);
            var ray = view.Camera.Ray(m.X / shrink, m.Y / shrink);
            return (view.Position, Vector3.Normalize(Vector3.Transform(new Vector3(ray, 1), view.Turn)));
        })])).ToArray();
        var length = Vector3.Distance(points[0], points[1]);
        return length > 0 && float.IsFinite(length) ? (float)(distance.Metres / length) : throw new Problem("distance_unclear");
    }

    /// The place nearest to all rays. They have to come from different directions and pass each other closely.
    static Vector3 Meet((Vector3 From, Vector3 Way)[] rays)
    {
        // Sum of (1 - w wT) p = sum of (1 - w wT) from
        var (m, side) = (new Matrix4x4(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1), Vector3.Zero);
        var middle = rays.Aggregate(Vector3.Zero, (s, r) => s + r.From) / rays.Length;
        foreach (var (from, w) in rays)
        {
            m.M11 += 1 - w.X * w.X;
            m.M12 -= w.X * w.Y;
            m.M13 -= w.X * w.Z;
            m.M22 += 1 - w.Y * w.Y;
            m.M23 -= w.Y * w.Z;
            m.M33 += 1 - w.Z * w.Z;
            side += from - middle - w * Vector3.Dot(w, from - middle);
        }
        (m.M21, m.M31, m.M32) = (m.M12, m.M13, m.M23);
        var widest = rays.SelectMany(a => rays, (a, b) => Vector3.Dot(a.Way, b.Way)).Min();
        if (widest > MathF.Cos(1.5f * MathF.PI / 180) || !Matrix4x4.Invert(m, out var inverse))
            throw new Problem("distance_unclear");
        var place = Vector3.Transform(side, inverse) + middle;
        foreach (var (from, way) in rays)
        {
            var along = Vector3.Dot(place - from, way);
            // More than about 1 degree off means that 2 different things were marked.
            if (along <= 0 || Vector3.Distance(place, from + way * along) > along * 0.02f)
                throw new Problem("distance_unclear");
        }
        return place;
    }

    /// Metres per unit from the places in the photos. Within a home they are too inexact to say anything.
    /// Photos along a line leave open how the model is turned around it, so only Wide ones say which way is up.
    public static (Similarity Fit, bool Wide)? FromPlaces(IReadOnlyList<(Vector3 Position, (double Latitude, double Longitude, double Height) Place)> views)
    {
        const double Earth = 6371000, Radian = Math.PI / 180;
        if (views.Count < 5)
            return null;
        var (latitude, longitude, height) = (views.Average(v => v.Place.Latitude), views.Average(v => v.Place.Longitude), views.Average(v => v.Place.Height));
        // East, up, south: right-handed with Y up.
        var pairs = views.Select(v => (v.Position, new Vector3(
            (float)((v.Place.Longitude - longitude) * Radian * Earth * Math.Cos(latitude * Radian)),
            (float)(v.Place.Height - height),
            (float)((latitude - v.Place.Latitude) * Radian * Earth)))).ToArray();
        var spread = pairs.Average(p => p.Item2.Length());
        if (spread < 15 || Similarity.Fit(pairs) is not { } fit)
            return null;
        var off = Linear.Median(pairs.Select(p => Vector3.Distance(fit.Apply(p.Position), p.Item2)));
        if (off >= spread * 0.15f)
            return null;
        var (xx, zz, xz) = (pairs.Average(p => p.Item2.X * p.Item2.X), pairs.Average(p => p.Item2.Z * p.Item2.Z), pairs.Average(p => p.Item2.X * p.Item2.Z));
        var narrow = MathF.Sqrt(MathF.Max(0, (xx + zz) / 2 - MathF.Sqrt((xx - zz) * (xx - zz) / 4 + xz * xz)));
        return (fit, narrow > 15);
    }
}
