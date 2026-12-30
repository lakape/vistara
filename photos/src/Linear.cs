using System.Numerics;

namespace Vistara.Photos;

/// Turns, scales and moves: place = Turn * p * Scale + Move.
readonly record struct Similarity(float Scale, Quaternion Turn, Vector3 Move)
{
    public static readonly Similarity None = new(1, Quaternion.Identity, Vector3.Zero);

    public Vector3 Apply(Vector3 p) => Vector3.Transform(p, Turn) * Scale + Move;

    /// The best one from the first points to the second (Horn 1987). A few wrong pairs do no harm: the worst are left out step by step.
    public static Similarity? Fit(IReadOnlyList<(Vector3 From, Vector3 To)> pairs)
    {
        var used = pairs;
        for (var round = 0; ; round++)
        {
            if (used.Count < 3)
                return null;
            var (from, to) = (Mean(used.Select(p => p.From)), Mean(used.Select(p => p.To)));
            var s = new double[3, 3];
            double before = 0, after = 0;
            foreach (var (a, b) in used)
            {
                var (p, q) = (a - from, b - to);
                for (var i = 0; i < 3; i++)
                    for (var k = 0; k < 3; k++)
                        s[i, k] += p[i] * (double)q[k];
                (before, after) = (before + p.LengthSquared(), after + q.LengthSquared());
            }
            if (before <= 0 || after <= 0)
                return null;
            var (values, vectors) = Linear.Eigen(new[,]
            {
                { s[0, 0] + s[1, 1] + s[2, 2], s[1, 2] - s[2, 1], s[2, 0] - s[0, 2], s[0, 1] - s[1, 0] },
                { s[1, 2] - s[2, 1], s[0, 0] - s[1, 1] - s[2, 2], s[0, 1] + s[1, 0], s[2, 0] + s[0, 2] },
                { s[2, 0] - s[0, 2], s[0, 1] + s[1, 0], s[1, 1] - s[0, 0] - s[2, 2], s[1, 2] + s[2, 1] },
                { s[0, 1] - s[1, 0], s[2, 0] + s[0, 2], s[1, 2] + s[2, 1], s[2, 2] - s[0, 0] - s[1, 1] },
            });
            var best = Array.IndexOf(values, values.Max());
            var turn = Quaternion.Normalize(new((float)vectors[1, best], (float)vectors[2, best], (float)vectors[3, best], (float)vectors[0, best]));
            var scale = (float)Math.Sqrt(after / before);
            var found = new Similarity(scale, turn, to - Vector3.Transform(from, turn) * scale);
            if (round == 4)
                return found;
            float Off((Vector3 From, Vector3 To) p) => Vector3.Distance(found.Apply(p.From), p.To);
            var limit = pairs.Select(Off).Order().ElementAt(pairs.Count / 2) * 3;
            used = [.. pairs.Where(p => Off(p) <= limit)];
        }
    }

    static Vector3 Mean(IEnumerable<Vector3> points)
    {
        var (sum, count) = (Vector3.Zero, 0);
        foreach (var p in points)
            (sum, count) = (sum + p, count + 1);
        return sum / Math.Max(1, count);
    }
}

static class Linear
{
    /// Eigenvalues and eigenvectors (as columns) of a symmetric matrix, by Jacobi rotations.
    public static (double[] Values, double[,] Vectors) Eigen(double[,] matrix)
    {
        var n = matrix.GetLength(0);
        var a = (double[,])matrix.Clone();
        var v = new double[n, n];
        for (var i = 0; i < n; i++)
            v[i, i] = 1;
        for (var sweep = 0; sweep < 50; sweep++)
            for (var p = 0; p < n; p++)
                for (var q = p + 1; q < n; q++)
                {
                    if (Math.Abs(a[p, q]) < 1e-300)
                        continue;
                    var theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                    var t = (theta >= 0 ? 1 : -1) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    var (c, s) = (1 / Math.Sqrt(t * t + 1), t / Math.Sqrt(t * t + 1));
                    for (var k = 0; k < n; k++)
                        (a[k, p], a[k, q]) = (c * a[k, p] - s * a[k, q], s * a[k, p] + c * a[k, q]);
                    for (var k = 0; k < n; k++)
                        (a[p, k], a[q, k]) = (c * a[p, k] - s * a[q, k], s * a[p, k] + c * a[q, k]);
                    for (var k = 0; k < n; k++)
                        (v[k, p], v[k, q]) = (c * v[k, p] - s * v[k, q], s * v[k, p] + c * v[k, q]);
                }
        return ([.. Enumerable.Range(0, n).Select(i => a[i, i])], v);
    }

    /// For a symmetric matrix that is positive (Cholesky). The matrix is used up.
    public static double[] Solve(double[,] a, double[] b)
    {
        var n = b.Length;
        for (var k = 0; k < n; k++)
        {
            var pivot = a[k, k] = Math.Sqrt(Math.Max(a[k, k], 1e-12));
            for (var i = k + 1; i < n; i++)
                a[i, k] /= pivot;
            Parallel.For(k + 1, n, j =>
            {
                var by = a[j, k];
                if (by != 0)
                    for (var i = j; i < n; i++)
                        a[i, j] -= a[i, k] * by;
            });
        }
        var x = (double[])b.Clone();
        for (var i = 0; i < n; i++)
        {
            for (var k = 0; k < i; k++)
                x[i] -= a[i, k] * x[k];
            x[i] /= a[i, i];
        }
        for (var i = n - 1; i >= 0; i--)
        {
            for (var k = i + 1; k < n; k++)
                x[i] -= a[k, i] * x[k];
            x[i] /= a[i, i];
        }
        return x;
    }

    /// The turn that brings one direction onto another the short way.
    public static Quaternion Between(Vector3 from, Vector3 to)
    {
        var dot = Vector3.Dot(from, to);
        if (dot < -0.9999f)
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(from, MathF.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY)), MathF.PI);
        return Quaternion.Normalize(new Quaternion(Vector3.Cross(from, to), 1 + dot));
    }

    public static float Median(IEnumerable<float> numbers)
    {
        var sorted = numbers.Order().ToArray();
        return sorted.Length == 0 ? float.NaN : sorted[sorted.Length / 2];
    }
}
