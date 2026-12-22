using System.Text.Json;
using System.Text.Json.Serialization;

namespace MonCore.Monitoring;

/// <summary>Rejects an oversized archive array before materializing its remaining elements.</summary>
internal sealed class BoundedArrayJsonConverter<T>(int maximum) : JsonConverter<T[]>
{
    public override T[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException();
        var values = new List<T>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (values.Count >= maximum) throw new JsonException("Archive array exceeds its item limit.");
            values.Add(JsonSerializer.Deserialize<T>(ref reader, options)!);
        }
        if (reader.TokenType != JsonTokenType.EndArray) throw new JsonException();
        return values.ToArray();
    }

    public override void Write(Utf8JsonWriter writer, T[] value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var item in value) JsonSerializer.Serialize(writer, item, options);
        writer.WriteEndArray();
    }
}

internal sealed class BoundedListJsonConverter<T>(int maximum) : JsonConverter<IReadOnlyList<T>>
{
    public override IReadOnlyList<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException();
        var values = new List<T>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (values.Count >= maximum) throw new JsonException("Archive list exceeds its item limit.");
            values.Add(JsonSerializer.Deserialize<T>(ref reader, options)!);
        }
        if (reader.TokenType != JsonTokenType.EndArray) throw new JsonException();
        return values;
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<T> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var item in value) JsonSerializer.Serialize(writer, item, options);
        writer.WriteEndArray();
    }
}
