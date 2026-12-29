// Copyright (c) Microsoft. All rights reserved.

using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Microsoft.TypeChat.CSharp;

namespace Microsoft.TypeChat.Tests;

public class ProgramEntry
{
    [JsonPropertyName("memo")]
    public string? Memo { get; set; } = "initial";
    public string? Omitted { get; set; } = "initial";
    [JsonRequired] public int? Count { get; set; } = 1;
    public int? Revision = 1;
    public int?[] Scores { get; set; }
    public string?[] Tags { get; set; }
    public Dictionary<string, string?> Labels { get; set; }
    public List<string> Names { get; set; }
    public int Id { get; set; }
    public string Title { get; set; } = "title";
    [Required] public string? Category { get; set; } = "category";
}

public interface IEntryProgram
{
    ProgramEntry Read(ProgramEntry entry);
}

public class TestNullableProgram
{
    private sealed class EntryProgram : IEntryProgram
    {
        public int Calls { get; private set; }

        public ProgramEntry Read(ProgramEntry entry)
        {
            Calls++;
            return entry;
        }
    }

    private const string Source = """
        {"@steps":[{"@func":"Read","@args":[{
            "memo":null,"Count":null,"Revision":null,"Scores":[2,null,4],"Tags":[],"Labels":{"a":"value","b":null}
        }]}]}
        """;

    private static void CheckEntry(ProgramEntry entry)
    {
        Assert.Null(entry.Memo);
        Assert.Equal("initial", entry.Omitted);
        Assert.Null(entry.Count);
        Assert.Null(entry.Revision);
        Assert.Equal(new int?[] { 2, null, 4 }, entry.Scores);
        Assert.Empty(entry.Tags);
        Assert.Equal("value", entry.Labels["a"]);
        Assert.Null(entry.Labels["b"]);
    }

    [Fact]
    public async Task InterpretersPreserveExplicitNullsAndOmissions()
    {
        using var program = Json.Parse<Program>(Source);
        var api = new Api<IEntryProgram>(new EntryProgram());
        CheckEntry((ProgramEntry)program.Run(api));
        CheckEntry((ProgramEntry)await program.RunAsync(api));
    }

    [Fact]
    public void ExpressionCompilerPreservesExplicitNullsAndOmissions()
    {
        var api = new Api<IEntryProgram>(new EntryProgram());
        var result = new ProgramValidator<IEntryProgram>(api).Validate(Source);
        Assert.True(result.Success, result.Message);
        using var program = result.Value;
        CheckEntry((ProgramEntry)program.Run(api));
        CheckEntry((ProgramEntry)program.Run(api));
    }

    [Fact]
    public void CSharpCompilerPreservesExplicitNullsAndOmissions()
    {
        using var program = Json.Parse<Program>(Source);
        var result = CSharpProgramCompiler.Compile(program, typeof(IEntryProgram));
        Assert.True(result.Success, result.Message);
        CheckEntry((ProgramEntry)result.Value.Run(new EntryProgram()));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{"Count":1,"Id":null}""")]
    [InlineData("""{"Count":1,"Title":null}""")]
    [InlineData("""{"Count":1,"Category":null}""")]
    [InlineData("""{"Count":1,"Unknown":null}""")]
    [InlineData("""{"Count":1,"Names":["value",null]}""")]
    public async Task InvalidNullsAreRejectedBeforeCallingTheApi(string argument)
    {
        var implementation = new EntryProgram();
        var api = new Api<IEntryProgram>(implementation);
        using var program = Json.Parse<Program>("{\"@steps\":[{\"@func\":\"Read\",\"@args\":[" + argument + "]}]}");
        Assert.False(new ProgramValidator<IEntryProgram>(api).ValidateProgram(program).Success);
        Assert.Throws<ProgramException>(() => program.Run(api));
        await Assert.ThrowsAsync<ProgramException>(() => program.RunAsync(api));
        Assert.Throws<ProgramException>(() => CSharpProgramTranspiler.GenerateCode(program, api.Type));
        Assert.Equal(0, implementation.Calls);
    }
}
