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
        Type value = target.GetNullableValueType() ?? target;
        if (typeof(JsonNode).IsAssignableFrom(source))
        {
            return value.IsJsonDom()
                ? value == typeof(JsonElement) || source.IsAssignableFrom(value)
                : MatchesNodeShape(source, value, reading: true);
        }
        if (collectionItem && value.IsJsonDom())
        {
            // DOM collections can also receive serialized CLR results.
            source = source.GetNullableValueType() ?? source;
            return value == typeof(JsonElement) || source.IsFreeFormJson() ||
                MatchesNodeShape(value, source, reading: false);
        }
        return target.CanWidenFrom(source);
    }

    private static bool MatchesNodeShape(Type node, Type type, bool reading)
    {
        if (type == typeof(byte[]))
        {
            return node.IsAssignableFrom(typeof(JsonArray)) || (reading && node == typeof(JsonValue));
        }
        // Only the declared node shape is known before dispatch. The serializer
        // checks its contents (and any application converter) when the call runs.
        var contract = Api.ArgumentOptions.GetTypeInfo(type);
        return contract.Kind switch
        {
            JsonTypeInfoKind.Object => node.IsAssignableFrom(typeof(JsonObject)) &&
                (!reading || !type.IsAbstract || contract.PolymorphismOptions is not null),
            JsonTypeInfoKind.Dictionary => node.IsAssignableFrom(typeof(JsonObject)),
            JsonTypeInfoKind.Enumerable => node.IsAssignableFrom(typeof(JsonArray)),
            _ => node.IsAssignableFrom(typeof(JsonValue)) ||
                contract.Converter.GetType().Assembly != typeof(JsonSerializer).Assembly
        };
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
