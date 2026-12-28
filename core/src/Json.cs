using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;

namespace Vistara.Core
{
    public static class Json
    {
        static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
            Converters = { new StringEnumConverter(new CamelCaseNamingStrategy(), false), new VectorConverter() },
            Culture = CultureInfo.InvariantCulture,
            // A date stays the text it is. Otherwise it moves with the time zone of the device.
            DateParseHandling = DateParseHandling.None,
            Formatting = Formatting.Indented,
            MaxDepth = 32,
            MissingMemberHandling = MissingMemberHandling.Error,
            NullValueHandling = NullValueHandling.Ignore,
            ObjectCreationHandling = ObjectCreationHandling.Replace,
        };

        public static string Write(object value) =>
            JsonConvert.SerializeObject(value, Settings).Replace("\r\n", "\n") + "\n";

        public static T Read<T>(string json) where T : class
        {
            try
            {
                return JsonConvert.DeserializeObject<T>(json, Settings) ?? throw new FormatException("The file is empty.");
            }
            catch (JsonException e)
            {
                throw new FormatException(e.Message, e);
            }
        }
    }

    /// Vectors are short arrays: [x, y, z].
    sealed class VectorConverter : JsonConverter
    {
        static readonly Dictionary<Type, int> Lengths = new Dictionary<Type, int>
        {
            [typeof(Vec2)] = 2,
            [typeof(Vec3)] = 3,
            [typeof(Rotation)] = 4,
        };

        static Type Plain(Type type) => Nullable.GetUnderlyingType(type) ?? type;

        public override bool CanConvert(Type type) => Lengths.ContainsKey(Plain(type));

        public override object? ReadJson(JsonReader reader, Type type, object? existing, JsonSerializer serializer)
        {
            if (reader.TokenType == JsonToken.Null && Nullable.GetUnderlyingType(type) != null)
                return null;
            var n = serializer.Deserialize<double[]>(reader);
            type = Plain(type);
            if (n == null || n.Length != Lengths[type])
                throw new JsonSerializationException($"Expected {Lengths[type]} numbers at {reader.Path}.");
            if (type == typeof(Vec2))
                return new Vec2(n[0], n[1]);
            if (type == typeof(Vec3))
                return new Vec3(n[0], n[1], n[2]);
            return new Rotation(n[0], n[1], n[2], n[3]);
        }

        public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
        {
            var numbers = value switch
            {
                Vec2 v => new[] { v.X, v.Y },
                Vec3 v => new[] { v.X, v.Y, v.Z },
                Rotation r => new[] { r.X, r.Y, r.Z, r.W },
                _ => throw new JsonSerializationException("Not a vector."),
            };
            writer.WriteRawValue("[" + string.Join(", ", numbers.Select(n => n.ToString("R", CultureInfo.InvariantCulture))) + "]");
        }
    }
}
