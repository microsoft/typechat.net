// Copyright (c) Microsoft. All rights reserved.

using System.Text.Json.Serialization.Metadata;

namespace Microsoft.TypeChat;

internal enum ArgumentBinding { Direct, Json, Collection }

internal static class Extensions
{
    internal static bool IsAsync(this ParameterInfo returnType)
    {
        return (typeof(Task)).IsAssignableFrom(returnType.ParameterType);
    }

    internal static ArgumentBinding BindingFor(this Type type, Expression expression, out Type? element)
    {
        element = null;
        if (expression is ValueExpr { ValueType: JsonValueKind.Number } && type.IsObject())
        {
            return ArgumentBinding.Json;
        }
        if (expression is ArrayExpr && type.IsAssignableFrom(typeof(object[])))
        {
            // Preserve numeric tokens without serializing calls, references or nested object literals.
            element = typeof(object);
            return ArgumentBinding.Collection;
        }
        if (expression is FunctionCall or ResultReference ||
            (type.IsAssignableFrom(expression.Type) && !type.IsNullableValueType()))
        {
            return ArgumentBinding.Direct;
        }
        // JSON round trips would erase the identity and runtime type of CLR
        // results. Results embedded in object literals still belong to JSON.
        if (expression is ArrayExpr array && !type.IsJsonDom() && type.IsArrayLike(out element) &&
            array.Value.Any(ContainsResult))
        {
            return ArgumentBinding.Collection;
        }
        return ArgumentBinding.Json;
    }

    private static bool ContainsResult(Expression expression) =>
        expression is FunctionCall or ResultReference || expression is ArrayExpr array && array.Value.Any(ContainsResult);

    // A compatible CLR signature alone cannot rule out a null result.
    internal static bool NeedsBinding(this Type target, Expression argument, Type source) =>
        !target.IsAssignableFrom(source) ||
        (argument is ObjectExpr && !target.IsFreeFormJson()) ||
        ((!target.IsValueType || target.IsNullableValueType()) && argument is FunctionCall or ResultReference or ArrayExpr);

    internal static bool CanBindResult(this Type target, Type source, bool collectionItem = false)
    {
        if (source == typeof(void))
        {
            return false;
        }
        if (target.IsAssignableFrom(source))
        {
            return true;
        }
        if (typeof(JsonNode).IsAssignableFrom(source) ||
            (collectionItem && (target.GetNullableValueType() ?? target).IsJsonDom()))
        {
            return target.CanBindJsonFrom(source);
        }
        return target.CanWidenFrom(source);
    }

    [Flags]
    private enum JsonShape
    {
        None = 0, Object = 1, Array = 2, String = 4, Number = 8, Boolean = 16,
        Scalar = String | Number | Boolean, Any = Scalar | Object | Array
    }

    // ArraySegment<T> has a default factory but its ICollection<T>.Add always fails.
    internal static bool IsArraySegment(this Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ArraySegment<>);

    internal static bool CanConstruct(this JsonTypeInfo contract)
    {
        if (contract.CreateObject is not null || contract.ConstructorAttributeProvider is not null)
        {
            return !contract.Type.IsArraySegment();
        }
        if (contract.Kind is not (JsonTypeInfoKind.Enumerable or JsonTypeInfoKind.Dictionary))
        {
            return false;
        }

        // These built-in converters materialize a different collection or use
        // a range factory instead of exposing a parameterless CreateObject.
        var type = contract.Type;
        if (type.IsArray)
        {
            return type.GetArrayRank() == 1;
        }
        if (type.IsInterface)
        {
            if (type.IsDictionary(out var key, out var value) &&
                type.IsAssignableFrom(typeof(Dictionary<,>).MakeGenericType(key, value)))
            {
                return true;
            }
            if (type.IsArrayLike(out var element) && type.IsAssignableFrom(typeof(List<>).MakeGenericType(element)))
            {
                return true;
            }
        }
        return type.IsImmutableCollection();
    }

    // Compare only known wire shapes. Runtime values and application converters
    // can supply information that isn't available before dispatch.
    internal static bool CanBindJsonFrom(this Type target, Type source,
        JsonNumberHandling? handling = null, bool populate = false) =>
        source != typeof(void) &&
        (Shape(source, reading: false) & Shape(target, reading: true, handling, populate)) != JsonShape.None;

    private static JsonShape Shape(Type type, bool reading, JsonNumberHandling? handling = null, bool populate = false)
    {
        type = type.GetNullableValueType() ?? type;
        if (type.IsFreeFormJson())
        {
            if (type == typeof(JsonObject))
            {
                return JsonShape.Object;
            }
            if (type == typeof(JsonArray))
            {
                return JsonShape.Array;
            }
            if (typeof(JsonValue).IsAssignableFrom(type))
            {
                // JsonValue.Create<T> can wrap an object or array. Only JSON
                // deserialized into a JsonValue is restricted to scalars.
                return reading ? JsonShape.Scalar : JsonShape.Any;
            }
            return JsonShape.Any;
        }
        if (type == typeof(byte[]))
        {
            return reading ? JsonShape.Array | JsonShape.String : JsonShape.Array;
        }
        var contract = Api.ArgumentOptions.GetTypeInfo(type);
        switch (contract.Kind)
        {
            case JsonTypeInfoKind.Object:
                if (contract.PolymorphismOptions is null)
                {
                    if (reading && !populate && !contract.CanConstruct())
                    {
                        return JsonShape.None;
                    }
                    if (!reading && type.IsInterface)
                    {
                        return JsonShape.Any;
                    }
                }
                return JsonShape.Object;
            case JsonTypeInfoKind.Dictionary:
            case JsonTypeInfoKind.Enumerable:
                if (reading && !populate && !contract.CanConstruct())
                {
                    return JsonShape.None;
                }
                return contract.Kind == JsonTypeInfoKind.Dictionary ? JsonShape.Object : JsonShape.Array;
        }
        if (contract.Converter.GetType().Assembly != typeof(JsonSerializer).Assembly ||
            type.IsDefined(typeof(JsonConverterAttribute), inherit: false))
        {
            return JsonShape.Any;
        }
        if (type.IsJsonStringScalar())
        {
            return JsonShape.String;
        }
        if (type.IsBoolean())
        {
            return JsonShape.Boolean;
        }
        if (type.IsNumber())
        {
            var stringFlags = JsonNumberHandling.AllowReadingFromString;
            if (type == typeof(double) || type == typeof(float))
            {
                stringFlags |= JsonNumberHandling.AllowNamedFloatingPointLiterals;
            }
            if (reading && !type.IsEnum && (handling.GetValueOrDefault() & stringFlags) != 0)
            {
                return JsonShape.Number | JsonShape.String;
            }
            return JsonShape.Number;
        }
        return JsonShape.Any;
    }

    internal static bool CanWidenFrom(this Type target, Type source)
    {
        if (target.GetNullableValueType() is { } underlying)
        {
            target = underlying;
            source = source.GetNullableValueType() ?? source;
        }
        if (!source.IsNumber() || source.IsEnum || target.IsEnum)
        {
            return false;
        }

        // C# implicit conversions between the CLR types projected as number.
        var to = Type.GetTypeCode(target);
        return Type.GetTypeCode(source) switch
        {
            TypeCode.Decimal or TypeCode.Double => false,
            TypeCode.Single => to == TypeCode.Double,
            _ when to is TypeCode.Single or TypeCode.Double or TypeCode.Decimal => true,
            TypeCode.SByte => to is TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64,
            TypeCode.Byte => to is TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32
                or TypeCode.Int64 or TypeCode.UInt64,
            TypeCode.Int16 => to is TypeCode.Int32 or TypeCode.Int64,
            TypeCode.UInt16 => to is TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64,
            TypeCode.Int32 => to == TypeCode.Int64,
            TypeCode.UInt32 => to is TypeCode.Int64 or TypeCode.UInt64,
            _ => false
        };
    }

    internal static string Stringify<T>(this T value)
    {
        return JsonSerializer.Serialize<T>(value, JsonProgramConvertor.Options);
    }
}
