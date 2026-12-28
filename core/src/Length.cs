using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Vistara.Core
{
    public enum Units { Metric, Imperial }

    /// Lengths as people read and type them. Everything else in the app is metres.
    public static class Length
    {
        const double Inch = 0.0254;
        const double Foot = 12 * Inch;
        const double Mile = 5280 * Foot;

        // "1 3/8", "3/8", "1.5" and "1,5", then a unit or none.
        static readonly Regex Piece = new Regex(
            @"\G\s*(?:(?:(?<whole>\d+)\s+)?(?<top>\d+)/(?<bottom>\d+)|(?<number>\d+(?:[.,]\d+)?|[.,]\d+))\s*(?<unit>km|cm|mm|mi|ft|in|m|'|′|""|″)?\s*",
            RegexOptions.IgnoreCase);

        public static string Show(double metres, Units units, CultureInfo culture)
        {
            var sign = metres < 0 ? "-" : "";
            var length = Math.Abs(metres);
            return sign + (units == Units.Metric ? Metric(length, culture) : Imperial(length, culture));
        }

        static string Metric(double m, CultureInfo culture)
        {
            if (Math.Round(m * 100, 1) < 100)
                return (m * 100).ToString("0.#", culture) + " cm";
            return m < 1000 ? m.ToString("0.###", culture) + " m" : (m / 1000).ToString("0.##", culture) + " km";
        }

        static string Imperial(double m, CultureInfo culture)
        {
            if (m >= Mile)
                return (m / Mile).ToString("0.##", culture) + " mi";
            var eighths = (long)Math.Round(m / Inch * 8, MidpointRounding.AwayFromZero);
            var feet = eighths / 96;
            var inches = eighths % 96 / 8;
            var rest = eighths % 8;
            var fraction = rest == 0 ? "" : rest % 4 == 0 ? "1/2" : rest % 2 == 0 ? $"{rest / 2}/4" : $"{rest}/8";
            var inch = string.Join(" ", new[] { inches == 0 && fraction != "" ? "" : inches.ToString(culture), fraction }.Where(s => s != ""));
            if (feet == 0)
                return inch + " in";
            return eighths % 96 == 0 ? $"{feet.ToString(culture)} ft" : $"{feet.ToString(culture)} ft {inch} in";
        }

        /// Accepts every unit in both systems. A number alone is centimetres or inches, as on a product page.
        public static bool TryRead(string text, Units units, out double metres)
        {
            metres = 0;
            var at = 0;
            var last = double.PositiveInfinity;
            while (at < text.Length)
            {
                var piece = Piece.Match(text, at);
                if (!piece.Success)
                    return false;
                var unit = Unit(piece.Groups["unit"].Value.ToLowerInvariant(), units);
                // "4 ft 1 in" goes from large to small. Anything else is a typing error.
                if (unit >= last)
                    return false;
                last = unit;
                metres += Number(piece) * unit;
                at = piece.Index + piece.Length;
            }
            return metres > 0 && !double.IsInfinity(metres);
        }

        static double Unit(string unit, Units units) => unit switch
        {
            "km" => 1000,
            "m" => 1,
            "cm" => 0.01,
            "mm" => 0.001,
            "mi" => Mile,
            "ft" => Foot,
            "'" => Foot,
            "′" => Foot,
            "" => units == Units.Metric ? 0.01 : Inch,
            _ => Inch,
        };

        static double Number(Match piece)
        {
            double Read(string group) => piece.Groups[group].Success
                ? double.Parse(piece.Groups[group].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)
                : 0;
            return piece.Groups["number"].Success ? Read("number") : Read("whole") + Read("top") / Read("bottom");
        }
    }
}
