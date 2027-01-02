// Copyright (c) Microsoft. All rights reserved.

namespace Microsoft.TypeChat;

/// <summary>
/// Evaluates a JSON program using a simple lightweight interpreter.
/// This class is stateful.
/// For multiple threads, use multiple interpreters: interpreters are extremely lightweight
/// Function calls in the program are passed to the handler callback function for dispatch.
/// </summary>
public class ProgramInterpreter
{
    private static readonly dynamic[] s_emptyArray = new dynamic[0];

    private readonly List<(dynamic Value, Type? Type)> _results;
    private ApiTypeInfo? _api;
    private Func<string, dynamic[], dynamic>? _callHandler;
    private Func<string, dynamic[], Task<dynamic>>? _callHandlerAsync;

    /// <summary>
    /// Create an interpreter
    /// </summary>
    public ProgramInterpreter()
    {
        _results = new();
    }

    /// <summary>
    /// Runs the given program by evaluating each node in the Program AST
    /// Evaluates any FunctionCalls by invoking the callHandler callback
    /// </summary>
    /// <param name="program">program to run</param>
    /// <param name="callHandler">handler that will actually make function calls</param>
    /// <returns>Result of running the program</returns>
    public dynamic? Run(Program program, Func<string, dynamic[], dynamic> callHandler)
    {
        ArgumentVerify.ThrowIfNull(program, nameof(program));
        ArgumentVerify.ThrowIfNull(callHandler, nameof(callHandler));

        Initialize(program, callHandler.Target as Api, allowAsync: false);

        _callHandler = callHandler;
        Steps steps = program.Steps;
        for (int i = 0; i < steps.Calls.Length; ++i)
        {
            FunctionCall call = steps.Calls[i];
            dynamic result = Eval(call);
            _results.Add((result, ResultType(call)));
        }
        return GetResult();
    }

    /// <summary>
    /// Asynchronously run the given program by evaluating each node in the Program AST
    /// Evaluates any FunctionCalls by invoking the callHandler callback
    /// </summary>
    /// <param name="program">program to run</param>
    /// <param name="callHandlerAsync">handler that will actually make function calls</param>
    /// <returns>Result of running the program</returns>
    public async Task<dynamic?> RunAsync(Program program, Func<string, dynamic[], Task<dynamic>> callHandlerAsync)
    {
        ArgumentVerify.ThrowIfNull(program, nameof(program));
        ArgumentVerify.ThrowIfNull(callHandlerAsync, nameof(callHandlerAsync));

        Initialize(program, callHandlerAsync.Target as Api, allowAsync: true);
        _callHandlerAsync = callHandlerAsync;

        Steps steps = program.Steps;
        for (int i = 0; i < steps.Calls.Length; ++i)
        {
            FunctionCall call = steps.Calls[i];
            dynamic result = await EvalAsync(call).ConfigureAwait(false);
            _results.Add((result, ResultType(call)));
        }
        return GetResult();
    }

    private void Initialize(Program program, Api? api, bool allowAsync)
    {
        _api = api?.TypeInfo;
        new ArgumentLiteralValidator(_api, allowAsync).Visit(program);
        _results.Clear();
        _callHandler = null;
        _callHandlerAsync = null;
    }

    private dynamic? GetResult()
    {
        dynamic? result = (_results.Count > 0) ? _results[_results.Count - 1].Value : null;
        return result;
    }

    private Type? ResultType(FunctionCall call)
    {
        var type = _api?.Get(call.Name)?.Method.ReturnType;
        return _callHandlerAsync is not null && type?.IsTask() == true ? type.GetGenericType() : type;
    }

    private Type? ResultType(Expression expression) => expression switch
    {
        FunctionCall call => ResultType(call),
        ResultReference reference => _results[reference.Ref].Type,
        _ => null
    };

    private dynamic Eval(FunctionCall call)
    {
        dynamic[] args = BindArguments(call, Eval(call.Args));
        dynamic result = _callHandler(call.Name, args);
        return result;
    }

    private async Task<dynamic> EvalAsync(FunctionCall call)
    {
        dynamic[] args = BindArguments(call, await EvalAsync(call.Args).ConfigureAwait(false));
        return await _callHandlerAsync(call.Name, args);
    }

    private dynamic[] BindArguments(FunctionCall call, dynamic[] args)
    {
        var parameters = _api?.Get(call.Name)?.Params;
        if (parameters is not null && parameters.Length == args.Length)
        {
            for (int i = 0; i < args.Length; ++i)
            {
                var value = PrepareArgument(call.Args[i], (object?)args[i], parameters[i].ParameterType);
                args[i] = Api.BindArgument(parameters[i], value);
            }
        }
        return args;
    }

    private object? PrepareArgument(Expression expression, object? value, Type type)
    {
        switch (type.BindingFor(expression, out var element))
        {
            case ArgumentBinding.Json:
                return ToJsonNode(expression, value);
            case ArgumentBinding.Collection:
                var array = (ArrayExpr)expression;
                var items = (object?[])value;
                for (int i = 0; i < items.Length; i++)
                {
                    items[i] = PrepareArgument(array.Value[i], items[i], element);
                }
                return items;
            default:
                var result = ResultType(expression);
                return type.NeedsDeclaredJson(result) ? JsonNodeEx.ToJsonNode(value, result) : value;
        }
    }

    private dynamic Eval(Expression expr)
    {
        switch (expr)
        {
            default:
                break;

            case FunctionCall call:
                return Eval(call);

            case ResultReference result:
                return Eval(result);

            case ValueExpr value:
                return Eval(value);

            case ArrayExpr array:
                return Eval(array);

            case ObjectExpr obj:
                return Eval(obj);
        }

        return null;
    }

    private async Task<dynamic> EvalAsync(Expression expr)
    {
        switch (expr)
        {
            default:
                break;

            case FunctionCall call:
                return await EvalAsync(call).ConfigureAwait(false);

            case ResultReference result:
                return Eval(result);

            case ValueExpr value:
                return Eval(value);

            case ArrayExpr array:
                return await EvalAsync(array).ConfigureAwait(false);

            case ObjectExpr obj:
                return await EvalAsync(obj).ConfigureAwait(false);
        }

        return null;
    }

    private dynamic[] Eval(Expression[] expressions)
    {
        if (expressions.Length == 0)
        {
            return s_emptyArray;
        }

        dynamic[] args = new dynamic[expressions.Length];
        for (int i = 0; i < expressions.Length; ++i)
        {
            args[i] = Eval(expressions[i]);
        }
        return args;
    }

    private async Task<dynamic[]> EvalAsync(Expression[] expressions)
    {
        if (expressions.Length == 0)
        {
            return s_emptyArray;
        }

        dynamic[] args = new dynamic[expressions.Length];
        for (int i = 0; i < expressions.Length; ++i)
        {
            args[i] = await EvalAsync(expressions[i]);
        }
        return args;
    }

    private dynamic Eval(ValueExpr expr)
    {
        switch (expr.Value.ValueKind)
        {
            default:
                throw new ProgramException(ProgramException.ErrorCode.JsonValueTypeNotSupported, $"{expr.Value.ValueKind}");
            case JsonValueKind.Null:
                return null;
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.String:
                return expr.Value.GetString();
            case JsonValueKind.Number:
                return expr.Value.GetDouble();
        }
    }

    private dynamic[] Eval(ArrayExpr expr)
    {
        return Eval(expr.Value);
    }

    private Task<dynamic[]> EvalAsync(ArrayExpr expr)
    {
        return EvalAsync(expr.Value);
    }

    private JsonObject Eval(ObjectExpr expr)
    {
        JsonObject jsonObject = new JsonObject();
        foreach (var property in expr.Value)
        {
            object? result = Eval(property.Value);
            jsonObject.Add(property.Key, ToJsonNode(property.Value, result));
        }
        return jsonObject;
    }

    private async Task<JsonObject> EvalAsync(ObjectExpr expr)
    {
        JsonObject jsonObj = new JsonObject();
        foreach (var property in expr.Value)
        {
            object? result = await EvalAsync(property.Value).ConfigureAwait(false);
            jsonObj.Add(property.Key, ToJsonNode(property.Value, result));
        }
        return jsonObj;
    }

    private dynamic Eval(ResultReference expr)
    {
        if (expr.Ref >= _results.Count)
        {
            ProgramException.ThrowInvalidResultRef(expr.Ref, _results.Count);
        }
        return _results[expr.Ref].Value;
    }

    private JsonNode? ToJsonNode(Expression expression, object? value)
    {
        if (expression is ValueExpr { ValueType: JsonValueKind.Number } number)
        {
            return number.ToJsonNode();
        }
        if (expression is ObjectExpr)
        {
            // A literal was just built for this use, unlike a callback result.
            return (JsonObject)value;
        }
        if (expression is ArrayExpr array && value is object[] items)
        {
            var nodes = new JsonArray();
            for (int i = 0; i < items.Length; ++i)
            {
                nodes.Add(ToJsonNode(array.Value[i], items[i]));
            }
            return nodes;
        }
        return JsonNodeEx.ToJsonNode(value, ResultType(expression));
    }

    /// <summary>
    /// obj can be one of:
    /// - dynamic[]  (returned by ArrayExpr)
    /// - dynamic (returned by valueExpr and ResultReference)
    /// - JsonObject (returned by ObjectExpr)
    ///
    /// dynamic[] must be converted to a JsonArray
    /// </summary>
    /// <param name="obj">obj to convert</param>
    /// <returns></returns>
    public static JsonNode ToJsonNode(dynamic obj) => JsonNodeEx.ToJsonNode(obj);
}
