// Copyright (c) Microsoft. All rights reserved.

using System.Text.Json.Serialization.Metadata;

namespace Microsoft.TypeChat;

internal static class JsonNodeEx
{
    public static bool IsConvertibleToJsonNode(this Type type)
    {
        return (type.IsPrimitive || type.IsString());
    }

    // A runtime subtype can have several polymorphic ancestors. Use the API's
    // contract for discriminators, but retain runtime fields on ordinary objects.
    public static bool UseDeclaredContract(this Type type)
    {
        var contract = JsonProgramConvertor.ArgumentOptions.GetTypeInfo(type);
        return contract.PolymorphismOptions is not null ||
            contract.Kind is JsonTypeInfoKind.Enumerable or JsonTypeInfoKind.Dictionary;
    }

    // Project a typed result before a mixed collection erases its declaration.
    // A node returned through a base type or collection interface must stay intact.
    internal static bool NeedsDeclaredJson(this Type target, Type? result) =>
        result is not null && (target.GetNullableValueType() ?? target).IsJsonDom() &&
        !result.IsAssignableFrom(typeof(JsonObject)) && !result.IsAssignableFrom(typeof(JsonArray)) &&
        result.UseDeclaredContract();

    public static JsonNode? ToJsonNode(object? obj, Type? declaredType = null)
    {
        if (obj is null)
        {
            return null;
        }

        if (declaredType is null && obj is Array array)
        {
            JsonArray jsonArray = new JsonArray();
            for (int i = 0; i < array.Length; ++i)
            {
                jsonArray.Add(ToJsonNode(array.GetValue(i)));
            }

            return jsonArray;
        }

        if (obj is JsonNode node)
        {
            // The caller owns the result, even before its first embedded reference.
            return node.DeepClone();
        }
        if (obj.GetType().IsConvertibleToJsonNode())
        {
            return (dynamic)obj;
        }
        Type contract = declaredType?.UseDeclaredContract() == true ? declaredType : typeof(object);
        return JsonSerializer.SerializeToNode(obj, contract, JsonProgramConvertor.ArgumentOptions);
    }
}
