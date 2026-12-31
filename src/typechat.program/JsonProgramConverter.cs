// Copyright (c) Microsoft. All rights reserved.

namespace Microsoft.TypeChat;

/// <summary>
/// Internal: used to Deserialize json programs
/// </summary>
internal class JsonProgramConvertor : JsonConverter<Program>
{
    internal static readonly JsonSerializerOptions Options = JsonSerializerTypeValidator.DefaultOptions();
    internal static readonly JsonSerializerOptions ArgumentOptions = CreateArgumentOptions();

    private static JsonSerializerOptions CreateArgumentOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerOptions.Default)
        {
            IncludeFields = true,
            Converters = { new ProgramBytesConverter() }
        };
        options.MakeReadOnly();
        return options;
    }

    // Program schemas describe bytes as number[]. Accept the serializer's existing
    // base64 representation too, including in nested collections and properties.
    private sealed class ProgramBytesConverter : JsonConverter<byte[]>
    {
        public override byte[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.StartArray
                ? JsonSerializer.Deserialize<List<byte>>(ref reader, options).ToArray()
                : JsonSerializer.Deserialize<byte[]>(ref reader);

        public override void Write(Utf8JsonWriter writer, byte[] value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (byte item in value)
            {
                writer.WriteNumberValue(item);
            }
            writer.WriteEndArray();
        }
    }

    private static readonly ProgramParser s_defaultParser = new ProgramParser();

    public override Program? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        JsonDocument doc = JsonDocument.ParseValue(ref reader);
        return s_defaultParser.Parse(doc);
    }

    public override void Write(Utf8JsonWriter writer, Program value, JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(writer, value.Source);
    }
}
