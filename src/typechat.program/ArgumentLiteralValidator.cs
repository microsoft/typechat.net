// Copyright (c) Microsoft. All rights reserved.

using System.Text.Json.Serialization.Metadata;

namespace Microsoft.TypeChat;

// Validate literals against the target API before any calls run. A nested function
// has its own parameter types, not the type of the property that receives its result.
internal sealed class ArgumentLiteralValidator(ApiTypeInfo? api) : ProgramVisitor
{
    private readonly TypeUseContext _types = new();

    protected override void VisitFunction(FunctionCall call)
    {
        var parameters = api?.Get(call.Name)?.Params;
        if (parameters is not null && parameters.Length != call.Args.Length)
        {
            ProgramException.ThrowArgCountMismatch(call, parameters.Length, call.Args.Length);
        }
        for (int i = 0; i < call.Args.Length; i++)
        {
            var argument = call.Args[i];
            var parameter = parameters?[i];
            if (parameter is null || argument is ValueExpr { ValueType: JsonValueKind.Null })
            {
                if (ContainsNull(argument))
                {
                    throw new ProgramException(ProgramException.ErrorCode.JsonValueTypeNotSupported,
                        "Null literals require a nullable member of a typed object argument.");
                }
                continue;
            }
            if (argument is ArrayExpr or ObjectExpr || parameter.ParameterType.RequiresJsonBinding(argument))
            {
                Check(argument, _types.Parameter(parameter), parameter.Name, insideObject: false);
            }
        }
        base.VisitFunction(call);
    }

    private static bool ContainsNull(Expression expression) => expression switch
    {
        ValueExpr value => value.ValueType == JsonValueKind.Null,
        ArrayExpr array => array.Value.Any(ContainsNull),
        ObjectExpr obj => obj.Value.Values.Any(ContainsNull),
        _ => false
    };

    private void Check(Expression expression, TypeUse target, string path, bool insideObject,
        JsonNumberHandling? numberHandling = null)
    {
        if (expression is FunctionCall or ResultReference)
        {
            return;
        }
        if (expression is ValueExpr { ValueType: JsonValueKind.Null })
        {
            if (!insideObject || !target.IsNullable)
            {
                throw InvalidNull(path);
            }
            return;
        }

        Type type = target.Type;
        if (type.IsFreeFormJson())
        {
            if ((type == typeof(JsonObject) && expression is not ObjectExpr) ||
                (type == typeof(JsonArray) && expression is not ArrayExpr) ||
                (type == typeof(JsonValue) && expression is not ValueExpr))
            {
                throw Mismatch(type, path);
            }
            // Raw arrays keep the argument restriction until an object is entered.
            if (!insideObject && expression is ArrayExpr raw)
            {
                CheckItems(raw, new TypeUse(typeof(object)), path, insideObject: false, null);
            }
            return;
        }

        var contract = Api.ArgumentOptions.GetTypeInfo(type);
        if (contract.Kind == JsonTypeInfoKind.None && type != typeof(byte[]))
        {
            // A custom converter can consume an entirely different wire shape.
            // Only inspect known scalar formats here, never run application reads.
            if (contract.Converter.GetType().Assembly == typeof(JsonSerializer).Assembly &&
                (type.IsNumber() || type.IsEnum || type.IsString() || type.IsBoolean() ||
                 type.IsDateTime() || type == typeof(Guid) || type == typeof(char)))
            {
                CheckScalar(expression, type, path, numberHandling);
            }
            return;
        }
        if (type == typeof(byte[]) && expression.ValueType == JsonValueKind.String)
        {
            CheckScalar(expression, type, path, null);
            return;
        }
        if (expression is ArrayExpr array && type.IsArrayLike(out Type element))
        {
            CheckItems(array, target.Element(element), path, insideObject, numberHandling ?? contract.NumberHandling);
            return;
        }
        if (expression is not ObjectExpr obj)
        {
            throw Mismatch(type, path);
        }
        if (type.IsDictionary(out _, out Type valueType))
        {
            var item = target.Element(valueType);
            foreach (var pair in obj.Value)
            {
                Check(pair.Value, item, $"{path}.{pair.Key}", insideObject: true,
                    item.Type.IsNumber() ? numberHandling ?? contract.NumberHandling : null);
            }
            return;
        }
        if (contract.Kind != JsonTypeInfoKind.Object)
        {
            throw Mismatch(type, path);
        }
        CheckMembers(obj, ResolveContract(contract, obj, path), path);
    }

    private void CheckItems(ArrayExpr array, TypeUse item, string path, bool insideObject, JsonNumberHandling? handling)
    {
        for (int i = 0; i < array.Value.Length; i++)
        {
            Check(array.Value[i], item, $"{path}[{i}]", insideObject, item.Type.IsNumber() ? handling : null);
        }
    }

    private void CheckMembers(ObjectExpr obj, JsonTypeInfo contract, string path)
    {
        foreach (var property in contract.Properties)
        {
            if (property.IsRequired && !obj.Value.ContainsKey(property.Name))
            {
                throw new ProgramException(ProgramException.ErrorCode.TypeMismatch,
                    $"Missing required member {path}.{property.Name}.");
            }
        }
        foreach (var pair in obj.Value)
        {
            string memberPath = $"{path}.{pair.Key}";
            var property = contract.Properties.FirstOrDefault(p => p.Name == pair.Key);
            if (property?.AttributeProvider is not MemberInfo member ||
                !TypescriptExporter.IsInput(property, contract, allowPopulate: pair.Value is not ValueExpr))
            {
                if (ContainsNull(pair.Value))
                {
                    throw InvalidNull(memberPath);
                }
                continue;
            }
            var input = _types.Member(member, property.PropertyType, property);
            if (pair.Value is ValueExpr { ValueType: JsonValueKind.Null })
            {
                if (!input.AllowsNull(member))
                {
                    throw InvalidNull(memberPath);
                }
            }
            else if (property.CustomConverter is null)
            {
                Check(pair.Value, input, memberPath, insideObject: true, property.NumberHandling ?? contract.NumberHandling);
            }
        }
    }

    private static void CheckScalar(Expression expression, Type type, string path, JsonNumberHandling? handling)
    {
        if (expression is not ValueExpr value)
        {
            throw Mismatch(type, path);
        }
        var options = Api.ArgumentOptions;
        if (handling is JsonNumberHandling numeric && type.IsNumber() && !type.IsEnum)
        {
            options = new JsonSerializerOptions(options) { NumberHandling = numeric };
        }
        try
        {
            value.Value.Deserialize(type, options);
        }
        catch (JsonException error)
        {
            throw Mismatch(type, path, error);
        }
    }

    private static JsonTypeInfo ResolveContract(JsonTypeInfo contract, ObjectExpr obj, string path)
    {
        var options = contract.PolymorphismOptions;
        if (options is null)
        {
            return contract;
        }
        if (!obj.Value.TryGetValue(options.TypeDiscriminatorPropertyName, out var discriminator))
        {
            if (contract.Type.IsAbstract)
            {
                throw new ProgramException(ProgramException.ErrorCode.TypeMismatch,
                    $"Missing type discriminator at {path}.{options.TypeDiscriminatorPropertyName}.");
            }
            return contract;
        }
        if (!contract.Options.AllowOutOfOrderMetadataProperties && obj.Value.Keys.First() != options.TypeDiscriminatorPropertyName)
        {
            throw new ProgramException(ProgramException.ErrorCode.TypeMismatch,
                $"Type discriminator {path}.{options.TypeDiscriminatorPropertyName} must be first.");
        }

        // Match only literal discriminator values registered with System.Text.Json.
        object? id = discriminator switch
        {
            ValueExpr { ValueType: JsonValueKind.String } text => text.Value.GetString(),
            ValueExpr { ValueType: JsonValueKind.Number } number when number.Value.TryGetInt32(out int n) => n,
            _ => null
        };
        if (id is not null)
        {
            foreach (var derived in options.DerivedTypes)
            {
                if (id.Equals(derived.TypeDiscriminator))
                {
                    return contract.Options.GetTypeInfo(derived.DerivedType);
                }
            }
            if (options.IgnoreUnrecognizedTypeDiscriminators && !contract.Type.IsAbstract)
            {
                return contract;
            }
        }
        throw new ProgramException(ProgramException.ErrorCode.TypeMismatch,
            $"Invalid type discriminator at {path}.{options.TypeDiscriminatorPropertyName}.");
    }

    private static ProgramException InvalidNull(string path) =>
        new ProgramException(ProgramException.ErrorCode.TypeMismatch, $"Null is not allowed at {path}.");

    private static ProgramException Mismatch(Type type, string path, JsonException? error = null) =>
        new ProgramException(ProgramException.ErrorCode.TypeMismatch, $"Expected {type.Name} at {path}.", error);
}
