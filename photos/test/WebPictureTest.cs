using System.Text;
using SkiaSharp;
using Vistara.Photos;
using Xunit;

public sealed class WebPictureTest : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("vistara-").FullName;

    public void Dispose() => Directory.Delete(dir, true);

    /// The left half is clear. Behind the picture the file says where it was taken.
    static byte[] Picture(SKWebpEncoderCompression kind)
    {
        using var picture = new SKBitmap(new SKImageInfo(40, 30, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        for (var y = 0; y < 30; y++)
            for (var x = 0; x < 40; x++)
                picture.SetPixel(x, y, x < 20 ? SKColors.Transparent : new SKColor(200, 80, 40));
        using var pixels = picture.PeekPixels();
        using var webp = pixels.Encode(new SKWebpEncoderOptions(kind, 90));
        byte[] about = [.. "EXIF"u8, 8, 0, 0, 0, .. "at home!"u8];
        byte[] all = [.. webp!.ToArray(), .. about];
        BitConverter.GetBytes(all.Length - 8).CopyTo(all, 4);
        return all;
    }

    [Theory]
    [InlineData(SKWebpEncoderCompression.Lossless)]
    [InlineData(SKWebpEncoderCompression.Lossy)]
    public void A_picture_keeps_its_colours_and_loses_its_place(SKWebpEncoderCompression kind)
    {
        var (file, png) = (Path.Combine(dir, "a.webp"), Path.Combine(dir, "a.png"));
        File.WriteAllBytes(file, Picture(kind));

        WebPicture.Convert(file, png);

        using var found = SKBitmap.Decode(png);
        Assert.Equal((40, 30), (found.Width, found.Height));
        Assert.Equal(0, found.GetPixel(5, 15).Alpha);
        Assert.InRange(found.GetPixel(35, 15).Red, 190, 210);
        Assert.InRange(found.GetPixel(35, 15).Green, 70, 90);
        Assert.DoesNotContain("at home!", Encoding.Latin1.GetString(File.ReadAllBytes(png)));
    }

    [Fact]
    public void A_broken_one_is_a_problem()
    {
        var file = Path.Combine(dir, "a.webp");
        File.WriteAllBytes(file, [.. Picture(SKWebpEncoderCompression.Lossless).Take(30)]);
        Assert.Equal("picture", Assert.Throws<Problem>(() => WebPicture.Convert(file, Path.Combine(dir, "a.png"))).Reason);
    }
}
