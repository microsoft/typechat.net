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
    private const string ArgumentOptions = "new JsonSerializerOptions { IncludeFields = true }";
    private static readonly string[] s_standardNamespaces = new[] { "System", "System.Text", "System.Text.Json", "System.Text.Json.Nodes" };

    private readonly Type _apiType;
    private readonly ApiTypeInfo _apiTypeInfo;
    private readonly List<string> _namespaces;
    private string _className;
    private readonly List<string> _blocks;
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

    public IList<string> Namespaces => _namespaces;

    /// <summary>
    /// Transpiles the program to C#
    /// </summary>
    /// <param name="program"></param>
    /// <returns>Program source code</returns>
    public string Compile(Program program)
    {
        ArgumentVerify.ThrowIfNull(program, nameof(program));

        new ObjectNullValidator(_apiTypeInfo).Visit(program);
        Clear();
        var (buffer, writer) = BeginBlock();
        {
            _minIndent = 1;
            writer.Using(_namespaces);
            writer.Using(_apiType.Namespace);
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
        writer.BeginMethodCall(ApiVarName, function.Name);
        {
            CompileArgs(writer, function, apiInfo.Params);
        }
        writer.EndMethodCall(inline);
    }

    private void CompileArgs(CSharpWriter writer, FunctionCall function, ParameterInfo[] paramsInfo)
    {
        Expression[] expressions = function.Args;
        if (expressions.IsNullOrEmpty())
        {
            return;
        }
        if (paramsInfo.Length != expressions.Length)
        {
            ProgramException.ThrowArgCountMismatch(function, paramsInfo.Length, expressions.Length);
        }

        for (int i = 0; i < expressions.Length; ++i)
        {
            ParameterInfo param = paramsInfo[i];

            if (i > 0) { writer.ArgSep(); }
            switch (expressions[i])
            {
                default:
                    writer.Append(Compile(expressions[i]));
                    break;

                case ArrayExpr arrayExpr:
                    writer.Append(Compile(arrayExpr, param.ParameterType.GetElementType()));
                    break;

                case ObjectExpr objExpr:
                    var jsonObjExpr = Compile(objExpr);
                    if (!param.CanBeDeserialized())
                    {
                        // Can't deserialize an object to a primitive type
                        ProgramException.ThrowTypeMismatch(function, param, objExpr.Type);
                    }
                    CastFromJsonObject(writer, jsonObjExpr, paramsInfo[i].ParameterType);
                    break;
            }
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
                return Compile(array, null);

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
        return ResultVar(resultRef.Ref);
    }

    private string Compile(ArrayExpr arrayExpr, Type? itemType)
    {
        var (sw, writer) = BeginBlock();
        writer.BeginArray(itemType?.Name ?? CSharpLang.Types.Dynamic);
        for (int i = 0; i < arrayExpr.Value.Length; ++i)
        {
            if (i > 0) { writer.ArgSep(); }
            var item = arrayExpr.Value[i];
            if (item is ArrayExpr array && itemType?.IsArray == true)
            {
                writer.Append(Compile(array, itemType.GetElementType()));
            }
            else if (item is ObjectExpr obj && itemType is not null)
            {
                CastFromJsonObject(writer, Compile(obj), itemType);
            }
            else
            {
                writer.Append(Compile(item));
            }
        }
        writer.EndArray();
        return EndBlock(sw, writer, false);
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
                    switch (property.Value)
                    {
                        default:
                            break;

                        case FunctionCall call:
                            AddJsonProperty(
                                writer,
                                jsonObj,
                                property.Key,
                                Compile(call),
                                _apiTypeInfo[call.Name].ReturnType.ParameterType
                            );
                            break;

                        case ResultReference reference:
                            AddJsonProperty(writer, jsonObj, property.Key, Compile(reference), typeof(object));
                            break;

                        case ValueExpr value:
                            AddJsonProperty(writer, jsonObj, property.Key, Compile(value), value.Type);
                            break;

                        case ArrayExpr array:
                            AddJsonProperty(writer, jsonObj, property.Key, Compile(array), typeof(Array));
                            break;

                        case ObjectExpr obj:
                            AddJsonProperty(writer, jsonObj, property.Key, Compile(obj));
                            break;
                    }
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

    private void AddJsonProperty(CSharpWriter writer, string jsonObj, string key, string value, Type? valueType = null)
    {
        writer.SOL();
        writer.BeginMethodCall(jsonObj, "Add");
        {
            writer.Literal(key).ArgSep();
            if (valueType is not null)
            {
                if (valueType.IsString() ||
                    valueType.IsPrimitive)
                {
                    writer.Append(value);
                }
                else
                {
                    //
                    // Direct cast not available. Serialize to JsonNode first
                    //
                    writer.StaticCall("JsonSerializer.SerializeToNode<object>", value, ArgumentOptions);
                }
            }
            else
            {
                writer.Append(value);
            }
        }
        writer.EndMethodCall();
    }

    private void CastFromJsonObject(CSharpWriter writer, string jsonObj, Type type)
    {
        if (type.IsJsonObject())
        {
            writer.Append(jsonObj);
        }
        else
        {
            string targetType = type.Name;
            writer.Cast(targetType);
            writer.StaticCall("JsonSerializer.Deserialize", jsonObj, CSharpLang.TypeOf(targetType), ArgumentOptions);
        }
    }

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

