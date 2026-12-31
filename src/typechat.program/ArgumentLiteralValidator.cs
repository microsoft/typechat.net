// Copyright (c) Microsoft. All rights reserved.

using System.Text.Json.Serialization.Metadata;

namespace Microsoft.TypeChat;

// Validate literals against the target API before any calls run. A nested function
// has its own parameter types, not the type of the property that receives its result.
internal sealed class ArgumentLiteralValidator(ApiTypeInfo? api) : ProgramVisitor
{
    private TypeUseContext? _types;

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
            if (parameter is not null && (argument is ArrayExpr or ObjectExpr || parameter.ParameterType.IsJsonDom()))
            {
                CheckShape(argument, parameter.ParameterType, parameter.Name);
            }
            if (!ContainsNull(argument))
            {
                continue;
            }
            if (parameter is null || argument is not (ObjectExpr or ArrayExpr))
            {
                throw new ProgramException(ProgramException.ErrorCode.JsonValueTypeNotSupported,
                    "Null literals require a nullable member of a typed object argument.");
            }
            _types ??= new TypeUseContext();
            Check(argument, _types.Parameter(parameter), parameter.Name, insideObject: false);
        }
        base.VisitFunction(call);
    }

    private static void CheckShape(Expression expression, Type type, string path)
    {
        if (expression is FunctionCall or ResultReference or ValueExpr { ValueType: JsonValueKind.Null })
        {
            return;
        }
        type = type.GetNullableValueType() ?? type;
        if (!type.IsFreeFormJson() && type.IsArrayLike(out var element) && expression is ArrayExpr array)
        {
            for (int i = 0; i < array.Value.Length; i++)
            {
                CheckShape(array.Value[i], element, $"{path}[{i}]");
            }
            return;
        }

        // Check collection literals without invoking application constructors or converters.
        bool compatible = type switch
        {
            _ when type == typeof(JsonObject) => expression is ObjectExpr,
            _ when type == typeof(JsonArray) => expression is ArrayExpr,
            _ when type == typeof(JsonValue) => expression is ValueExpr,
            _ when type.IsFreeFormJson() => true,
            _ when type.IsString() => expression.ValueType == JsonValueKind.String,
            _ when type.IsBoolean() => expression.ValueType is JsonValueKind.True or JsonValueKind.False,
            _ when type.IsNumber() && !type.IsEnum => expression.ValueType == JsonValueKind.Number,
            _ => JsonProgramConvertor.ArgumentOptions.GetTypeInfo(type).Kind switch
            {
                JsonTypeInfoKind.Object or JsonTypeInfoKind.Dictionary => expression is ObjectExpr,
                JsonTypeInfoKind.Enumerable => expression is ArrayExpr,
                _ => true
            }
        };
        if (!compatible)
        {
            throw new ProgramException(ProgramException.ErrorCode.TypeMismatch, $"Expected {type.Name} at {path}.");
        }
        if (expression is ObjectExpr obj && !type.IsFreeFormJson())
        {
            var contract = JsonProgramConvertor.ArgumentOptions.GetTypeInfo(type);
            if (contract.PolymorphismOptions is { } options &&
                obj.Value.TryGetValue(options.TypeDiscriminatorPropertyName, out var tag) && tag is ValueExpr)
            {
                contract = ResolveContract(type, obj, path);
            }
            foreach (var property in contract.Properties)
            {
                if (property.IsRequired && !obj.Value.ContainsKey(property.Name))
                {
                    throw new ProgramException(ProgramException.ErrorCode.TypeMismatch,
                        $"Missing required member {path}.{property.Name}.");
                }
            }
        }
        if (expression is ValueExpr value && type.IsNumber() && !type.IsEnum)
        {
            try
            {
                value.Value.Deserialize(type);
            }
            catch (JsonException error)
            {
                throw new ProgramException(ProgramException.ErrorCode.TypeMismatch, $"Expected {type.Name} at {path}.", error);
            }
        }
    }

    private static bool ContainsNull(Expression expression) => expression switch
    {
        ValueExpr value => value.ValueType == JsonValueKind.Null,
        ArrayExpr array => array.Value.Any(ContainsNull),
        ObjectExpr obj => obj.Value.Values.Any(ContainsNull),
        _ => false
    };

    private void Check(Expression expression, TypeUse target, string path, bool insideObject)
    {
        if (expression is ValueExpr && insideObject && target.IsNullable)
        {
            return;
        }
        if (expression is ArrayExpr array)
        {
            TypeUse item;
            if (target.Type.IsFreeFormJson())
            {
                if (target.Type == typeof(JsonObject) || target.Type == typeof(JsonValue))
                {
                    throw InvalidNull(path);
                }
                if (insideObject)
                {
                    return;
                }
                // Raw arrays keep the argument restriction until an object is entered.
                item = new TypeUse(typeof(object));
            }
            else if (target.Type.IsArrayLike(out Type element))
            {
                item = target.Element(element);
            }
            else
            {
                throw InvalidNull(path);
            }
            for (int i = 0; i < array.Value.Length; i++)
            {
                if (ContainsNull(array.Value[i]))
                {
                    Check(array.Value[i], item, $"{path}[{i}]", insideObject);
                }
            }
            return;
        }
        if (expression is ObjectExpr obj)
        {
            // The enclosing member controls null replacement. Raw JSON keys
            // have no CLR member contracts; nested calls are visited separately.
            if (target.Type.IsFreeFormJson() && target.Type != typeof(JsonArray) && target.Type != typeof(JsonValue))
            {
                return;
            }
            TypeUse? mapValue = target.Type.IsDictionary(out _, out Type valueType) ? target.Element(valueType) : null;
            var contract = mapValue is null ? ResolveContract(target.Type, obj, path) : null;
            foreach (var pair in obj.Value)
            {
                Expression value = pair.Value;
                if (!ContainsNull(value))
                {
                    continue;
                }
                string memberPath = $"{path}.{pair.Key}";
                if (mapValue is TypeUse item)
                {
                    Check(value, item, memberPath, insideObject: true);
                    continue;
                }
                var property = contract.Properties.FirstOrDefault(p => p.Name == pair.Key);
                if (property?.AttributeProvider is not MemberInfo member ||
                    !TypescriptExporter.IsInput(property, contract, allowPopulate: value is not ValueExpr))
                {
                    throw InvalidNull(memberPath);
                }
                var input = _types.Member(member, property.PropertyType, property);
                if (value is ValueExpr)
                {
                    if (!input.AllowsNull(member))
                    {
                        throw InvalidNull(memberPath);
                    }
                    continue;
                }
                Check(value, input, memberPath, insideObject: true);
            }
            return;
        }
        throw InvalidNull(path);
    }

    private static JsonTypeInfo ResolveContract(Type type, ObjectExpr obj, string path)
    {
        var contract = JsonProgramConvertor.ArgumentOptions.GetTypeInfo(type);
        var options = contract.PolymorphismOptions;
        if (options is null || !obj.Value.TryGetValue(options.TypeDiscriminatorPropertyName, out var discriminator))
        {
            return contract;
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
            if (options.IgnoreUnrecognizedTypeDiscriminators)
            {
                return contract;
            }
        }
        throw new ProgramException(ProgramException.ErrorCode.TypeMismatch,
            $"Invalid type discriminator at {path}.{options.TypeDiscriminatorPropertyName}.");
    }

    private static ProgramException InvalidNull(string path) =>
        new ProgramException(ProgramException.ErrorCode.TypeMismatch, $"Null is not allowed at {path}.");
}
