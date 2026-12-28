using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;

/// A small software renderer to look at a room without an app. Back faces are not drawn, so walls and ceiling open towards the camera.
sealed class Picture(int width, int height)
{
    const int Fine = 2;
    readonly Vector3[] colours = Enumerable.Repeat(new Vector3(0.93f, 0.94f, 0.95f), width * height * Fine * Fine).ToArray();
    readonly float[] depths = Enumerable.Repeat(float.MaxValue, width * height * Fine * Fine).ToArray();

    /// From eye to target. A field of view of 0 is a plan: span metres across, without perspective.
    public required Vector3 Eye { get; init; }
    public required Vector3 Target { get; init; }
    public float Degrees { get; init; }
    public float Span { get; init; } = 10;

    public void Draw(Vector3 a, Vector3 b, Vector3 c, Vector3 colour)
    {
        var normal = Vector3.Normalize(Vector3.Cross(b - a, c - a));
        var forward = Vector3.Normalize(Target - Eye);
        if (float.IsNaN(normal.X) || Vector3.Dot(normal, Degrees > 0 ? a - Eye : forward) >= 0)
            return;
        var right = Vector3.Normalize(Vector3.Cross(forward, MathF.Abs(forward.Y) > 0.99f ? -Vector3.UnitZ : Vector3.UnitY));
        var up = Vector3.Cross(right, forward);
        var (w, h) = (width * Fine, height * Fine);
        Vector3 Project(Vector3 p)
        {
            var q = p - Eye;
            var z = Vector3.Dot(q, forward);
            var scale = Degrees > 0 ? w / 2 / MathF.Tan(Degrees * MathF.PI / 360) / MathF.Max(z, 0.05f) : w / Span;
            return new(w / 2f + Vector3.Dot(q, right) * scale, h / 2f - Vector3.Dot(q, up) * scale, z);
        }
        var (p, q, r) = (Project(a), Project(b), Project(c));
        if (MathF.Min(p.Z, MathF.Min(q.Z, r.Z)) < 0.05f)
            return;
        var area = (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
        if (area == 0)
            return;
        var light = 0.55f + 0.3f * MathF.Max(0, Vector3.Dot(normal, Vector3.Normalize(new(0.4f, 1, 0.3f)))) + 0.2f * MathF.Max(0, Vector3.Dot(normal, Vector3.Normalize(new(-0.8f, 0.1f, -0.5f))));
        for (var y = Math.Max(0, (int)MathF.Min(p.Y, MathF.Min(q.Y, r.Y))); y <= Math.Min(h - 1, (int)MathF.Max(p.Y, MathF.Max(q.Y, r.Y))); y++)
            for (var x = Math.Max(0, (int)MathF.Min(p.X, MathF.Min(q.X, r.X))); x <= Math.Min(w - 1, (int)MathF.Max(p.X, MathF.Max(q.X, r.X))); x++)
            {
                var (sx, sy) = (x + 0.5f, y + 0.5f);
                var u = ((q.X - sx) * (r.Y - sy) - (q.Y - sy) * (r.X - sx)) / area;
                var v = ((r.X - sx) * (p.Y - sy) - (r.Y - sy) * (p.X - sx)) / area;
                if (u < 0 || v < 0 || u + v > 1)
                    continue;
                var z = Degrees > 0 ? 1 / (u / p.Z + v / q.Z + (1 - u - v) / r.Z) : u * p.Z + v * q.Z + (1 - u - v) * r.Z;
                if (z < depths[y * w + x])
                    (depths[y * w + x], colours[y * w + x]) = (z, colour * light);
            }
    }

    public void Save(string file)
    {
        var rows = new byte[height * (1 + width * 3)];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var sum = Vector3.Zero;
                for (var i = 0; i < Fine * Fine; i++)
                    sum += colours[(y * Fine + i / Fine) * width * Fine + x * Fine + i % Fine];
                var c = Vector3.Clamp(sum / (Fine * Fine), Vector3.Zero, Vector3.One) * 255;
                var at = y * (1 + width * 3) + 1 + x * 3;
                (rows[at], rows[at + 1], rows[at + 2]) = ((byte)c.X, (byte)c.Y, (byte)c.Z);
            }
        File.WriteAllBytes(file, Png(width, height, rows));
    }

    /// Rows of RGB, each after a zero byte.
    public static byte[] Png(int width, int height, byte[] rows)
    {
        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, width);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), height);
        (head[8], head[9]) = (8, 2);
        Chunk("IHDR", head);
        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.Optimal, true))
            zip.Write(rows);
        Chunk("IDAT", packed.ToArray());
        Chunk("IEND", []);
        return png.ToArray();

        void Chunk(string type, byte[] data)
        {
            byte[] body = [.. System.Text.Encoding.ASCII.GetBytes(type), .. data];
            var number = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
            png.Write(number);
            png.Write(body);
            var crc = uint.MaxValue;
            foreach (var b in body)
            {
                crc ^= b;
                for (var k = 0; k < 8; k++)
                    crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
            }
            BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
            png.Write(number);
        }
    }
}
