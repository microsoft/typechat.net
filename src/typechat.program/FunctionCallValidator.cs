// Copyright (c) Microsoft. All rights reserved.

namespace Microsoft.TypeChat;

/// <summary>
/// A simple and fast program validator that ensures that any function calls
/// are to actual APIs with the parameter types that match
/// </summary>
public class FunctionCallValidator<TApi> : ProgramVisitor, IProgramValidator
{
    private readonly Api<TApi> _api;
    private readonly List<Type> _results = new();

    public FunctionCallValidator(Api<TApi> api)
        : base()
    {
        _api = api;
    }

    /// <summary>
    /// Validate the program
    /// If successful, returns Result.Success
    /// Else returns Result with Success false, along with a diagnostic message
    /// Currently, the validator stops when it hits its first error.
    /// Future versions will support collecting all diagnostics before returning
    /// </summary>
    /// <param name="program">program to validate</param>
    /// <returns></returns>
    public Result<Program> ValidateProgram(Program program)
    {
        try
        {
            new ArgumentLiteralValidator(_api.TypeInfo).Visit(program);
            Visit(program);
            return program;
        }
        catch (Exception ex)
        {
            return Result<Program>.Error(program, ex.Message);
        }
    }

    protected override void VisitSteps(Steps steps)
    {
        _results.Clear();
        base.VisitSteps(steps);
    }

    protected override void VisitStep(FunctionCall function, int stepNumber)
    {
        base.VisitStep(function, stepNumber);
        _results.Add(ResultType(function));
    }

    private Type ResultType(FunctionCall call)
    {
        Type type = _api.TypeInfo[call.Name].Method.ReturnType;
        return type.IsTask() ? type.GetGenericType() ?? typeof(void) : type;
    }

    protected override void VisitFunction(FunctionCall functionCall)
    {
        try
        {
            // Verify function exists
            ApiMethod method = _api.TypeInfo[functionCall.Name];
            // Verify that parameter counts etc match
            ValidateArgs(functionCall, method, functionCall.Args);
            // Continue visiting to handle any nested calls
            base.VisitFunction(functionCall);
            return;
        }
        catch (ProgramException)
        {
            throw;
        }
        catch { }
        ProgramException.ThrowFunctionNotFound(functionCall.Name);
    }

    private void ValidateArgs(FunctionCall call, ApiMethod methodInfo, Expression[] args)
    {
        int expectedCount = (methodInfo.Params is not null) ? methodInfo.Params.Length : 0;
        int actualCount = (args is not null) ? args.Length : 0;
        if (actualCount != expectedCount)
        {
            ProgramException.ThrowArgCountMismatch(call, expectedCount, actualCount);
        }
        for (int i = 0; i < args.Length; ++i)
        {
            var parameter = methodInfo.Params[i];
            if (args[i] is ResultReference reference && reference.Ref >= _results.Count)
            {
                ProgramException.ThrowInvalidResultRef(reference.Ref, _results.Count);
            }
            Type? result = args[i] switch
            {
                ResultReference previous => _results[previous.Ref],
                FunctionCall nested => ResultType(nested),
                _ => null
            };
            if (result is not null ? !parameter.ParameterType.IsAssignableFrom(result) : !parameter.IsMatchingType(args[i]))
            {
                ProgramException.ThrowTypeMismatch(call, parameter, result ?? args[i].Type);
            }
        }
    }
}
