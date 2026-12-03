using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TeklaMcp.Core.Protocol
{
    /// <summary>Single JSON configuration shared by bridge, server and tests (snake_case, enums as strings).</summary>
    public static class Json
    {
        public static readonly JsonSerializerOptions Options = Create(indented: false);

        public static JsonSerializerOptions Create(bool indented)
        {
            var o = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                DictionaryKeyPolicy = null,
                PropertyNameCaseInsensitive = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                WriteIndented = indented,
                // Keep Turkish/Polish characters readable in output (no \u escaping); still valid JSON.
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            };
            o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
            o.Converters.Add(new ShortDoubleConverter());
            return o;
        }

        public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

        public static JsonElement ToElement<T>(T value) => JsonSerializer.SerializeToElement(value, Options);

        /// <summary>Deserialises bridge parameters; a missing/null element yields a default instance.</summary>
        public static T Deserialize<T>(JsonElement? element) where T : new()
        {
            if (element == null || element.Value.ValueKind == JsonValueKind.Undefined || element.Value.ValueKind == JsonValueKind.Null)
            {
                return new T();
            }

            try
            {
                return element.Value.Deserialize<T>(Options) ?? new T();
            }
            catch (JsonException ex)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "Invalid parameters: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// Writes doubles in round-trip form ("R": e.g. -25200.01 instead of -25200.009999999998 on .NET Framework) and
    /// NaN/Infinity as null, which plain JSON cannot represent.
    /// </summary>
    public sealed class ShortDoubleConverter : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, System.Type typeToConvert, JsonSerializerOptions options) => reader.GetDouble();

        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                writer.WriteNullValue();
                return;
            }

            writer.WriteRawValue(value.ToString("R", System.Globalization.CultureInfo.InvariantCulture), skipInputValidation: false);
        }
    }
}
