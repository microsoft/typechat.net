// Copyright (c) Microsoft. All rights reserved.

using System.Text.Json.Serialization.Metadata;

namespace Microsoft.TypeChat;

internal static class Extensions
{
    internal static bool IsAsync(this ParameterInfo returnType)
    {
        return (typeof(Task)).IsAssignableFrom(returnType.ParameterType);
    }

    internal static bool IsJsonObject(this Type type)
    {
        return type.IsAssignableFrom(typeof(JsonObject));
    }

    // Keep already compatible arrays and direct function results as CLR values.
    // Other collections and JSON DOM types need the evaluated literal as JSON.
    internal static bool RequiresJsonBinding(this Type type, Expression expression)
    {
        if (expression is FunctionCall or ResultReference)
        {
            return false;
        }
        if ((type.GetNullableValueType() ?? type).IsJsonDom())
        {
            return true;
        }
        if (expression is not ArrayExpr || type.IsAssignableFrom(typeof(object[])))
        {
            return false;
        }
        while (type.IsArray)
        {
            type = type.GetElementType();
        }
        // byte[] has a special base64 contract, not a JSON array contract.
        return type.IsJsonDom() || type.IsArrayLike(out _) || type.IsNullableValueType() ||
            (type.IsNumber() && type != typeof(double) && type != typeof(byte) && !type.IsEnum);
    }

    /// <summary>
    /// Two types can be implicitly the same due to (a) equality (b) casting
    /// </summary>
    internal static bool IsConvertibleFrom(this ParameterInfo param, Type fromType)
    {
        return (param.ParameterType == fromType || param.ParameterType.IsObject() ||
               param.ParameterType.IsPrimitive && fromType.IsPrimitive);
    }

    internal static bool CanBeDeserialized(this ParameterInfo param)
    {
        return (!param.ParameterType.IsPrimitive &&
                !param.ParameterType.IsString());
    }

    internal static bool IsMatchingType(this ParameterInfo param, Expression argument)
    {
        Type expectedType = param.ParameterType;
        if (expectedType.IsAssignableFrom(argument.Type) || expectedType.RequiresJsonBinding(argument))
        {
            return true;
        }
        if (argument is ArrayExpr)
        {
            return expectedType.IsArrayLike(out _);
        }
        return argument is ObjectExpr && JsonProgramConvertor.ArgumentOptions.GetTypeInfo(expectedType).Kind is
            JsonTypeInfoKind.Object or JsonTypeInfoKind.Dictionary;
    }

    internal static string Stringify<T>(this T value)
    {
        return JsonSerializer.Serialize<T>(value, JsonProgramConvertor.Options);
    }
}
