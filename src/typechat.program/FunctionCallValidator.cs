// Copyright (c) Microsoft. All rights reserved.

namespace Microsoft.TypeChat;

/// <summary>
/// A simple and fast program validator that ensures that any function calls
/// are to actual APIs with the parameter types that match
/// </summary>
public class FunctionCallValidator<TApi> : ProgramVisitor, IProgramValidator
{
    private readonly Api<TApi> _api;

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
        // Each validation owns its step and result state, even on a shared translator.
        new ArgumentLiteralValidator(_api.TypeInfo).ValidateSteps(steps);
        base.VisitSteps(steps);
    }
}
