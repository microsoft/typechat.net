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
            // API results can be referenced more than once before either copy is attached.
            return declaredType is null && node.Parent is null ? node : node.DeepClone();
        }
        if (obj.GetType().IsConvertibleToJsonNode())
        {
            return (dynamic)obj;
        }
        Type contract = declaredType?.UseDeclaredContract() == true ? declaredType : typeof(object);
        return JsonSerializer.SerializeToNode(obj, contract, JsonProgramConvertor.ArgumentOptions);
    }
}
