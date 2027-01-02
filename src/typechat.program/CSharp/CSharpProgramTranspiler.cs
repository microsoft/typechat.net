// Copyright (c) Microsoft. All rights reserved.

namespace Microsoft.TypeChat.CSharp;

/// <summary>
/// Experimental
/// Class that transpiles Json Programs into C#.
/// Programs are emitted into a class:
///     ClassName: Program
///     MethodName: Run
///
/// Only SYNCHRONOUS methods currently supported
/// Async will be added in a future release
/// 
/// </summary>
public class CSharpProgramTranspiler
{
    private const string DefaultClassName = "Program";
    private static readonly string ArgumentOptions = $"{CSharpLang.TypeName(typeof(Api))}.{nameof(Api.ArgumentOptions)}";
    private static readonly string[] s_standardNamespaces = new[] { "System", "System.Text", "System.Text.Json", "System.Text.Json.Nodes" };

    private readonly Type _apiType;
    private readonly ApiTypeInfo _apiTypeInfo;
    private readonly List<string> _namespaces;
    private string _className;
    private readonly List<string> _blocks;
    private readonly List<Type> _resultTypes = new();
    private readonly Dictionary<MethodInfo, string> _parameterFields = new();
    private int _objectId = 0;
    private int _minIndent = 0;

    public CSharpProgramTranspiler(Type type, ApiTypeInfo? typeInfo = null)
    {
        ArgumentVerify.ThrowIfNull(type, nameof(type));
        typeInfo ??= new ApiTypeInfo(type);
        //
        // Currently we don't support async operations
        //
        if (typeInfo.HasAsyncMethods())
        {
            throw new NotSupportedException("Async methods currently not supported");
        }
        _apiType = type;
        _apiTypeInfo = typeInfo;
        _className = DefaultClassName;
        _namespaces = new List<string>();
        _namespaces.AddRange(s_standardNamespaces);
        _blocks = new List<string>();
    }

    /// <summary>
    /// Your program is transpiled into a class with this name
    /// </summary>
    public string ClassName
    {
        get => _className;
        set
        {
            ArgumentVerify.ThrowIfNullOrEmpty(value, nameof(ClassName));
            _className = value;
        }
    }

    internal string ApiVarName { get; set; } = "api";
    internal string ResultVarPrefix { get; set; } = "step";
    internal string MethodName { get; set; } = "Run";
    internal HashSet<ApiMethod> UsedMethods { get; } = new();

    public IList<string> Namespaces => _namespaces;

    /// <summary>
    /// Transpiles the program to C#
    /// </summary>
    /// <param name="program"></param>
    /// <returns>Program source code</returns>
    public string Compile(Program program)
    {
        ArgumentVerify.ThrowIfNull(program, nameof(program));

        // The supplied ApiTypeInfo can acquire new methods after construction.
        new ArgumentLiteralValidator(_apiTypeInfo, allowAsync: false).Visit(program);
        Clear();
        var (buffer, writer) = BeginBlock();
        {
            _minIndent = 1;
            writer.Using(_namespaces);
            writer.BeginClass(_className);
            {
                writer.Append(CompileProgramMethods(program));
            }
            writer.EndClass();
        }
        return EndBlock(buffer, writer, false);
    }

    private void Clear()
    {
        _objectId = 0;
        _minIndent = 0;
        _blocks.Clear();
        _resultTypes.Clear();
        _parameterFields.Clear();
        UsedMethods.Clear();
    }

    private string CompileProgramMethods(Program program)
    {
        var (buffer, writer) = BeginBlock();
        {
            writer.BeginDeclareMethod(MethodName, CSharpLang.Types.Dynamic);
            {
                writer.Variable(ApiVarName, _apiType);
            }
            writer.EndDeclareMethod();
            writer.BeginMethodBody();
            {
                _minIndent = 2;
                Compile(writer, program.Steps);
                // Object factories need the API and earlier step results in scope.
                foreach (string block in _blocks)
                {
                    writer.EOL().Append(block);
                }
            }
            writer.EndMethodBody();

            // typeof(T) alone cannot distinguish nullable reference type arguments.
            // Resolve the selected overload once per generated class, not on every call.
            foreach (var field in _parameterFields)
            {
                var method = field.Key;
                string owner = CSharpLang.TypeName(method.DeclaringType);
                string types = string.Join(", ", method.GetParameters().Select(p => $"typeof({CSharpLang.TypeName(p.ParameterType)})"));
                writer.SOL().Append($"private static readonly global::System.Reflection.ParameterInfo[] {field.Value} = ")
                    .Append($"typeof({owner}).GetMethod({CSharpLang.String(method.Name)}, new global::System.Type[] {{ {types} }}).GetParameters();")
                    .EOL();
            }
        }
        return EndBlock(buffer, writer, false);
    }

    private void Compile(CSharpWriter writer, Steps steps)
    {
        FunctionCall[] calls = steps.Calls;
        for (int i = 0; i < calls.Length; ++i)
        {
            writer.SOL();
            writer.Local(ResultVar(i), CSharpLang.Types.Var, isArray: false, assign: true);
            Compile(writer, calls[i], false);
            _resultTypes.Add(_apiTypeInfo[calls[i].Name].Method.ReturnType);
        }
        if (!steps.Calls.IsNullOrEmpty())
        {
            writer.Return(ResultVar(steps.Calls.Length - 1));
        }
    }

    private string Compile(FunctionCall function, bool inline = true)
    {
        var (sw, writer) = BeginBlock();
        {
            Compile(writer, function, inline);
        }
        return EndBlock(sw, writer, false);
    }

    private void Compile(CSharpWriter writer, FunctionCall function, bool inline)
    {
        var apiInfo = _apiTypeInfo[function.Name];
        UsedMethods.Add(apiInfo);
        writer.BeginMethodCall(ApiVarName, function.Name);
        {
            CompileArgs(writer, function, apiInfo.Params);
        }
        writer.EndMethodCall(inline);
    }

    private void CompileArgs(CSharpWriter writer, FunctionCall function, ParameterInfo[] paramsInfo)
    {
        Expression[] expressions = function.Args;
        if (paramsInfo.Length != expressions.Length)
        {
            ProgramException.ThrowArgCountMismatch(function, paramsInfo.Length, expressions.Length);
        }

        for (int i = 0; i < expressions.Length; ++i)
        {
            if (i > 0) { writer.ArgSep(); }
            var parameter = paramsInfo[i];
            string argument = CompileArgument(expressions[i], parameter.ParameterType, out bool bind);
            if (bind)
            {
                var method = (MethodInfo)parameter.Member;
                if (!_parameterFields.TryGetValue(method, out var field))
                {
                    field = "parameters" + _parameterFields.Count;
                    _parameterFields.Add(method, field);
                }
                string target = CSharpLang.TypeName(parameter.ParameterType);
                argument = $"({target}){CSharpLang.TypeName(typeof(Api))}.{nameof(Api.BindArgument)}({field}[{i}], (object)({argument}))";
            }
            writer.Append(argument);
        }
    }

    private string CompileArgument(Expression expression, Type type, out bool bind)
    {
        switch (type.BindingFor(expression, out var element))
        {
            case ArgumentBinding.Json:
                bind = true;
                string node = CompileJsonNode(expression);
                return expression is ValueExpr ? $"(JsonNode)({node})" : node;
            case ArgumentBinding.Collection:
                bind = true;
                string items = string.Join(", ", ((ArrayExpr)expression).Value.Select(item => CompileArgument(item, element, out _)));
                return $"new object[] {{ {items} }}";
            default:
                var result = ResultType(expression);
                bind = type.NeedsBinding(expression, result ?? expression.Type);
                return type.NeedsDeclaredJson(result) ? CompileJsonNode(expression) : Compile(expression);
        }
    }

    private string Compile(Expression expr)
    {
        switch (expr)
        {
            default:
                throw new NotSupportedException();

            case FunctionCall call:
                return Compile(call);

            case ResultReference result:
                return Compile(result);

            case ValueExpr value:
                return Compile(value);

            case ArrayExpr array:
                return $"new object[] {{ {string.Join(", ", array.Value.Select(item => Compile(item)))} }}";

            case ObjectExpr obj:
                return Compile(obj);
        }
    }

    private string Compile(ValueExpr expr)
    {
        switch (expr.Value.ValueKind)
        {
            default:
                throw new ProgramException(ProgramException.ErrorCode.JsonValueTypeNotSupported, $"{expr.Value.ValueKind}");
            case JsonValueKind.Null:
                return "null";
            case JsonValueKind.True:
                return CSharpLang.Types.True;
            case JsonValueKind.False:
                return CSharpLang.Types.False;
            case JsonValueKind.String:
                return CSharpLang.String(expr.Value.GetString());
            case JsonValueKind.Number:
                return CSharpLang.Double(expr.Value.GetDouble());
        }
    }

    private string Compile(ResultReference resultRef)
    {
        if (resultRef.Ref >= _resultTypes.Count)
        {
            ProgramException.ThrowInvalidResultRef(resultRef.Ref, _resultTypes.Count);
        }
        return ResultVar(resultRef.Ref);
    }

    /// <summary>
    /// Object Expressions are compiled into a factory method
    /// </summary>
    /// <param name="objectExpr"></param>
    /// <returns>A call to the factory method</returns>
    private string Compile(ObjectExpr objectExpr)
    {
        ++_objectId;
        string jsonObj = "jsonObj";
        string methodName = "NewJsonObject_" + _objectId;
        var (buffer, writer) = BeginBlock();
        {
            writer.SOL().Append(nameof(JsonObject)).Space().Append(methodName).LParan().RParan().EOL();
            writer.BeginMethodBody();
            {
                writer.SOL();
                writer.Local(jsonObj, nameof(JsonObject), false, true).New(nameof(JsonObject)).Semicolon().EOL();
                foreach (var property in objectExpr.Value)
                {
                    writer.SOL();
                    writer.BeginMethodCall(jsonObj, "Add");
                    writer.Literal(property.Key).ArgSep().Append(CompileJsonNode(property.Value));
                    writer.EndMethodCall();
                }
                writer.Return(jsonObj);
            }
            writer.EndMethodBody();
        }
        EndBlock(buffer, writer);
        //
        // Emit a call to the method
        //
        return methodName + "()";
    }

    private string CompileJsonNode(Expression expression)
    {
        if (expression is ValueExpr { ValueType: JsonValueKind.Number } number)
        {
            return $"JsonNode.Parse({CSharpLang.String(number.Value.GetRawText())})";
        }
        if (expression is ArrayExpr array)
        {
            string items = string.Join(", ", array.Value.Select(CompileJsonNode));
            return $"new JsonArray(new JsonNode[] {{ {items} }})";
        }
        string value = Compile(expression);
        Type? resultType = ResultType(expression);
        if (resultType is null || resultType.IsConvertibleToJsonNode())
        {
            return value;
        }
        // Inferred T preserves the API's declared type for both calls and step variables.
        string input = resultType.UseDeclaredContract() ? value : $"(object)({value})";
        return $"JsonSerializer.SerializeToNode({input}, {ArgumentOptions})";
    }

    private Type? ResultType(Expression expression) => expression switch
    {
        FunctionCall call => _apiTypeInfo[call.Name].Method.ReturnType,
        ResultReference reference => _resultTypes[reference.Ref],
        _ => null
    };

    private string ResultVar(int resultNumber) => ResultVarPrefix + (resultNumber + 1);

    private (StringWriter, CSharpWriter) BeginBlock()
    {
        var sw = new StringWriter();
        var writer = new CSharpWriter(sw);
        for (int i = 0; i < _minIndent; ++i)
        {
            writer.PushIndent();
        }
        return (sw, writer);
    }

    private string EndBlock(StringWriter sw, CSharpWriter writer, bool emit = true)
    {
        string codeBlock = sw.ToString();
        if (emit)
        {
            _blocks.Add(codeBlock);
        }
        return codeBlock;
    }

    public static string GenerateCode(Program program, Type apiType)
    {
        return new CSharpProgramTranspiler(apiType).Compile(program);
    }
}

