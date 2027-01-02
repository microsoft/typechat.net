// Copyright (c) Microsoft. All rights reserved.

using System.Collections;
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

    // Check exact container types, not subclasses or wrappers whose enumerators
    // could execute application code. The original collection stays intact.
    internal static bool IsKnownContainer(object? value)
    {
        if (value is Array or JsonArray or JsonObject)
        {
            return true;
        }
        if (value is not IEnumerable || value is string)
        {
            return false;
        }
        var type = value.GetType();
        if (type.IsGenericType)
        {
            type = type.GetGenericTypeDefinition();
        }
        return type == typeof(List<>) || type == typeof(Dictionary<,>) || type == typeof(HashSet<>) ||
            type == typeof(Queue<>) || type == typeof(Stack<>) || type == typeof(LinkedList<>) ||
            type == typeof(ArrayList) || type == typeof(Hashtable) || type == typeof(Queue) || type == typeof(Stack);
    }

    private static void CheckResultItems(object? value, TypeUse input, string path)
    {
        if (input.Type.IsFreeFormJson() || !IsKnownContainer(value))
        {
            return;
        }
        if (input.Type.IsDictionary(out _, out Type valueType))
        {
            var entry = input.Element(valueType);
            if (value is JsonObject map && !entry.IsNullable)
            {
                foreach (var pair in map)
                {
                    if (pair.Value is null)
                    {
                        throw InvalidNull($"{path}.{pair.Key}");
                    }
                }
            }
            else if (value is IDictionary dictionary)
            {
                int index = 0;
                foreach (DictionaryEntry pair in dictionary)
                {
                    if (pair.Value is null || IsKnownContainer(pair.Value))
                    {
                        string keyPath = pair.Key is string name ? $"{path}.{name}" : $"{path}[{index}]";
                        CheckResultItem(pair.Value, entry, keyPath);
                    }
                    index++;
                }
            }
            return;
        }
        if (value is not IEnumerable items || !input.Type.IsArrayLike(out Type element) ||
            (element.IsValueType && value is not object[]))
        {
            return;
        }
        var item = input.Element(element);
        int i = 0;
        foreach (var elementValue in items)
        {
            if (elementValue is null || IsKnownContainer(elementValue))
            {
                CheckResultItem(elementValue, item, $"{path}[{i}]");
            }
            i++;
        }
    }

    private static void CheckResultItem(object? value, TypeUse item, string path)
    {
        if (value is null && !item.IsNullable)
        {
            throw InvalidNull(path);
        }
        if (value is object[] || item.Type.IsInstanceOfType(value))
        {
            CheckResultItems(value, item, path);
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
        JsonNumberHandling? numberHandling = null, bool populate = false)
    {
        if (expression is FunctionCall or ResultReference)
        {
            if (kind == InputKind.MemberLiteral && ArgumentResultType(expression) is { } source &&
                !target.Type.CanBindJsonFrom(source, numberHandling, populate))
            {
                throw Mismatch(target.Type, path);
            }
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
        if (!populate && contract.Kind is JsonTypeInfoKind.Enumerable or JsonTypeInfoKind.Dictionary)
        {
            bool supported = kind == InputKind.ArgumentLiteral &&
                type.BindingFor(expression, out var itemType) == ArgumentBinding.Collection
                ? type.IsAssignableFrom(typeof(object[])) || Api.CollectionFactory(type, itemType) is not null
                : contract.CanConstruct();
            if (!supported)
            {
                throw Mismatch(type, path);
            }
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
        var resolved = ResolveContract(contract, obj, path);
        if (!populate && resolved.Kind == JsonTypeInfoKind.Object && !resolved.CanConstruct())
        {
            throw new ProgramException(ProgramException.ErrorCode.TypeMismatch,
                $"Cannot construct {resolved.Type.Name} from JSON at {path}.");
        }
        CheckMembers(obj, resolved, resolved.Type == type ? target : new TypeUse(resolved.Type),
            path, kind, contract.PolymorphismOptions?.TypeDiscriminatorPropertyName);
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

    private void CheckMembers(ObjectExpr obj, JsonTypeInfo contract, TypeUse owner,
        string path, InputKind kind, string? discriminator)
    {
        bool? allowExtensionNull = null;
        foreach (var property in contract.Properties)
        {
            if (property.IsExtensionData && property.AttributeProvider is MemberInfo storage &&
                TypescriptExporter.IsInput(property, contract))
            {
                allowExtensionNull = _types.Member(owner, storage, property.PropertyType, property).AllowsExtensionNull;
            }
            if (property.IsRequired && !obj.Value.ContainsKey(property.Name))
            {
                throw new ProgramException(ProgramException.ErrorCode.TypeMismatch,
                    $"Missing required member {path}.{property.Name}.");
            }
        }
        foreach (var pair in obj.Value)
        {
            if (pair.Key == discriminator)
            {
                continue; // ResolveContract already consumed this metadata.
            }
            string memberPath = $"{path}.{pair.Key}";
            // Extension entries are siblings of the named properties, even
            // when the key happens to match the storage member's own name.
            var property = contract.Properties.FirstOrDefault(p => !p.IsExtensionData && p.Name == pair.Key);
            if (property is null && allowExtensionNull is bool allowNull)
            {
                if (!allowNull && pair.Value is ValueExpr { ValueType: JsonValueKind.Null })
                {
                    throw InvalidNull(memberPath);
                }
                continue;
            }
            if (property is null &&
                (contract.UnmappedMemberHandling ?? contract.Options.UnmappedMemberHandling) == JsonUnmappedMemberHandling.Disallow)
            {
                throw new ProgramException(ProgramException.ErrorCode.TypeMismatch, $"Unknown member {memberPath}.");
            }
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
            var input = _types.Member(owner, member, property.PropertyType, property);
            if (pair.Value is ValueExpr { ValueType: JsonValueKind.Null })
            {
                if (!TypescriptExporter.CanAssign(property) || !input.AllowsNull(member))
                {
                    throw InvalidNull(memberPath);
                }
            }
            else if (property.CustomConverter is null)
            {
                Check(pair.Value, input, memberPath, kind, property.NumberHandling ?? contract.NumberHandling,
                    TypescriptExporter.CanPopulate(property, contract));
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
