// Copyright (c) Microsoft. All rights reserved.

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

    internal static string Stringify<T>(this T value)
    {
        return JsonSerializer.Serialize<T>(value, JsonProgramConvertor.Options);
    }
}
