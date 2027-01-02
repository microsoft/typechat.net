// Copyright (c) Microsoft. All rights reserved.

using System.Text.Json.Serialization.Metadata;

namespace Microsoft.TypeChat;

/// <summary>
/// A Json Validator that uses the .NET Json Serializer to validate that the given json
/// conforms to the target schema
/// </summary>
public class JsonSerializerTypeValidator
{
    /// <summary>
    /// Create default serialization options used by the validator
    /// </summary>
    /// <returns></returns>
    public static JsonSerializerOptions DefaultOptions()
    {
        var options = new JsonSerializerOptions
        {
            IncludeFields = true,
            IgnoreReadOnlyFields = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private static readonly JsonSerializerOptions s_defaultOptions = DefaultOptions();
    private readonly JsonSerializerOptions _options;
    private readonly Lazy<JsonSerializerOptions> _validationOptions;

    /// <summary>
    /// Create a new type validator
    /// </summary>
    /// <param name="options">options to use during serialization</param>
    public JsonSerializerTypeValidator(JsonSerializerOptions? options = null)
    {
        options ??= s_defaultOptions;
        _options = options;
        _validationOptions = new Lazy<JsonSerializerOptions>(CreateValidationOptions);
    }

    public JsonSerializerOptions Options => _options;

    /// <summary>
    /// Validate the given json using the supplied type schema. If successful, returns a
    /// deserialized object
    /// </summary>
    /// <param name="schema">validation schema</param>
    /// <param name="json">json to validate</param>
    /// <returns>If success, a result containing a deserialized object. Else an diagnostic message</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "The validator reports custom converter failures as failed results.")]
    public Result<object?> Validate(TypeSchema schema, string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, schema.Type, _validationOptions.Value);
        }
        catch (JsonException jex)
        {
            return CreateError(json, ToErrorString(json, jex));
        }
        catch (Exception ex)
        {
            return CreateError(json, ex.Message);
        }
    }

    private JsonSerializerOptions CreateValidationOptions()
    {
        // Options can be customized until the first validation. Append our converters last,
        // without changing the caller's converters or the options used by Json.Parse.
        _options.MakeReadOnly(populateMissingResolver: true);
        var options = WithFiniteNumbers(_options);
        options.TypeInfoResolver = options.TypeInfoResolver.WithAddedModifier(ApplyNumberHandling);
        return options;
    }

    private static JsonSerializerOptions WithFiniteNumbers(JsonSerializerOptions source)
    {
        var options = new JsonSerializerOptions(source);
        options.Converters.Add(new FiniteNumberConverter<double>(JsonMetadataServices.DoubleConverter, double.IsInfinity, source));
        options.Converters.Add(new FiniteNumberConverter<float>(JsonMetadataServices.SingleConverter, float.IsInfinity, source));
        return options;
    }

    private void ApplyNumberHandling(JsonTypeInfo type)
    {
        // System.Text.Json does not pass [JsonNumberHandling] to custom converters.
        // Scope the attribute to the affected number or collection, not its siblings.
        foreach (JsonPropertyInfo property in type.Properties)
        {
            if (property.CustomConverter is not null ||
                (property.NumberHandling ?? type.NumberHandling) is not JsonNumberHandling handling)
            {
                continue;
            }

            Type target = property.PropertyType;
            if (typeof(System.Collections.IEnumerable).IsAssignableFrom(target))
            {
                target = type.Options.GetTypeInfo(target).ElementType ?? target;
            }
            Type numberType = Nullable.GetUnderlyingType(target) ?? target;
            if ((numberType == typeof(double) && type.Options.GetConverter(numberType) is FiniteNumberConverter<double>) ||
                (numberType == typeof(float) && type.Options.GetConverter(numberType) is FiniteNumberConverter<float>))
            {
                var scoped = new JsonSerializerOptions(_options) { NumberHandling = handling };
                property.CustomConverter = new NumberHandlingConverter(property.PropertyType, WithFiniteNumbers(scoped));
                property.NumberHandling = null;
            }
        }
    }

    private sealed class NumberHandlingConverter(Type propertyType, JsonSerializerOptions scoped) : JsonConverter<object>
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert == propertyType;

        public override object Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            JsonSerializer.Deserialize(ref reader, propertyType, scoped);

        public override void Write(Utf8JsonWriter writer, object value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value, propertyType, scoped);
    }

    private sealed class FiniteNumberConverter<T>(
        JsonConverter<T> inner, Func<T, bool> isInfinity, JsonSerializerOptions numberOptions) : JsonConverter<T> where T : struct
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && numberOptions.NumberHandling != JsonNumberHandling.Strict)
            {
                return JsonSerializer.Deserialize<T>(ref reader, numberOptions);
            }
            T value = inner.Read(ref reader, typeToConvert, options);
            if (isInfinity(value))
            {
                throw new JsonException($"JSON number must be finite for {typeof(T).Name}.");
            }
            return value;
        }

        public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            inner.ReadAsPropertyName(ref reader, typeToConvert, options);

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            inner.Write(writer, value, options);

        public override void WriteAsPropertyName(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            inner.WriteAsPropertyName(writer, value, options);
    }

    private Result<object?> CreateError(string json, string message)
    {
        return Result<object?>.Error(message).WithFailure(FailureInfo.FromJson(json, _options));
    }

    private string ToErrorString(string json, JsonException error)
    {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("### JSON ERROR:");
        sb.AppendLineNotEmpty(error.Message);
        if (error.Path is not null)
        {
            sb.Append("Property with error: ");
            sb.AppendLine(ParsePath(error.Path));
        }
        if (error.LineNumber is not null)
        {
            sb.AppendLine("### Errors here:");
            json.ExtractLine((long)error.LineNumber, sb);
        }
        return sb.ToString();
    }

    private string ParsePath(string path)
    {
        const string pathPrefix = "$.";
        int iPrefix = path.IndexOf(pathPrefix);
        if (iPrefix >= 0)
        {
            return path.Substring(iPrefix + pathPrefix.Length);
        }
        return path;
    }
}

/// <summary>
/// A Json Validator that uses the .NET Json Serializer to validate that the given json
/// conforms to the type T
/// </summary>
public class JsonSerializerTypeValidator<T> : IJsonTypeValidator<T>
{
    private readonly TypeSchema _schema;
    private readonly JsonSerializerTypeValidator _validator;

    /// <summary>
    /// Create a new validator
    /// </summary>
    /// <param name="schema">schema for T</param>
    /// <param name="options">serialization options</param>
    public JsonSerializerTypeValidator(SchemaText schema, JsonSerializerOptions? options = null)
        : this(new TypeSchema(typeof(T), schema), options)
    {
    }

    /// <summary>
    /// Create a new validator
    /// </summary>
    /// <param name="schema">schema for T</param>
    /// <param name="options">serialization options</param>
    /// <exception cref="ArgumentNullException"></exception>
    public JsonSerializerTypeValidator(TypeSchema schema, JsonSerializerOptions? options = null)
    {
        ArgumentVerify.ThrowIfNull(schema, nameof(schema));
        _schema = schema;
        _validator = new JsonSerializerTypeValidator(options ?? JsonSerializerTypeValidator.DefaultOptions());
    }

    /// <summary>
    /// Schema for T
    /// </summary>
    public TypeSchema Schema => _schema;

    /// <summary>
    /// Serialization options
    /// </summary>
    public JsonSerializerOptions Options => _validator.Options;

    /// <summary>
    /// Validate the given json, returning a validation result containing a deserialized
    /// value of type T
    /// </summary>
    /// <param name="json">json to validate</param>
    /// <returns>If success, a result containing value of type T. Else an diagnostic message</returns>
    public Result<T> Validate(string json)
    {
        Result<object?> result = _validator.Validate(_schema, json);
        return new Result<T>(result);
    }
}
