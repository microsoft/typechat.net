// Copyright (c) Microsoft. All rights reserved.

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
            if (api is null || argument is not ObjectExpr)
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
            Check(argument, _types.Parameter(parameters[i]), parameters[i].Name);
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

    private void Check(Expression expression, TypeUse target, string path)
    {
        if (expression is ValueExpr && target.IsNullable)
        {
            return;
        }
        if (expression is ArrayExpr array && target.Type.IsArrayLike(out Type element))
        {
            var item = target.Element(element);
            for (int i = 0; i < array.Value.Length; i++)
            {
                if (ContainsNull(array.Value[i]))
                {
                    Check(array.Value[i], item, $"{path}[{i}]");
                }
            }
            return;
        }
        if (expression is ObjectExpr obj)
        {
            TypeUse? mapValue = target.Type.IsDictionary(out _, out Type valueType) ? target.Element(valueType) : null;
            var properties = mapValue is null ? JsonProgramConvertor.ArgumentOptions.GetTypeInfo(target.Type).Properties : null;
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
                    Check(value, item, memberPath);
                    continue;
                }
                var property = properties.FirstOrDefault(p => p.Name == pair.Key);
                if (property?.AttributeProvider is not MemberInfo member ||
                    (property.Set is null && property.AssociatedParameter is null))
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
                Check(value, input, memberPath);
            }
            return;
        }
        throw InvalidNull(path);
    }

    private static ProgramException InvalidNull(string path) =>
        new ProgramException(ProgramException.ErrorCode.TypeMismatch, $"Null is not allowed at {path}.");
}
