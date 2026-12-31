// Copyright (c) Microsoft. All rights reserved.

using System.ComponentModel.DataAnnotations;
using System.Text.Json;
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

[JsonPolymorphic]
[JsonDerivedType(typeof(PizzaItem), "Pizza")]
public abstract class ProgramItem { }

public class PizzaItem : ProgramItem
{
    [JsonPropertyName("size")] public string? Size { get; set; } = "large";
    public int Quantity { get; set; } = 1;
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(NumberedItem), 7)]
public abstract class CustomItem { }

// Serializing as object would select this nearer base rather than the API's CustomItem.
[JsonPolymorphic(TypeDiscriminatorPropertyName = "alternateKind")]
[JsonDerivedType(typeof(NumberedItem), "numbered")]
public abstract class AlternateItem : CustomItem { }

public class NumberedItem : AlternateItem
{
    public int? Number { get; set; } = 1;
    public int Revision;
}

public class ProgramOrder
{
    public object Payload { get; set; }
    public JsonElement Data { get; set; }
    [JsonPropertyName("items")] public ProgramItem[] Items { get; set; }
    public CustomItem Detail { get; set; }
    public AlternateItem Alternate { get; set; }
    public CustomItem[] Details { get; set; }
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public List<string?>? Names { get; } = ["initial"];
    public List<string?> Unbound { get; } = [];
    public ProgramEntry Previous { get; set; }
    public ProgramEntry Current { get; set; }
}

public interface IEntryProgram
{
    ProgramEntry Read(ProgramEntry entry);
    ProgramEntry?[] Save(ProgramEntry?[] entries);
    ProgramEntry?[][] SaveRows(ProgramEntry?[][] rows);
    CustomItem GetDetail();
    ProgramOrder Order(ProgramOrder order);
}

public class TestNullableProgram
{
    private interface IAsyncEntryProgram
    {
        Task<CustomItem> GetDetail();
        ProgramOrder Order(ProgramOrder order);
    }

    private sealed class EntryProgram : IEntryProgram, IAsyncEntryProgram
    {
        public int Calls { get; private set; }

        public ProgramEntry Read(ProgramEntry entry)
        {
            Calls++;
            return entry;
        }

        public ProgramEntry?[] Save(ProgramEntry?[] entries)
        {
            Calls++;
            return entries;
        }

        public ProgramEntry?[][] SaveRows(ProgramEntry?[][] rows)
        {
            Calls++;
            return rows;
        }

        public CustomItem GetDetail() => new NumberedItem { Number = null, Revision = 37 };
        Task<CustomItem> IAsyncEntryProgram.GetDetail() => Task.FromResult(GetDetail());

        public JsonObject DetailNode { get; } = new() { ["kind"] = 7, ["Revision"] = 37 };
        public JsonObject GetDetailNode() => DetailNode;

        public ProgramOrder Order(ProgramOrder order)
        {
            Calls++;
            return order;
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

    private static async Task CheckExecution<T>(string source, Action<T> check)
    {
        using var program = Json.Parse<Program>(source);
        var api = new Api<IEntryProgram>(new EntryProgram());
        check((T)program.Run(api));
        check((T)await program.RunAsync(api));
        var validation = new ProgramValidator<IEntryProgram>(api).ValidateProgram(program);
        Assert.True(validation.Success, validation.Message);
        check((T)program.Run(api));
        var compiled = CSharpProgramCompiler.Compile(program, api.Type);
        Assert.True(compiled.Success, compiled.Message);
        check((T)compiled.Value.Run(api.Implementation));
    }

    [Fact]
    public Task ArrayArgumentsValidateMembersOfEachObject() =>
        CheckExecution<ProgramEntry[]>("""
            {"@steps":[{"@func":"Save","@args":[[{"Count":1},{"Count":null,"memo":null}]]}]}
            """, entries =>
        {
            Assert.Equal("initial", entries[0].Memo);
            Assert.Null(entries[1].Count);
            Assert.Null(entries[1].Memo);
        });

    [Fact]
    public Task NestedArraysKeepTheirObjectElementType() =>
        CheckExecution<ProgramEntry[][]>("""
            {"@steps":[{"@func":"SaveRows","@args":[[[],[{"Count":null}]]]}]}
            """, rows =>
        {
            Assert.Empty(rows[0]);
            Assert.Null(Assert.Single(rows[1]).Count);
        });

    [Fact]
    public Task DiscriminatorsSelectTheConcreteMemberContract() =>
        CheckExecution<ProgramOrder>("""
            {"@steps":[{"@func":"Order","@args":[{
                "items":[{"$type":"Pizza","size":null}],"Detail":{"kind":7,"Number":null},
                "Alternate":{"alternateKind":"numbered","Number":null}
            }]}]}
            """, order =>
        {
            Assert.Null(Assert.IsType<PizzaItem>(Assert.Single(order.Items)).Size);
            Assert.Null(Assert.IsType<NumberedItem>(order.Detail).Number);
            Assert.Null(Assert.IsType<NumberedItem>(order.Alternate).Number);
        });

    [Fact]
    public Task FreeFormJsonMembersPreserveNestedNulls() =>
        CheckExecution<ProgramOrder>("""
            {"@steps":[{"@func":"Order","@args":[{
                "Payload":{"value":null,"items":[1,null]},
                "Data":[null,{"value":null}]
            }]}]}
            """, order =>
        {
            var payload = Assert.IsType<JsonElement>(order.Payload);
            Assert.Equal(JsonValueKind.Null, payload.GetProperty("value").ValueKind);
            Assert.Equal(JsonValueKind.Null, payload.GetProperty("items")[1].ValueKind);
            Assert.Equal(JsonValueKind.Null, order.Data[0].ValueKind);
            Assert.Equal(JsonValueKind.Null, order.Data[1].GetProperty("value").ValueKind);
        });

    private const string PolymorphicResults = """
        {"@steps":[
            {"@func":"GetDetail"},
            {"@func":"Order","@args":[{
                "Detail":{"@ref":0},
                "Details":[{"@func":"GetDetail"},{"@ref":0}]
            }]}
        ]}
        """;

    private static void CheckDetails(ProgramOrder order)
    {
        static void CheckDetail(CustomItem item)
        {
            var detail = Assert.IsType<NumberedItem>(item);
            Assert.Null(detail.Number);
            Assert.Equal(37, detail.Revision);
        }
        CheckDetail(order.Detail);
        Assert.Collection(order.Details, CheckDetail, CheckDetail);
    }

    [Fact]
    public Task EmbeddedCallsAndReferencesUseTheDeclaredPolymorphicContract() =>
        CheckExecution<ProgramOrder>(PolymorphicResults, CheckDetails);

    [Fact]
    public async Task EmbeddedAsyncResultsUseTheAwaitedContract()
    {
        using var program = Json.Parse<Program>(PolymorphicResults);
        var api = new Api<IAsyncEntryProgram>(new EntryProgram());
        CheckDetails((ProgramOrder)await program.RunAsync(api));
        var validation = new ProgramValidator<IAsyncEntryProgram>(api).ValidateProgram(program);
        Assert.True(validation.Success, validation.Message);
        CheckDetails((ProgramOrder)program.Run(api));
    }

    [Fact]
    public void CompiledArrayCanReferenceTheSameJsonResultTwice()
    {
        var implementation = new EntryProgram();
        var api = new Api<EntryProgram>(implementation);
        var result = new ProgramValidator<EntryProgram>(api).Validate("""
            {"@steps":[
                {"@func":"GetDetailNode"},
                {"@func":"Order","@args":[{"Details":[{"@ref":0},{"@ref":0}]}]}
            ]}
            """);
        Assert.True(result.Success, result.Message);
        using var program = result.Value;
        var order = (ProgramOrder)program.Run(api);
        Assert.Equal([37, 37], order.Details.Select(item => Assert.IsType<NumberedItem>(item).Revision));
        Assert.Null(implementation.DetailNode.Parent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UntypedCallbacksCannotMutateLaterEmbeddedReferences(bool useAsync)
    {
        var original = new JsonObject { ["value"] = 1 };
        object Call(string name, object[] args)
        {
            if (name == "Make")
            {
                return original;
            }
            var node = Assert.IsType<JsonObject>(args[0])["result"];
            if (name == "Change")
            {
                node["value"] = 2;
            }
            return node["value"].GetValue<int>();
        }

        using var program = Json.Parse<Program>("""
            {"@steps":[
                {"@func":"Make"},
                {"@func":"Change","@args":[{"result":{"@ref":0}}]},
                {"@func":"Read","@args":[{"result":{"@ref":0}}]}
            ]}
            """);
        var interpreter = new ProgramInterpreter();
        object value = useAsync
            ? await interpreter.RunAsync(program, (name, args) => Task.FromResult(Call(name, args)))
            : interpreter.Run(program, Call);
        Assert.Equal(1, value);
        Assert.Null(original.Parent);
    }

    [Fact]
    public Task PopulateAddsNullableItemsWithoutReplacingTheGetter() =>
        CheckExecution<ProgramOrder>("""
            {"@steps":[{"@func":"Order","@args":[{"Names":[null,"last"]}]}]}
            """, order => Assert.Equal(["initial", null, "last"], order.Names));

    [Fact]
    public Task EmbeddedResultsAndReferencesPreservePublicFields() =>
        CheckExecution<ProgramOrder>("""
            {"@steps":[
                {"@func":"Read","@args":[{"Count":1,"Revision":37}]},
                {"@func":"Order","@args":[{
                    "Previous":{"@ref":0},
                    "Current":{"@func":"Read","@args":[{"Count":2,"Revision":null}]}
                }]}
            ]}
            """, order =>
        {
            Assert.Equal(37, order.Previous.Revision);
            Assert.Null(order.Current.Revision);
        });

    [Theory]
    [InlineData("null")]
    [InlineData("""{"Count":1,"Id":null}""")]
    [InlineData("""{"Count":1,"Title":null}""")]
    [InlineData("""{"Count":1,"Category":null}""")]
    [InlineData("""{"Count":1,"Unknown":null}""")]
    [InlineData("""{"Count":1,"Names":["value",null]}""")]
    [InlineData("[null]", "Save")]
    [InlineData("[[null]]", "SaveRows")]
    [InlineData("""[{"Count":1,"Title":null}]""", "Save")]
    [InlineData("""{"items":[{"$type":"Pizza","Quantity":null}]}""", "Order")]
    [InlineData("""{"items":[{"$type":"Unknown","size":null}]}""", "Order")]
    [InlineData("""{"Detail":{"kind":"7","Number":null}}""", "Order")]
    [InlineData("""{"Detail":{"alternateKind":"numbered","Number":null}}""", "Order")]
    [InlineData("""{"Alternate":{"kind":7,"Number":null}}""", "Order")]
    [InlineData("""{"Payload":null}""", "Order")]
    [InlineData("""{"Data":null}""", "Order")]
    [InlineData("""{"Payload":{"value":null},"Unknown":null}""", "Order")]
    [InlineData("""{"Data":[{"@func":"Read","@args":[{"Title":null}]}]}""", "Order")]
    [InlineData("""{"Names":null}""", "Order")]
    [InlineData("""{"Unbound":[null]}""", "Order")]
    public async Task InvalidNullsAreRejectedBeforeCallingTheApi(string argument, string method = "Read")
    {
        var implementation = new EntryProgram();
        var api = new Api<IEntryProgram>(implementation);
        using var program = Json.Parse<Program>($$"""{"@steps":[{"@func":"{{method}}","@args":[{{argument}}]}]}""");
        Assert.False(new ProgramValidator<IEntryProgram>(api).ValidateProgram(program).Success);
        Assert.Throws<ProgramException>(() => program.Run(api));
        await Assert.ThrowsAsync<ProgramException>(() => program.RunAsync(api));
        Assert.Throws<ProgramException>(() => CSharpProgramTranspiler.GenerateCode(program, api.Type));
        Assert.Equal(0, implementation.Calls);
    }
}
