using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vistara.Photos;

/// A photo of the folder. Without a reason it takes part, and its working copy is images/<Number>.jpg.
sealed record Photo(string File, string Number, int Width, int Height, string? Reason = null)
{
    /// Pixels of the upright photo per pixel of the working copy.
    public double Shrink => Math.Max(1, (double)Math.Max(Width, Height) / Album.Size);
}

/// Sorts the photos and makes working copies that are upright, of a sensible size and free of metadata.
static class Album
{
    public const int Size = 3200;
    static readonly string[] Pictures = [".jpg", ".jpeg", ".png"];
    static readonly string[] Others = [".heic", ".heif", ".dng", ".nef", ".cr2", ".cr3", ".arw", ".raf", ".tif", ".tiff", ".webp", ".avif", ".mp4", ".mov"];

    public static string[] Files(string folder) =>
        [.. Directory.EnumerateFiles(folder).Where(f => Pictures.Concat(Others).Contains(Path.GetExtension(f).ToLowerInvariant())).Order(StringComparer.OrdinalIgnoreCase)];

    /// Changes with every photo that is added, removed or edited.
    public static string Key(string[] files) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        "1\n" + string.Join('\n', files.Select(f => $"{Path.GetFileName(f)}|{new FileInfo(f).Length}|{File.GetLastWriteTimeUtc(f).Ticks}")))));

    public static IReadOnlyList<Photo> Open(string[] files, string work, Action<double> progress, CancellationToken cancel)
    {
        var list = Path.Combine(work, "photos.json");
        if (File.Exists(list))
            return JsonSerializer.Deserialize<Photo[]>(File.ReadAllText(list))!;

        var images = Directory.CreateDirectory(Path.Combine(work, "images")).FullName;
        var looks = new (Photo Photo, float Sharp, float[] Tiny)[files.Length];
        var done = 0;
        // A decoded photo takes up to 150 MB.
        Parallel.For(0, files.Length, new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6) }, i =>
        {
            looks[i] = Look(files[i], (i + 1).ToString("0000"), images);
            progress((double)Interlocked.Increment(ref done) / files.Length);
        });

        var sharp = Linear.Median(looks.Where(l => l.Photo.Reason == null).Select(l => l.Sharp));
        var photos = new List<Photo>();
        for (var i = 0; i < looks.Length; i++)
        {
            var (photo, own, tiny) = looks[i];
            if (photo.Reason == null && own < sharp * 0.4f)
                photo = photo with { Reason = "blurred" };
            for (var k = 0; k < i && photo.Reason == null; k++)
                if (photos[k].Reason == null && Same(tiny, looks[k].Tiny))
                    photo = photo with { Reason = "duplicate" };
            photos.Add(photo);
            if (photo.Reason != null)
                File.Delete(Path.Combine(images, photo.Number + ".jpg"));
        }
        File.WriteAllText(list + ".tmp", JsonSerializer.Serialize(photos));
        File.Move(list + ".tmp", list, true);
        return photos;
    }

    static (Photo, float, float[]) Look(string file, string number, string images)
    {
        var name = Path.GetFileName(file);
        if (!Pictures.Contains(Path.GetExtension(file).ToLowerInvariant()))
            return (new Photo(name, number, 0, 0, "format"), 0, []);
        Image image;
        try
        {
            var bytes = File.ReadAllBytes(file);
            image = Image.Decode(bytes).Upright(Exif.Read(bytes).Orientation);
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
        {
            // The decoder throws whatever a broken file leads to.
            return (new Photo(name, number, 0, 0, "broken"), 0, []);
        }
        var photo = new Photo(name, number, image.Width, image.Height);
        if (Math.Min(image.Width, image.Height) < 480)
            return (photo with { Reason = "small" }, 0, []);
        var small = image.Shrink(1000);
        var tiny = small.Resize(32, 32).Grey();
        if (tiny.Average() < 18)
            return (photo with { Reason = "dark" }, 0, tiny);
        image.Shrink(Size).SaveJpeg(Path.Combine(images, number + ".jpg"));
        return (photo, Sharpness(small), tiny);
    }

    /// How much of the contrast is left in the finest details. A white wall has little contrast, but what it has is still sharp.
    static float Sharpness(Image image)
    {
        var grey = image.Grey();
        var (fine, coarse) = (0.0, 1.0);
        for (var y = 4; y < image.Height - 4; y += 2)
            for (var x = 4; x < image.Width - 4; x += 2)
            {
                var at = y * image.Width + x;
                foreach (var step in new[] { 1, image.Width })
                {
                    fine += Math.Pow(grey[at + step] - grey[at], 2);
                    coarse += Math.Pow(grey[at + 4 * step] - grey[at - 4 * step], 2);
                }
            }
        return (float)Math.Sqrt(fine / coarse);
    }

    static bool Same(float[] a, float[] b)
    {
        // Compared with its own contrast, as 2 pieces of white wall also look alike.
        var (sum, contrast, mean, other) = (0f, 0f, a.Average(), b.Average());
        for (var i = 0; i < a.Length; i++)
            (sum, contrast) = (sum + MathF.Abs(a[i] - mean - b[i] + other), contrast + MathF.Abs(a[i] - mean));
        return sum <= contrast * 0.03f;
    }
}
