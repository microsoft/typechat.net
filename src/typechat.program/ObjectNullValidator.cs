// Copyright (c) Microsoft. All rights reserved.

using System.Text.Json.Serialization.Metadata;

namespace Microsoft.TypeChat;

// Validate literals against the target API before any calls run. A nested function
// has its own parameter types, not the type of the property that receives its result.
internal sealed class ObjectNullValidator(ApiTypeInfo? api) : ProgramVisitor
{
    private TypeUseContext? _types;

    protected override void VisitFunction(FunctionCall call)
    {
        for (int i = 0; i < call.Args.Length; i++)
        {
            var argument = call.Args[i];
            if (!ContainsNull(argument))
            {
                continue;
            }
            if (api is null || argument is not (ObjectExpr or ArrayExpr))
            {
                throw new ProgramException(ProgramException.ErrorCode.JsonValueTypeNotSupported,
                    "Null literals require a nullable member of a typed object argument.");
            }
            var parameters = api[call.Name].Params;
            if (parameters.Length != call.Args.Length)
            {
                ProgramException.ThrowArgCountMismatch(call, parameters.Length, call.Args.Length);
            }
            _types ??= new TypeUseContext();
            Check(argument, _types.Parameter(parameters[i]), parameters[i].Name, insideObject: false);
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

    private void Check(Expression expression, TypeUse target, string path, bool insideObject)
    {
        if (expression is ValueExpr && insideObject && target.IsNullable)
        {
            return;
        }
        // The enclosing member still controls replacement with null. Its raw JSON
        // contents have no CLR member contracts; nested calls are visited separately.
        if (target.Type.IsFreeFormJson() && (expression is ObjectExpr || (insideObject && expression is ArrayExpr)))
        {
            return;
        }
        if (expression is ArrayExpr array && (insideObject || target.Type.IsArray) && target.Type.IsArrayLike(out Type element))
        {
            var item = target.Element(element);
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
