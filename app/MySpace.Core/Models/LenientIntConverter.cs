using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MySpace.Core.Models;

/// <summary>
/// A count that the site may send with a fraction (mangee's latest chapter can be 200.3): the
/// whole part is kept. Strings holding a number are read too; anything else is null.
/// </summary>
public sealed class LenientIntConverter : JsonConverter<int?>
{
    public override int? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        double value;
        switch (reader.TokenType)
        {
            case JsonTokenType.Number: value = reader.GetDouble(); break;
            case JsonTokenType.String when double.TryParse(reader.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed): value = parsed; break;
            case JsonTokenType.StartObject or JsonTokenType.StartArray: reader.Skip(); return null;
            default: return null;
        }
        return double.IsFinite(value) && value >= int.MinValue && value <= int.MaxValue ? (int)Math.Floor(value) : null;
    }

    public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options)
    {
        if (value is { } v) writer.WriteNumberValue(v);
        else writer.WriteNullValue();
    }
}
