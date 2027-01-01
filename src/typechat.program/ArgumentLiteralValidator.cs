// Copyright (c) Microsoft. All rights reserved.

using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization.Metadata;

namespace Microsoft.TypeChat;

// Validate literals before any calls run, and evaluated JSON before binding it
// to the receiving input. The latter can include results not known at preflight.
internal sealed class ArgumentLiteralValidator(ApiTypeInfo? api, bool allowAsync = true) : ProgramVisitor
{
    private enum InputKind { ArgumentLiteral, MemberLiteral, EvaluatedJson }

    private readonly TypeUseContext _types = new();
    private readonly List<Type> _results = new();

    internal void ValidateSteps(Steps steps) => VisitSteps(steps);

    internal static void CheckResult(ParameterInfo parameter, TypeUse input, object? value)
    {
        if (value is null && (!input.IsNullable || parameter.IsDefined(typeof(RequiredAttribute))))
        {
            throw InvalidNull(parameter.Name);
        }
        CheckResultItems(value, input, parameter.Name);
    }

    // A JSON node can itself implement the receiving collection interface.
    // Inspect only known containers, without copying nodes or enumerating application code.
    private static void CheckResultItems(object? value, TypeUse input, string path)
    {
        if (input.Type.IsFreeFormJson())
        {
            return;
        }
        if (value is JsonObject map && input.Type.IsDictionary(out _, out Type valueType) &&
            !input.Element(valueType).IsNullable)
        {
            foreach (var pair in map)
            {
                if (pair.Value is null)
                {
                    throw InvalidNull($"{path}.{pair.Key}");
                }
            }
            return;
        }
        if (value is not (object[] or JsonArray) || !input.Type.IsArrayLike(out Type element))
        {
            return;
        }
        var item = input.Element(element);
        if (value is JsonArray array && !item.IsNullable)
        {
            int index = array.IndexOf(null);
            if (index >= 0)
            {
                throw InvalidNull($"{path}[{index}]");
            }
        }
        if (value is not object[] items)
        {
            return;
        }
        for (int i = 0; i < items.Length; i++)
        {
            object? elementValue = items[i];
            if (elementValue is null && !item.IsNullable)
            {
                throw InvalidNull($"{path}[{i}]");
            }
            if (elementValue is object[] || (elementValue is JsonNode && item.Type.IsInstanceOfType(elementValue)))
            {
                CheckResultItems(elementValue, item, $"{path}[{i}]");
            }
        }
    }

    internal static object? Deserialize(JsonNode node, Type type, TypeUse input, string path)
    {
        // Validate and deserialize the same snapshot. Only deserialization invokes
        // application converters or constructors.
        var json = JsonSerializer.SerializeToElement(node, Api.ArgumentOptions);
        new ArgumentLiteralValidator(null).Check(ProgramParser.ParseLiteral(json), input, path, InputKind.EvaluatedJson);
        return json.Deserialize(type, Api.ArgumentOptions);
    }

    protected override void VisitStep(FunctionCall function, int stepNumber)
    {
        _results.Add(CheckCall(function, isStep: true));
    }

    private static Type ResultType(ApiMethod? method)
    {
        Type type = method?.Method.ReturnType ?? typeof(object);
        return type.IsTask() ? type.GetGenericType() ?? typeof(void) : type;
    }

    private Type? ArgumentResultType(Expression argument)
    {
        if (argument is ResultReference reference)
        {
            VisitResult(reference);
            return _results[reference.Ref];
        }
        return argument is FunctionCall nested ? ResultType(api?[nested.Name]) : null;
    }

    protected override void VisitResult(ResultReference reference)
    {
        if ((uint)reference.Ref >= (uint)_results.Count)
        {
            ProgramException.ThrowInvalidResultRef(reference.Ref, _results.Count);
        }
        if (_results[reference.Ref] == typeof(void))
        {
            ProgramException.ThrowInvalidResultRef(reference.Ref);
        }
    }

    protected override void VisitFunction(FunctionCall call) => CheckCall(call, isStep: false);

    private Type CheckCall(FunctionCall call, bool isStep)
    {
        var method = api?[call.Name];
        if (!allowAsync && method?.ReturnType.IsAsync() == true)
        {
            throw new NotSupportedException($"Cannot call asynchronous method {call.Name} synchronously. Use {nameof(Program.RunAsync)}.");
        }
        var returnType = ResultType(method);
        if (!isStep && returnType == typeof(void))
        {
            throw new ProgramException(ProgramException.ErrorCode.TypeMismatch,
                $"Method {call.Name} has no result and can only be used as a step.");
        }
        var parameters = method?.Params;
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
            if (ArgumentResultType(argument) is { } result)
            {
                if (!parameter.ParameterType.CanBindResult(result))
                {
                    ProgramException.ThrowTypeMismatch(call, parameter, result);
                }
            }
            else
            {
                Check(argument, _types.Parameter(parameter), parameter.Name, InputKind.ArgumentLiteral);
            }
        }
        base.VisitFunction(call);
        return returnType;
    }

    private static bool ContainsNull(Expression expression) => expression switch
    {
        ValueExpr value => value.ValueType == JsonValueKind.Null,
        ArrayExpr array => array.Value.Any(ContainsNull),
        ObjectExpr obj => obj.Value.Values.Any(ContainsNull),
        _ => false
    };

    private void Check(Expression expression, TypeUse target, string path, InputKind kind,
        JsonNumberHandling? numberHandling = null)
    {
        if (expression is FunctionCall or ResultReference)
        {
            return;
        }
        if (expression is ValueExpr { ValueType: JsonValueKind.Null })
        {
            if (kind == InputKind.ArgumentLiteral || !target.IsNullable)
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
            if (kind == InputKind.ArgumentLiteral && expression is ArrayExpr raw)
            {
                CheckItems(raw, target, typeof(object), path, kind, null);
            }
            return;
        }

        var contract = Api.ArgumentOptions.GetTypeInfo(type);
        if (contract.Kind == JsonTypeInfoKind.None && type != typeof(byte[]))
        {
            // A custom converter can consume an entirely different wire shape.
            // Only inspect known scalar formats here, never run application reads.
            if (contract.Converter.GetType().Assembly == typeof(JsonSerializer).Assembly &&
                (type.IsNumber() || type.IsEnum || type.IsJsonStringScalar() || type.IsBoolean()))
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
            CheckItems(array, target, element, path, kind, numberHandling ?? contract.NumberHandling);
            return;
        }
        if (expression is not ObjectExpr obj)
        {
            throw Mismatch(type, path);
        }
        if (kind == InputKind.ArgumentLiteral)
        {
            kind = InputKind.MemberLiteral;
        }
        if (type.IsDictionary(out Type keyType, out Type valueType))
        {
            CheckKeys(obj, keyType, path);
            var item = target.Element(valueType);
            foreach (var pair in obj.Value)
            {
                Check(pair.Value, item, $"{path}.{pair.Key}", kind,
                    item.Type.IsNumber() ? numberHandling ?? contract.NumberHandling : null);
            }
            return;
        }
        if (contract.Kind != JsonTypeInfoKind.Object)
        {
            throw Mismatch(type, path);
        }
        CheckMembers(obj, ResolveContract(contract, obj, path), path, kind);
    }

    private static void CheckKeys(ObjectExpr obj, Type keyType, string path)
    {
        if (keyType == typeof(string) || obj.Value.Count == 0 ||
            Api.ArgumentOptions.GetConverter(keyType).GetType().Assembly != typeof(JsonSerializer).Assembly)
        {
            return;
        }

        // Use the serializer's property-name rules, which differ from scalar
        // parsing. Substituting null values avoids running any application reads.
        var keys = new JsonObject();
        foreach (string name in obj.Value.Keys)
        {
            keys.Add(name, null);
        }
        try
        {
            keys.Deserialize(typeof(Dictionary<,>).MakeGenericType(keyType, typeof(JsonElement)), Api.ArgumentOptions);
        }
        catch (JsonException error)
        {
            throw Mismatch(keyType, path + error.Path?.TrimStart('$'), error);
        }
        catch (NotSupportedException error)
        {
            throw Mismatch(keyType, path, error);
        }
    }

    private void CheckItems(ArrayExpr array, TypeUse collection, Type element, string path, InputKind kind,
        JsonNumberHandling? handling)
    {
        var item = collection.Element(element);
        for (int i = 0; i < array.Value.Length; i++)
        {
            var expression = array.Value[i];
            string itemPath = $"{path}[{i}]";
            // Embedded JSON values are serialized, not passed as CLR arguments.
            if (kind == InputKind.ArgumentLiteral && ArgumentResultType(expression) is { } result &&
                !element.CanBindResult(result, collectionItem: true))
            {
                throw Mismatch(element, itemPath);
            }
            Check(expression, item, itemPath, kind, item.Type.IsNumber() ? handling : null);
        }
    }

    private void CheckMembers(ObjectExpr obj, JsonTypeInfo contract, string path, InputKind kind)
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
            if (property?.AttributeProvider is not MemberInfo member || !TypescriptExporter.IsInput(property, contract))
            {
                // Serialization includes computed getters that deserialization ignores.
                if (kind == InputKind.EvaluatedJson && property is not null && TypescriptExporter.IsOutput(property))
                {
                    continue;
                }
                if (ContainsNull(pair.Value))
                {
                    throw InvalidNull(memberPath);
                }
                continue;
            }
            var input = _types.Member(member, property.PropertyType, property);
            if (pair.Value is ValueExpr { ValueType: JsonValueKind.Null })
            {
                if (!TypescriptExporter.CanAssign(property) || !input.AllowsNull(member))
                {
                    throw InvalidNull(memberPath);
                }
            }
            else if (property.CustomConverter is null)
            {
                Check(pair.Value, input, memberPath, kind, property.NumberHandling ?? contract.NumberHandling);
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
            var parsed = value.Value.Deserialize(type, options);
            if (value.ValueType == JsonValueKind.Number &&
                (parsed is double d && double.IsInfinity(d) || parsed is float f && float.IsInfinity(f)))
            {
                throw Mismatch(type, path);
            }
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

    internal static ProgramException InvalidNull(string path) =>
        new ProgramException(ProgramException.ErrorCode.TypeMismatch, $"Null is not allowed at {path}.");

    private static ProgramException Mismatch(Type type, string path, Exception? error = null) =>
        new ProgramException(ProgramException.ErrorCode.TypeMismatch, $"Expected {type.Name} at {path}.", error);
}
