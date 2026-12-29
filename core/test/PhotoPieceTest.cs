using Vistara.Core;
using Xunit;

public sealed class PhotoPieceTest
{
    /// 200 x 200 pixels with an even background.
    static byte[] Photo(Func<int, int, (byte, byte, byte)?> piece, Func<int, int, byte>? ground = null)
    {
        var rgb = new byte[200 * 200 * 3];
        for (var i = 0; i < 200 * 200; i++)
        {
            var g = ground?.Invoke(i % 200, i / 200) ?? 250;
            (rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2]) = piece(i % 200, i / 200) ?? (g, g, g);
        }
        return rgb;
    }

    /// A table: a top and 2 legs, and a small logo in the corner of the photo.
    static readonly PhotoPiece Table = new(200, 200, Photo((x, y) =>
        x is >= 40 and < 160 && (y is >= 80 and < 100 || y is >= 100 and < 160 && x is < 50 or >= 150) && y < 160 && y >= 80 || x is > 190 and < 195 && y is > 5 and < 10 ? (120, 70, 30) : null));

    [Fact]
    public void Only_the_piece_is_left_of_the_photo()
    {
        Assert.Equal(120.0 / 80, Table.Shape, 9);
        var mesh = Table.Mesh(new(1.2, 0.8, 0.6));
        var (x, y, z) = (Of(mesh, 0), Of(mesh, 1), Of(mesh, 2));
        Assert.Equal((1.2, 0.8, 0.6), (Math.Round(x.Max() - x.Min(), 4), Math.Round(y.Max() - y.Min(), 4), Math.Round(z.Max() - z.Min(), 4)));
        // Closed: top and legs together. Between the legs there is nothing.
        Assert.Equal((1.2 * 0.2 + 2 * 0.1 * 0.6) * 0.6, Volume(mesh), 3);
        using var file = new MemoryStream();
        Glb.Write(file, mesh, Table.Png());
        Assert.True(file.Length < 100_000);
    }

    [Fact]
    public void Without_an_even_background_it_is_a_box()
    {
        var photo = new PhotoPiece(200, 200, Photo((_, _) => null, (x, y) => (byte)(x * y * 7 % 251)));
        Assert.Equal(1, photo.Shape);
        Assert.Equal(12, photo.Mesh(new(1, 1, 1)).Triangles.Length / 3);
        Assert.Equal(1, Volume(photo.Mesh(new(1, 1, 1))), 5);
        Assert.Equal(12, new PhotoPiece(200, 200, Photo((_, _) => null)).Mesh(new(1, 1, 1)).Triangles.Length / 3);
    }

    static float[] Of(Mesh mesh, int axis) => [.. mesh.Positions.Where((_, i) => i % 3 == axis)];

    /// Positive only if all fronts are outside.
    static double Volume(Mesh mesh)
    {
        var (p, t, sum) = (mesh.Positions, mesh.Triangles, 0.0);
        for (var i = 0; i < t.Length; i += 3)
        {
            var (a, b, c) = (t[i] * 3, t[i + 1] * 3, t[i + 2] * 3);
            sum += p[a] * (p[b + 1] * (double)p[c + 2] - p[b + 2] * (double)p[c + 1]) - p[a + 1] * (p[b] * (double)p[c + 2] - p[b + 2] * (double)p[c]) + p[a + 2] * (p[b] * (double)p[c + 1] - p[b + 1] * (double)p[c]);
        }
        return sum / 6;
    }
}
