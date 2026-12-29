using System.Numerics;
using System.Runtime.CompilerServices;
using Vistara.Core;
using Xunit;

public sealed class ModelFileTest
{
    static byte[] Fixture(string name, [CallerFilePath] string here = "") =>
        File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(here)!, "../../fixtures/invented/models", name));

    [Fact]
    public void A_packed_chair_becomes_an_ordinary_file()
    {
        var file = new ModelFile(Fixture("chair-meshopt.glb"));
        Assert.True(file.IsPacked);
        Assert.Empty(file.DracoMeshes);
        Assert.Equal((8, 64), (file.Pieces, file.LargestPicture));
        var model = file.Read();
        Assert.Equal(file.Triangles, model.Triangles);

        var plain = new ModelFile(model.Write());
        // One part for the cloth and one for the wood.
        Assert.Equal((false, file.Triangles, 2, 64), (plain.IsPacked, plain.Triangles, plain.Pieces, plain.LargestPicture));
        // 1.08 m wide in centimetres, and the feet end 2 cm above the ground.
        var (low, high) = Bounds(model.Write());
        Assert.Equal((108, 2), (high.X - low.X, low.Y), new Near(0.1));
    }

    /// Of the parts, which every glTF has to say itself.
    static (Vector3 Low, Vector3 High) Bounds(byte[] glb)
    {
        var json = Newtonsoft.Json.Linq.JObject.Parse(System.Text.Encoding.UTF8.GetString(glb, 20, BitConverter.ToInt32(glb, 12)));
        Vector3 Of(string name, Func<Vector3, Vector3, Vector3> pick) => json["accessors"]!.Where(a => a[name] != null)
            .Select(a => new Vector3((float)a[name]![0]!, (float)a[name]![1]!, (float)a[name]![2]!)).Aggregate(pick);
        return (Of("min", Vector3.Min), Of("max", Vector3.Max));
    }

    sealed class Near(double most) : IEqualityComparer<(double, double)>, IEqualityComparer<(float, float)>
    {
        public bool Equals((double, double) a, (double, double) b) => Math.Abs(a.Item1 - b.Item1) < most && Math.Abs(a.Item2 - b.Item2) < most;
        public bool Equals((float, float) a, (float, float) b) => Math.Abs(a.Item1 - b.Item1) < most && Math.Abs(a.Item2 - b.Item2) < most;
        public int GetHashCode((double, double) _) => 0;
        public int GetHashCode((float, float) _) => 0;
    }

    [Fact]
    public void A_heavy_ball_gets_light_and_stays_a_ball()
    {
        // A picture around it, so there is a seam where it meets itself.
        const int Rings = 150, Around = 300, Most = 6000;
        var (positions, uvs, triangles) = (new List<Vector3>(), new List<Vector2>(), new List<int>());
        for (var i = 0; i <= Rings; i++)
            for (var j = 0; j <= Around; j++)
            {
                var (v, w) = (MathF.PI * i / Rings, 2 * MathF.PI * (j % Around) / Around);
                var ring = i is 0 or Rings ? 0 : MathF.Sin(v);
                positions.Add(new(ring * MathF.Cos(w), i is 0 ? 1 : i is Rings ? -1 : MathF.Cos(v), ring * MathF.Sin(w)));
                uvs.Add(new((float)j / Around, (float)i / Rings));
            }
        for (var i = 0; i < Rings; i++)
            for (var j = 0; j < Around; j++)
            {
                var (a, b) = (i * (Around + 1) + j, (i + 1) * (Around + 1) + j);
                triangles.AddRange([a, a + 1, b, a + 1, b + 1, b]);
            }
        var simple = new Simplifier([.. positions], [.. uvs], [.. triangles], new int[triangles.Count / 3]);
        simple.Run(Most);
        Assert.InRange(simple.Count, Most / 2, Most);

        var edges = new HashSet<(int, int)>();
        for (var t = 0; t < simple.Count; t++)
        {
            var c = Enumerable.Range(t * 3, 3).Select(i => simple.Corners[i]).ToArray();
            var p = c.Select(simple.PlaceOf).ToArray();
            var middle = (p[0] + p[1] + p[2]) / 3;
            Assert.InRange(middle.Length(), 0.99f, 1.001f);
            // Outside stays outside.
            Assert.True(Vector3.Dot(Vector3.Cross(p[1] - p[0], p[2] - p[0]), middle) > 0);
            for (var k = 0; k < 3; k++)
                Assert.True(edges.Add((simple.PointOf(c[k]), simple.PointOf(c[(k + 1) % 3]))));
            // The picture is where it was: up and down exactly, around it by the seam.
            foreach (var corner in c)
                Assert.Equal(MathF.Cos(MathF.PI * simple.UvOf(corner).Y), simple.PlaceOf(corner).Y, 0.001f);
            Assert.InRange(c.Max(x => simple.UvOf(x).X) - c.Min(x => simple.UvOf(x).X), 0, c.Any(x => Math.Abs(simple.PlaceOf(x).Y) > 0.99f) ? 1 : 0.3f);
        }
        // Without a hole every edge has its neighbour.
        Assert.All(edges, e => Assert.Contains((e.Item2, e.Item1), edges));
    }

    [Fact]
    public void A_damaged_model_is_refused()
    {
        var glb = Fixture("chair-meshopt.glb");
        var random = new Random(1);
        for (var i = 0; i < 400; i++)
        {
            var broken = i < 100 ? glb[..(glb.Length * i / 100)] : (byte[])glb.Clone();
            for (var k = 0; k < 5 && i >= 100; k++)
                broken[random.Next(i % 2 == 0 ? 12000 : broken.Length)] = (byte)random.Next(256);
            try
            {
                var model = new ModelFile(broken).Read();
                model.Simplify(500);
                model.Write();
            }
            catch (FormatException)
            {
            }
        }
        Assert.Throws<FormatException>(() => new ModelFile(glb[..1000]));
    }
}