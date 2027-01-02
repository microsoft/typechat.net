// Copyright (c) Microsoft. All rights reserved.

using Microsoft.TypeChat.CSharp;

namespace Microsoft.TypeChat.Tests;

public class TestProgramCSharp : ProgramTest
{
    public record Item(string Text);

    public class Container<T>
    {
        public record Entry<U>(T Key, U Value);
    }

    public interface INestedApi
    {
        string Save(Item[] items, Container<int>.Entry<Name>[] entries);
    }

    private sealed class NestedApi : INestedApi
    {
        public string Save(Item[] items, Container<int>.Entry<Name>[] entries) =>
            $"{items[0].Text} {entries[0].Key}: {entries[0].Value.FirstName}";
    }

    [Fact]
    public void LateRegistrationCannotEmitAnUnawaitedCall()
    {
        var methods = new ApiTypeInfo();
        var transpiler = new CSharpProgramTranspiler(typeof(IAsyncService), methods);
        methods.Add(typeof(IAsyncService).GetMethod(nameof(IAsyncService.Transform)));
        using var program = Json.Parse<Program>("""
            {"@steps":[{"@func":"Transform","@args":["first"]},{"@func":"Transform","@args":[{"@ref":0}]}]}
            """);
        Assert.Throws<NotSupportedException>(() => transpiler.Compile(program));
    }

    public interface IDynamicApi
    {
        dynamic Value();
        object Echo(object value);
    }

    private sealed class DynamicApi : IDynamicApi
    {
        public dynamic Value() => 42;
        public object Echo(object value) => value;
    }

    [Fact]
    public void DynamicResultsDoNotRequireRuntimeOverloadResolution()
    {
        using var program = Json.Parse<Program>("""
            {"@steps":[{"@func":"Value"},{"@func":"Echo","@args":[{"@ref":0}]}]}
            """);
        var compiled = CSharpProgramCompiler.Compile(program, typeof(IDynamicApi));
        Assert.True(compiled.Success, compiled.Message);
        Assert.Equal(42, (int)compiled.Value.Run(new DynamicApi()));
    }

    [Fact]
    public void CompileNestedAndConstructedElementTypes()
    {
        using var program = Json.Parse<Program>("""
            {"@steps":[{"@func":"Save","@args":[
                [{"Text":"Item"}], [{"Key":7,"Value":{"FirstName":"Ada"}}]
            ]}]}
            """);
        var compiled = CSharpProgramCompiler.Compile(program, typeof(INestedApi));
        Assert.True(compiled.Success, compiled.Message);
        Assert.Equal("Item 7: Ada", (string)compiled.Value.Run(new NestedApi()));
    }

    public sealed class MixedRankApi
    {
        public int[,][] MatrixOfRows() => new int[1, 1][] { { [7, 11] } };
        public int[][,] RowOfMatrices() => [new int[,] { { 13, 17 } }];
        public int Sum(int[,][] matrix, int[][,] row) => matrix[0, 0][1] + row[0][0, 1];
    }

    [Fact]
    public void MixedArrayRanksRetainTheirOrderInGeneratedCalls()
    {
        using var program = Json.Parse<Program>("""
            {"@steps":[
                {"@func":"MatrixOfRows"},
                {"@func":"Sum","@args":[{"@ref":0},{"@func":"RowOfMatrices"}]}
            ]}
            """);
        var compiled = CSharpProgramCompiler.Compile(program, typeof(MixedRankApi));
        Assert.True(compiled.Success, compiled.Message);
        Assert.Equal(28, (int)compiled.Value.Run(new MixedRankApi()));
    }

    // The constraint is in TypeChat.TestLib, not the assembly declaring this API.
    public sealed class Customer : Person { }
    public sealed class Envelope<T> where T : Person
    {
        public T Value { get; set; }
    }

    public sealed class ConstrainedApi
    {
        public int Age(Envelope<Customer> customer) => customer.Value.Age;
    }

    [Fact]
    public void ConstructedSignatureReferencesItsExternalConstraint()
    {
        using var program = Json.Parse<Program>("""
            {"@steps":[{"@func":"Age","@args":[{"Value":{"Age":32}}]}]}
            """);
        var compiled = CSharpProgramCompiler.Compile(program, typeof(ConstrainedApi));
        Assert.True(compiled.Success, compiled.Message);
        Assert.Equal(32, (int)compiled.Value.Run(new ConstrainedApi()));
    }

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
