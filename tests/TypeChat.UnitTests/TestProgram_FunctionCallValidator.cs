// Copyright (c) Microsoft. All rights reserved.

namespace Microsoft.TypeChat.Tests;

public class TestProgram_FunctionCallValidator : ProgramTest
{
    private sealed class InterleavedValidator(Api<IEntryProgram> api) : FunctionCallValidator<IEntryProgram>(api)
    {
        public TaskCompletionSource Paused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Resume { get; } = new();

        protected override void VisitStep(FunctionCall function, int stepNumber)
        {
            if (stepNumber == 1)
            {
                Paused.SetResult();
                if (!Resume.Wait(TimeSpan.FromSeconds(10)))
                {
                    throw new TimeoutException();
                }
            }
            base.VisitStep(function, stepNumber);
        }
    }

    [Fact]
    public async Task ConcurrentValidationKeepsStepTypesLocalToTheProgram()
    {
        var validator = new InterleavedValidator(new Api<IEntryProgram>(new object()));
        using var resume = validator.Resume;
        using var first = Json.Parse<Program>("""
            {"@steps":[{"@func":"Inspect","@args":[{}]},{"@func":"Inspect","@args":[{"@ref":0}]}]}
            """);
        using var second = Json.Parse<Program>("""{"@steps":[{"@func":"GetDetail"}]}""");
        var pending = Task.Run(() => validator.ValidateProgram(first));
        try
        {
            await validator.Paused.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(validator.ValidateProgram(second).Success);
        }
        finally
        {
            resume.Set();
        }
        var result = await pending;
        Assert.True(result.Success, result.Message);
    }

    [Theory]
    [MemberData(nameof(GetMathPrograms))]
    public void Test_Math(string source, double expectedResult)
    {
        Program program = Json.Parse<Program>(source);
        FunctionCallValidator<IMathAPI> validator = new FunctionCallValidator<IMathAPI>(MathAPI.Default);
        validator.ValidateProgram(program);
    }

    [Theory]
    [MemberData(nameof(GetMathProgramsFail))]
    public void TestMath_CompileFail(string source, double expectedResults)
    {
        Program program = Json.Parse<Program>(source);
        FunctionCallValidator<IMathAPI> validator = new FunctionCallValidator<IMathAPI>(MathAPI.Default);
        Assert.False(validator.ValidateProgram(program).Success);
    }

    [Theory]
    [MemberData(nameof(GetObjectPrograms))]
    public void Test_Object(string source, string expectedResults)
    {
        Program program = Json.Parse<Program>(source);
        FunctionCallValidator<IPersonApi> validator = new FunctionCallValidator<IPersonApi>(PersonAPI.Default);
        validator.ValidateProgram(program);
    }
}
