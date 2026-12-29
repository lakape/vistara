using System.Globalization;
using System.Text;

namespace Vistara.Photos;

/// Draws the lines of a DXF file: walls, arcs of doors and whatever is in blocks. Texts, dimensions and hatches are left out.
sealed class Dxf
{
    /// A block can hold blocks. A small file could otherwise ask for more lines than fit into any memory.
    const int MostLines = 2_000_000, Deepest = 12;

    sealed class Entity(string kind)
    {
        public string Kind => kind;
        public readonly List<(int Code, string Value)> Values = [];
        /// The corners of an old polyline follow as entities of their own.
        public readonly List<Entity> Corners = [];

        public string Text(int code) => Values.FirstOrDefault(v => v.Code == code).Value ?? "";
        public double Number(int code, double otherwise = 0) => Values.Any(v => v.Code == code) ? Parse(Text(code)) : otherwise;
        public IEnumerable<double> Numbers(int code) => Values.Where(v => v.Code == code).Select(v => Parse(v.Value));
        /// Drawn on the sheet around the plan, not in the home.
        public bool IsOnPaper => Number(67) == 1;
        /// Seen from below, so left and right are swapped.
        public bool IsMirrored => Number(230, 1) < 0;
    }

    /// Where a point of a block ends up: x' = A x + C y + E, y' = B x + D y + F.
    readonly record struct Place(double A, double B, double C, double D, double E, double F)
    {
        public (double X, double Y) At(double x, double y) => (A * x + C * y + E, B * x + D * y + F);
        public Place After(Place inner) => new(
            A * inner.A + C * inner.B, B * inner.A + D * inner.B,
            A * inner.C + C * inner.D, B * inner.C + D * inner.D,
            A * inner.E + C * inner.F + E, B * inner.E + D * inner.F + F);
    }

    readonly Dictionary<string, List<Entity>> blocks = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, (double X, double Y)> origins = new(StringComparer.OrdinalIgnoreCase);
    readonly List<(double X1, double Y1, double X2, double Y2)> lines = [];

    public static PlanPage Read(byte[] file)
    {
        try
        {
            return new Dxf().Draw(Pairs(file));
        }
        catch (Exception e) when (e is FormatException or OverflowException)
        {
            throw new Problem("plan_damaged");
        }
    }

    static double Parse(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : throw new FormatException();

    /// A line with a code, then a line with its value.
    static List<(int Code, string Value)> Pairs(byte[] file)
    {
        var rows = Encoding.Latin1.GetString(file).Split('\n');
        var pairs = new List<(int, string)>(rows.Length / 2);
        for (var i = 0; i + 1 < rows.Length; i += 2)
            pairs.Add((int.Parse(rows[i].Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture), rows[i + 1].Trim()));
        return pairs;
    }

    PlanPage Draw(List<(int Code, string Value)> pairs)
    {
        var entities = new List<Entity>();
        var (section, unit) = ("", 0);
        List<Entity>? into = null;
        Entity? now = null, polyline = null;
        for (var i = 0; i < pairs.Count; i++)
        {
            var (code, value) = pairs[i];
            if (code != 0)
            {
                now?.Values.Add((code, value));
                if (section == "HEADER" && code == 9 && value == "$INSUNITS" && i + 1 < pairs.Count)
                    unit = int.Parse(pairs[i + 1].Value, CultureInfo.InvariantCulture);
                if (now?.Kind == "SECTION" && code == 2)
                    (section, into) = (value, value == "ENTITIES" ? entities : null);
                // The name of a block comes before what is in it.
                if (now?.Kind == "BLOCK" && code == 2 && !blocks.ContainsKey(value))
                    blocks[value] = into = [];
                if (now?.Kind == "BLOCK" && code is 10 or 20 && now.Text(2) is { Length: > 0 } name)
                    origins[name] = (now.Number(10), now.Number(20));
                continue;
            }
            now = new Entity(value);
            if (value is "BLOCK" or "ENDBLK" or "SECTION" or "ENDSEC" or "EOF")
                (into, polyline) = (section == "ENTITIES" && value != "ENDSEC" ? into : null, null);
            else if (value == "VERTEX")
                polyline?.Corners.Add(now);
            else if (value == "SEQEND")
                polyline = null;
            else
            {
                into?.Add(now);
                polyline = value == "POLYLINE" ? now : null;
            }
        }
        Add(entities, new Place(1, 0, 0, 1, 0, 0), 0);
        return Draw(unit);
    }

    void Add(List<Entity> entities, Place place, int depth)
    {
        foreach (var entity in entities.Where(e => !e.IsOnPaper))
        {
            // Only lines and ellipses are not turned around by where they are seen from.
            var on = entity.IsMirrored && entity.Kind is not ("LINE" or "ELLIPSE") ? place.After(new Place(-1, 0, 0, 1, 0, 0)) : place;
            switch (entity.Kind)
            {
                case "LINE":
                    Line(on, entity.Number(10), entity.Number(20), entity.Number(11), entity.Number(21));
                    break;
                case "CIRCLE":
                    Arc(on, entity.Number(10), entity.Number(20), entity.Number(40), 0, 2 * Math.PI);
                    break;
                case "ARC":
                    var (start, end) = (entity.Number(50) * Math.PI / 180, entity.Number(51) * Math.PI / 180);
                    Arc(on, entity.Number(10), entity.Number(20), entity.Number(40), start, end > start ? end : end + 2 * Math.PI);
                    break;
                case "ELLIPSE":
                    var (x, y, by) = (entity.Number(11), entity.Number(21), entity.Number(40));
                    Arc(on.After(new Place(x, y, -y * by, x * by, entity.Number(10), entity.Number(20))), 0, 0, 1, entity.Number(41), entity.Number(42, 2 * Math.PI));
                    break;
                case "LWPOLYLINE":
                    Polyline(on, Corners(entity), ((int)entity.Number(70) & 1) != 0);
                    break;
                case "POLYLINE" when ((int)entity.Number(70) & (16 | 64)) == 0:
                    Polyline(on, entity.Corners.Select(c => (c.Number(10), c.Number(20), c.Number(42))).ToList(), ((int)entity.Number(70) & 1) != 0);
                    break;
                case "SPLINE":
                    var (xs, ys) = entity.Values.Any(v => v.Code == 11) ? (entity.Numbers(11), entity.Numbers(21)) : (entity.Numbers(10), entity.Numbers(20));
                    Polyline(on, xs.Zip(ys, (a, b) => (a, b, 0.0)).ToList(), false);
                    break;
                case "INSERT" when depth < Deepest && blocks.TryGetValue(entity.Text(2), out var inside):
                    var angle = entity.Number(50) * Math.PI / 180;
                    var (cos, sin, sx, sy) = (Math.Cos(angle), Math.Sin(angle), entity.Number(41, 1), entity.Number(42, 1));
                    var (ox, oy) = origins.GetValueOrDefault(entity.Text(2));
                    var (columns, rows) = (Math.Clamp((int)entity.Number(70, 1), 1, 1000), Math.Clamp((int)entity.Number(71, 1), 1, 1000));
                    for (var c = 0; c < columns; c++)
                        for (var r = 0; r < rows; r++)
                        {
                            var (dx, dy) = (c * entity.Number(44), r * entity.Number(45));
                            var there = new Place(cos * sx, sin * sx, -sin * sy, cos * sy, entity.Number(10) + cos * dx - sin * dy, entity.Number(20) + sin * dx + cos * dy);
                            Add(inside, on.After(there).After(new Place(1, 0, 0, 1, -ox, -oy)), depth + 1);
                        }
                    break;
            }
        }
    }

    /// The bulge belongs to the corner before it, and the codes of a corner have no fixed number.
    static List<(double X, double Y, double Bulge)> Corners(Entity entity)
    {
        var corners = new List<(double X, double Y, double Bulge)>();
        foreach (var (code, value) in entity.Values)
            if (code == 10)
                corners.Add((Parse(value), 0, 0));
            else if (code == 20 && corners.Count > 0)
                corners[^1] = corners[^1] with { Y = Parse(value) };
            else if (code == 42 && corners.Count > 0)
                corners[^1] = corners[^1] with { Bulge = Parse(value) };
        return corners;
    }

    void Polyline(Place on, List<(double X, double Y, double Bulge)> corners, bool isClosed)
    {
        for (var i = 0; i + (isClosed ? 0 : 1) < corners.Count; i++)
        {
            var (a, b) = (corners[i], corners[(i + 1) % corners.Count]);
            if (Math.Abs(a.Bulge) < 1e-6)
            {
                Line(on, a.X, a.Y, b.X, b.Y);
                continue;
            }
            // The bulge is the tangent of a quarter of the angle.
            var angle = 4 * Math.Atan(a.Bulge);
            var (dx, dy) = (b.X - a.X, b.Y - a.Y);
            var away = 1 / Math.Tan(angle / 2) / 2;
            var (x, y) = ((a.X + b.X) / 2 - dy * away, (a.Y + b.Y) / 2 + dx * away);
            var start = Math.Atan2(a.Y - y, a.X - x);
            Arc(on, x, y, Math.Sqrt((a.X - x) * (a.X - x) + (a.Y - y) * (a.Y - y)), start, start + angle);
        }
    }

    void Arc(Place on, double x, double y, double radius, double start, double end)
    {
        var steps = Math.Clamp((int)Math.Ceiling(Math.Abs(end - start) / (Math.PI / 24)), 1, 96);
        for (var i = 0; i < steps; i++)
        {
            var (a, b) = (start + (end - start) * i / steps, start + (end - start) * (i + 1) / steps);
            Line(on, x + radius * Math.Cos(a), y + radius * Math.Sin(a), x + radius * Math.Cos(b), y + radius * Math.Sin(b));
        }
    }

    void Line(Place on, double x1, double y1, double x2, double y2)
    {
        if (lines.Count >= MostLines)
            throw new Problem("plan_large");
        var (a, b) = (on.At(x1, y1), on.At(x2, y2));
        lines.Add((a.X, a.Y, b.X, b.Y));
    }

    PlanPage Draw(int unit)
    {
        if (lines.Count == 0)
            throw new Problem("plan_empty");
        var (left, right) = Range(lines.Select(l => (l.X1 + l.X2) / 2), lines.Min(l => Math.Min(l.X1, l.X2)), lines.Max(l => Math.Max(l.X1, l.X2)));
        var (low, high) = Range(lines.Select(l => (l.Y1 + l.Y2) / 2), lines.Min(l => Math.Min(l.Y1, l.Y2)), lines.Max(l => Math.Max(l.Y1, l.Y2)));
        var size = Math.Max(right - left, high - low);
        if (!(size > 0) || !double.IsFinite(size))
            throw new Problem("plan_empty");
        var margin = size * 0.03;
        (left, right, low, high) = (left - margin, right + margin, low - margin, high + margin);

        double? metres = unit switch { 1 => 0.0254, 2 => 0.3048, 4 => 0.001, 5 => 0.01, 6 => 1, 14 => 0.1, _ => null };
        // Many programs write a unit that nobody has chosen, mostly inches. They make a home 25 times as large.
        var isExact = metres is { } m && size * m is > 3 and < 120;
        var by = isExact ? metres!.Value : size > 3000 ? 0.001 : size > 100 ? 0.01 : 1;

        var scale = PlanPage.Most / Math.Max(right - left, high - low);
        var canvas = new Canvas(Math.Max(1, (int)((right - left) * scale)), Math.Max(1, (int)((high - low) * scale)));
        foreach (var (x1, y1, x2, y2) in lines)
            canvas.Line((x1 - left) * scale, (high - y1) * scale, (x2 - left) * scale, (high - y2) * scale);
        return new PlanPage(canvas.Picture, (right - left) * by, isExact, 1);
    }

    /// Without the few lines that somebody has forgotten far away from the plan.
    static (double From, double To) Range(IEnumerable<double> middles, double least, double most)
    {
        var sorted = middles.Order().ToArray();
        var (low, high) = (sorted[sorted.Length / 100], sorted[sorted.Length - 1 - sorted.Length / 100]);
        var around = (high - low) / 2;
        return around > 0 ? (Math.Max(least, low - around), Math.Min(most, high + around)) : (least, most);
    }

    /// Dark lines on white paper.
    sealed class Canvas
    {
        const double Half = 2.5;
        readonly Image picture;

        public Canvas(int width, int height)
        {
            picture = new Image(width, height, new byte[width * height * 3]);
            Array.Fill(picture.Pixels, (byte)255);
        }

        public Image Picture => picture;

        public void Line(double x1, double y1, double x2, double y2)
        {
            var (dx, dy) = (x2 - x1, y2 - y1);
            var isFlat = Math.Abs(dx) >= Math.Abs(dy);
            // Along the longer side, so that no pixel is left out.
            var (from, to, across, slope, most, wide) = isFlat ? (x1, x2, y1, dx == 0 ? 0 : dy / dx, picture.Width, picture.Height) : (y1, y2, x1, dx / dy, picture.Height, picture.Width);
            var start = from;
            var reach = Half * Math.Sqrt(1 + slope * slope);
            for (var along = Math.Max(0, (int)Math.Floor(Math.Min(from, to))); along <= Math.Min(most - 1, Math.Ceiling(Math.Max(from, to))); along++)
            {
                var middle = across + (Math.Clamp(along + 0.5, Math.Min(from, to), Math.Max(from, to)) - start) * slope;
                for (var side = Math.Max(0, (int)Math.Floor(middle - reach - 1)); side <= Math.Min(wide - 1, Math.Ceiling(middle + reach + 1)); side++)
                {
                    var ink = Math.Clamp(reach + 0.5 - Math.Abs(side + 0.5 - middle), 0, 1);
                    var at = (isFlat ? side * picture.Width + along : along * picture.Width + side) * 3;
                    var now = (byte)Math.Min(picture.Pixels[at], 255 - ink * 225);
                    (picture.Pixels[at], picture.Pixels[at + 1], picture.Pixels[at + 2]) = (now, now, now);
                }
            }
        }
    }
}
