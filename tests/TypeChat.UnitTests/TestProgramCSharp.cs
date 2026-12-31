// Copyright (c) Microsoft. All rights reserved.

using Microsoft.TypeChat.CSharp;

namespace Microsoft.TypeChat.Tests;

public class TestProgramCSharp : ProgramTest
{
    [Theory]
    [MemberData(nameof(GetMathPrograms))]
    public void TestMath(string source, double expectedResult)
    {
        Program program = Json.Parse<Program>(source);
        Api<IMathAPI> api = new MathAPI();
        string code = CSharpProgramTranspiler.GenerateCode(program, api.Type);
        var lines = code.Lines();
        ValidateCode(lines);

        Result<ProgramAssembly> result = CSharpProgramCompiler.Compile(program, api.Type);
        Assert.True(result.Success);

        double mathResult = result.Value.Run(api.Implementation);
        Assert.Equal(expectedResult, mathResult);
    }

    [Theory]
    [MemberData(nameof(GetObjectPrograms))]
    public void TestObject(string source, string expectedResult)
    {
        Program program = Json.Parse<Program>(source);
        Api<IPersonApi> api = new PersonAPI();
        string code = CSharpProgramTranspiler.GenerateCode(program, api.Type);
        var lines = code.Lines();
        ValidateCode(lines);

        Result<ProgramAssembly> result = CSharpProgramCompiler.Compile(program, api.Type);
        Assert.True(result.Success);

        dynamic objResult = result.Value.Run(api.Implementation);
        ValidateResult(objResult, expectedResult);
    }

    [Theory]
    [MemberData(nameof(GetStringPrograms))]
    public void TestString(string source, string expectedResult)
    {
        Program program = Json.Parse<Program>(source);
        Api<IStringAPI> api = new TextApis();
        string code = CSharpProgramTranspiler.GenerateCode(program, api.Type);
        var lines = code.Lines();
        ValidateCode(lines);

        Result<ProgramAssembly> result = CSharpProgramCompiler.Compile(program, api.Type);
        Assert.True(result.Success);

        dynamic objResult = result.Value.Run(api.Implementation);
        Assert.Equal(objResult, expectedResult);
    }

    [Theory]
    [InlineData("quote \"here\"")]
    [InlineData("C:\\temp\\new\\file.txt")]
    [InlineData("backslash and quote: \\\"")]
    [InlineData("line1\r\nline2\t\b\f\0\v\a")]
    [InlineData("\u0085\u2028\u2029")]
    public void TestString_EscapesValuesAndObjectKeys(string value)
    {
        string literal = Json.Stringify(value);
        string source = $$"""
            {
              "@steps": [
                {
                  "@func": "concat",
                  "@args": [[{{literal}}, { {{literal}}: {{literal}} }]]
                }
              ]
            }
            """;

        Api<IStringAPI> api = TextApis.Default;
        var validator = new ProgramValidator<IStringAPI>(api);
        Result<Program> validated = validator.Validate(source);
        Assert.True(validated.Success, validated.Message);

        Result<ProgramAssembly> compiled = CSharpProgramCompiler.Compile(validated.Value, api.Type);
        Assert.True(compiled.Success, compiled.Message);

        string actual = compiled.Value.Run(api.Implementation);
        Assert.Equal($"{value}({value}, {value})", actual);
    }

    [Theory]
    [MemberData(nameof(GetMathProgramsFail))]
    public void TestMath_CompileFail(string source, double expectedResults)
    {
        Program program = Json.Parse<Program>(source);
        Api<IMathAPI> api = MathAPI.Default;
        bool success = true;
        try
        {
            var result = CSharpProgramCompiler.Compile(program, api.Type);
            success = result.Success;
        }
        catch
        {
            success = false;
        }
        Assert.False(success);
    }

    [Theory]
    [MemberData(nameof(GetStringPrograms))]
    public void TestString_FailWrongApi(string source, string expectedResult)
    {
        // Try to compile against the wrong api
        Program program = Json.Parse<Program>(source);
        Api<IMathAPI> api = MathAPI.Default;
        Assert.ThrowsAny<Exception>(() => CSharpProgramTranspiler.GenerateCode(program, api.Type));
    }

    private void ValidateCode(IEnumerable<string> lines)
    {
        ValidateStandardUsings(lines);
    }

    private void ValidateStandardUsings(IEnumerable<string> lines)
    {
        Assert.True(lines.ContainsSubstring("using ", "System"));
    }
}
