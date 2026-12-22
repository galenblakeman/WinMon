using System.Text.Json;
using System.Text.Json.Serialization;

namespace MonCore.Monitoring;

/// <summary>Rejects an oversized archive array before materializing its remaining elements.</summary>
internal sealed class BoundedArrayJsonConverter<T>(int maximum) : JsonConverter<T[]>
{
    public override T[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        ReadList(ref reader, maximum, options, "array").ToArray();

    internal static List<T> ReadList(ref Utf8JsonReader reader, int maximum, JsonSerializerOptions options,
        string kind)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException();
        var values = new List<T>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (values.Count >= maximum) throw new JsonException($"Archive {kind} exceeds its item limit.");
            values.Add(JsonSerializer.Deserialize<T>(ref reader, options)!);
        }
        if (reader.TokenType != JsonTokenType.EndArray) throw new JsonException();
        return values;
    }

    public override void Write(Utf8JsonWriter writer, T[] value, JsonSerializerOptions options) =>
        throw new NotSupportedException();
}

internal sealed class BoundedListJsonConverter<T>(int maximum) : JsonConverter<IReadOnlyList<T>>
{
    public override IReadOnlyList<T> Read(ref Utf8JsonReader reader, Type typeToConvert,
        JsonSerializerOptions options) => BoundedArrayJsonConverter<T>.ReadList(ref reader, maximum, options, "list");

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<T> value, JsonSerializerOptions options) =>
        throw new NotSupportedException();
}
