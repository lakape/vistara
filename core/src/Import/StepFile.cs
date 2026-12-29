using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Vistara.Core
{
    /// The lines of an IFC file (ISO 10303-21). A line is only read when somebody asks for it, as most of them describe screws and layers.
    sealed class StepFile
    {
        public readonly struct Link
        {
            public Link(int id) => Id = id;
            public int Id { get; }
        }

        /// A line, or a value with a type inside of one.
        public sealed class Entry
        {
            public Entry(string type, IReadOnlyList<object?> values) => (Type, Values) = (type, values);
            public string Type { get; }
            /// A Link, a double, a string, an Entry, a list of these, or null. An enumeration is a string with its points, like .LENGTHUNIT.
            public IReadOnlyList<object?> Values { get; }
        }

        /// Nested deeper is not a file somebody has drawn.
        const int Deepest = 60;

        readonly string text;
        readonly Dictionary<int, int> places = new Dictionary<int, int>();
        readonly Dictionary<int, Entry> read = new Dictionary<int, Entry>();
        readonly Dictionary<string, List<int>> types = new Dictionary<string, List<int>>();
        int at;

        public StepFile(string text)
        {
            this.text = text;
            if (!text.StartsWith("ISO-10303-21", StringComparison.Ordinal))
                throw new FormatException("Not an IFC file.");
            at = text.IndexOf("DATA;", StringComparison.Ordinal);
            if (at < 0)
                throw new FormatException("There is no data.");
            for (at += 5; at < text.Length; at++)
            {
                Skip();
                if (at >= text.Length || text[at] != '#')
                    break;
                at++;
                var id = (int)Number();
                Expect('=');
                Skip();
                places[id] = at;
                var type = Word();
                if (!types.TryGetValue(type, out var all))
                    types[type] = all = new List<int>();
                all.Add(id);
                while (at < text.Length && text[at] != ';')
                    if (text[at] == '\'')
                        PassText();
                    else
                        at++;
            }
        }

        public IReadOnlyList<int> All(string type) => types.TryGetValue(type, out var all) ? all : (IReadOnlyList<int>)Array.Empty<int>();

        public Entry this[int id]
        {
            get
            {
                if (read.TryGetValue(id, out var there))
                    return there;
                if (!places.TryGetValue(id, out at))
                    throw new FormatException($"There is no line {id}.");
                return read[id] = new Entry(Word(), List(0));
            }
        }

        object? Value(int depth)
        {
            if (depth > Deepest)
                throw new FormatException("Nested too deeply.");
            Skip();
            switch (Peek())
            {
                case '$':
                case '*':
                    at++;
                    return null;
                case '#':
                    at++;
                    return new Link((int)Number());
                case '(':
                    return List(depth + 1);
                case '\'':
                    var start = at + 1;
                    PassText();
                    return Decode(text.Substring(start, at - start - 1));
                case '.':
                    var end = text.IndexOf('.', at + 1) + 1;
                    if (end == 0)
                        throw new FormatException("An enumeration does not end.");
                    var name = text.Substring(at, end - at);
                    at = end;
                    return name;
                case '"':
                    at = text.IndexOf('"', at + 1) + 1;
                    if (at == 0)
                        throw new FormatException("A binary value does not end.");
                    return null;
                case var c when char.IsLetter(c):
                    return new Entry(Word(), List(depth + 1));
                default:
                    return Number();
            }
        }

        IReadOnlyList<object?> List(int depth)
        {
            var values = new List<object?>();
            Expect('(');
            Skip();
            while (Peek() != ')')
            {
                values.Add(Value(depth));
                Skip();
                if (Peek() == ',')
                    at++;
                else if (Peek() != ')')
                    throw new FormatException("A list does not end.");
                Skip();
            }
            at++;
            return values;
        }

        char Peek() => at < text.Length ? text[at] : throw new FormatException("The file ends too early.");

        void Expect(char wanted)
        {
            Skip();
            if (Peek() != wanted)
                throw new FormatException($"{wanted} is missing.");
            at++;
        }

        /// Spaces and comments.
        void Skip()
        {
            while (at < text.Length)
                if (char.IsWhiteSpace(text[at]))
                    at++;
                else if (text[at] == '/' && at + 1 < text.Length && text[at + 1] == '*')
                {
                    var end = text.IndexOf("*/", at + 2, StringComparison.Ordinal);
                    at = end < 0 ? text.Length : end + 2;
                }
                else
                    return;
        }

        string Word()
        {
            var start = at;
            while (at < text.Length && (char.IsLetterOrDigit(text[at]) || text[at] == '_'))
                at++;
            return text.Substring(start, at - start).ToUpperInvariant();
        }

        double Number()
        {
            var start = at;
            while (at < text.Length && (char.IsDigit(text[at]) || "+-.eE".IndexOf(text[at]) >= 0))
                at++;
            return double.TryParse(text.AsSpan(start, at - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && !double.IsInfinity(number) && !double.IsNaN(number)
                ? number : throw new FormatException("Not a number.");
        }

        /// A quote inside is written twice, which is the same as 2 texts beside each other.
        void PassText()
        {
            do
            {
                at = text.IndexOf('\'', at + 1) + 1;
                if (at == 0)
                    throw new FormatException("A text does not end.");
            }
            while (at < text.Length && text[at] == '\'');
        }

        /// Everything but plain letters is written as numbers: \X2\00FC\X0\ is a ü.
        static string Decode(string raw)
        {
            raw = raw.Replace("''", "'");
            if (raw.IndexOf('\\') < 0)
                return raw;
            var clear = new StringBuilder();
            for (var i = 0; i < raw.Length; i++)
            {
                if (raw[i] != '\\')
                    clear.Append(raw[i]);
                else if (Is("\\X2\\", 4, out var end) || Is("\\X4\\", 8, out end))
                    i = end;
                else if (string.CompareOrdinal(raw, i, "\\X\\", 0, 3) == 0 && i + 5 <= raw.Length && int.TryParse(raw.AsSpan(i + 3, 2), NumberStyles.HexNumber, null, out var code))
                {
                    clear.Append((char)code);
                    i += 4;
                }
                else if (string.CompareOrdinal(raw, i, "\\S\\", 0, 3) == 0 && i + 4 <= raw.Length)
                {
                    clear.Append((char)(raw[i + 3] + 128));
                    i += 3;
                }
                else if (i + 1 < raw.Length && raw[i + 1] == '\\')
                    clear.Append(raw[++i]);

                bool Is(string start, int digits, out int last)
                {
                    last = raw.IndexOf("\\X0\\", i, StringComparison.Ordinal) + 3;
                    if (string.CompareOrdinal(raw, i, start, 0, 4) != 0 || last < 3)
                        return false;
                    for (var n = i + 4; n + digits <= last - 3; n += digits)
                        if (int.TryParse(raw.AsSpan(n, digits), NumberStyles.HexNumber, null, out var letter) && letter < 0x110000 && (letter < 0xD800 || letter > 0xDFFF))
                            clear.Append(char.ConvertFromUtf32(letter));
                    return true;
                }
            }
            return clear.ToString();
        }
    }
}
