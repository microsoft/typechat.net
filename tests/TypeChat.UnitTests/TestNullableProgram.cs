// Copyright (c) Microsoft. All rights reserved.

using System.Collections;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.TypeChat.CSharp;

namespace Microsoft.TypeChat.Tests;

public class ProgramEntry
{
    [JsonPropertyName("memo")]
    public string? Memo { get; set; } = "initial";
    public string? Display => Memo;
    public string? Omitted { get; set; } = "initial";
    [JsonRequired] public int? Count { get; set; } = 1;
    public int? Revision = 1;
    public int?[] Scores { get; set; } = [];
    public string?[] Tags { get; set; } = [];
    public Dictionary<string, string?> Labels { get; set; } = [];
    public List<string> Names { get; set; } = [];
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
    public JsonNode Document { get; set; }
    public JsonObject Properties { get; set; }
    public JsonArray Rows { get; set; }
    [JsonPropertyName("items")] public ProgramItem[] Items { get; set; }
    public CustomItem Detail { get; set; }
    public AlternateItem Alternate { get; set; }
    public CustomItem[] Details { get; set; }
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public List<string?>? Names { get; } = ["initial"];
    public List<string?> Unbound { get; } = [];
    public ProgramEntry Previous { get; set; }
    public ProgramEntry Current { get; set; }
    public Dictionary<string, ProgramEntry> Entries { get; set; }
    public Dictionary<int, string> Indexed { get; set; }
    public Dictionary<TestNullableProgram.CustomKey, int> CustomKeys { get; set; }
    public Dictionary<string, byte[]> Files { get; set; }
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public int Amount { get; set; }
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public List<int> Quantities { get; set; }
    [JsonConverter(typeof(TestNullableProgram.CodeConverter))]
    public int Code { get; set; }
}

public enum ProgramColor : byte { Red, Blue }

public interface IEntryProgram
{
    ProgramEntry Read(ProgramEntry entry);
    ProgramEntry InvalidEntry();
    ProgramEntry?[] Save(ProgramEntry?[] entries);
    ProgramEntry?[][] SaveRows(ProgramEntry?[][] rows);
    CustomItem GetDetail();
    ProgramOrder Order(ProgramOrder order);
    JsonObject Inspect(JsonObject value);
    JsonObject? NoObject();
    JsonObject? OptionalObject(JsonObject? value);
    JsonObject[] Objects(JsonObject[] values);
    JsonValue WrappedEntry();
    JsonValue WrappedNumbers();
    JsonValue Scalar(JsonValue value);
    JsonNode Document(JsonNode value);
    JsonArray Rows(JsonArray values);
    JsonArray NullableRow();
    IDictionary<string, JsonNode> NodeMap(IDictionary<string, JsonNode> values);
    bool SameViews(JsonArray row, IEnumerable<object?> items, JsonObject obj, IDictionary<string, JsonNode?> map);
    object Untyped(object value);
    JsonElement Element(JsonElement value);
    JsonElement[] Elements(JsonElement[] values);
    IEnumerable<object> Sequence(IEnumerable<object> values);
    List<string?> NullableNames();
    List<string> Names(List<string> values);
    ArrayList Legacy(ArrayList values);
    int[] Numbers(int[] values);
    int?[] OptionalNumbers(int?[] values);
    byte[] Bytes(byte[] values);
    List<byte[]> Batches(List<byte[]> values);
    ProgramColor[] Pick(ProgramColor[] colors);
    List<ProgramEntry> Collect(List<ProgramEntry> entries);
    IEnumerable<CustomItem> Details(IEnumerable<CustomItem> items);
    int Set(int value);
    int? Optional(int? value);
    int? MissingNumber();
    int? RequiredNumber([Required] int? value);
    long Long(long value);
    double Sqrt(double value);
    decimal Decimal(decimal value);
    Guid[][] Ids(Guid[][] values);
    DateTimeOffset[] Dates(DateTimeOffset[] values);
    bool Formats(Guid? id, char[] flags, Uri[][] locations, TimeSpan[] durations, Version[] versions);
    Dictionary<Guid, int> ById(Dictionary<Guid, int> values);
    Dictionary<string, string?> Labels(Dictionary<string, string?> values);
    Dictionary<string, string> Titles(Dictionary<string, string> values);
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

        public ProgramEntry InvalidEntry() => Echo(new ProgramEntry { Category = null });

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

        public JsonObject Inspect(JsonObject value) => Echo(value);
        public JsonObject? NoObject() => Echo<JsonObject?>(null);
        public JsonObject? OptionalObject(JsonObject? value) => Echo(value);
        public JsonObject[] Objects(JsonObject[] values) => Echo(values);
        public JsonValue WrappedEntry() => Echo(JsonValue.Create(new { Count = 3, Id = 42 }));
        public JsonValue WrappedNumbers() => Echo(JsonValue.Create(new[] { 5, 7 }));
        public JsonValue Scalar(JsonValue value) => Echo(value);
        public JsonNode Document(JsonNode value) => Echo(value);
        public JsonArray Rows(JsonArray values) => Echo(values);
        public JsonArray NullableRow() => Echo(new JsonArray(null, 1));
        public IDictionary<string, JsonNode> NodeMap(IDictionary<string, JsonNode> values) => Echo(values);
        public bool SameViews(JsonArray row, IEnumerable<object?> items, JsonObject obj, IDictionary<string, JsonNode?> map) =>
            ReferenceEquals(row, items) && ReferenceEquals(obj, map);
        public object Untyped(object value) => Echo(value);
        public JsonElement Element(JsonElement value) => Echo(value);
        public JsonElement[] Elements(JsonElement[] values) => Echo(values);
        public IEnumerable<object> Sequence(IEnumerable<object> values) => Echo(values);
        public List<string?> NullableNames() => Echo(new List<string?> { null });
        public List<string> Names(List<string> values) => Echo(values);
        public ArrayList Legacy(ArrayList values) => Echo(values);
        public int[] Numbers(int[] values) => Echo(values);
        public int?[] OptionalNumbers(int?[] values) => Echo(values);
        public byte[] Bytes(byte[] values) => Echo(values);
        public List<byte[]> Batches(List<byte[]> values) => Echo(values);
        public ProgramColor[] Pick(ProgramColor[] colors) => Echo(colors);
        public List<ProgramEntry> Collect(List<ProgramEntry> entries) => Echo(entries);
        public IEnumerable<CustomItem> Details(IEnumerable<CustomItem> items) => Echo(items);
        public int Set(int value) => Echo(value);
        public int? Optional(int? value) => Echo(value);
        public int? MissingNumber() => Echo<int?>(null);
        public int? RequiredNumber(int? value) => Echo(value);
        public long Long(long value) => Echo(value);
        public double Sqrt(double value) => Echo(Math.Sqrt(value));
        public decimal Decimal(decimal value) => Echo(value);
        public Guid[][] Ids(Guid[][] values) => Echo(values);
        public DateTimeOffset[] Dates(DateTimeOffset[] values) => Echo(values);
        public bool Formats(Guid? id, char[] flags, Uri[][] locations, TimeSpan[] durations, Version[] versions) =>
            Echo(id == Guid.Empty && flags[0] == 'A' && locations[0][0].Host == "example.invalid" &&
                durations[0] == TimeSpan.FromSeconds(2) && versions[0] == new Version(1, 2));
        public Dictionary<Guid, int> ById(Dictionary<Guid, int> values) => Echo(values);
        public Dictionary<string, string?> Labels(Dictionary<string, string?> values) => Echo(values);
        public Dictionary<string, string> Titles(Dictionary<string, string> values) => Echo(values);

        private T Echo<T>(T value)
        {
            Calls++;
            return value;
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

    private static Task CheckExecution<T>(string source, Action<T> check) =>
        CheckExecution(source, new Api<IEntryProgram>(new EntryProgram()), check);

    private static async Task CheckExecution<TApi, T>(string source, Api<TApi> api, Action<T> check)
    {
        using var program = Json.Parse<Program>(source);
        var calls = new FunctionCallValidator<TApi>(api).ValidateProgram(program);
        Assert.True(calls.Success, calls.Message);
        check((T)program.Run(api));
        check((T)await program.RunAsync(api));
        var validation = new ProgramValidator<TApi>(api).ValidateProgram(program);
        Assert.True(validation.Success, validation.Message);
        check((T)program.Run(api));
        var compiled = CSharpProgramCompiler.Compile(program, api.Type);
        Assert.True(compiled.Success, compiled.Message);
        check((T)compiled.Value.Run(api.Implementation));
    }

    public interface IItem { int Id { get; set; } }
    public class ItemBase { }
    public sealed class Item : ItemBase, IItem { public int Id { get; set; } }
    public sealed class ExistingItem
    {
        [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
        public IItem Item { get; } = new Item();
    }

    public interface IAssignableApi
    {
        Item Make();
        bool Match(ItemBase first, IItem second, ItemBase[] items);
        int Populated(ExistingItem value);
        bool Lists(Item first, List<IItem> views, IReadOnlyList<ItemBase> bases, List<List<IItem>> nested);
        bool ReadOnly(Item first, ReadOnlyCollection<IItem> views);
        JsonObject Node();
        bool Same(JsonObject node, object value);
    }

    private sealed class AssignableApi : IAssignableApi
    {
        public Item Make() => new();
        public bool Match(ItemBase first, IItem second, ItemBase[] items) =>
            ReferenceEquals(first, items[0]) && second is Item && items[1] is Item;
        public int Populated(ExistingItem value) => value.Item.Id;
        public bool Lists(Item first, List<IItem> views, IReadOnlyList<ItemBase> bases, List<List<IItem>> nested) =>
            ReferenceEquals(first, views[0]) && views[1] is Item && ReferenceEquals(first, bases[0]) &&
            bases[1].GetType() == typeof(ItemBase) && ReferenceEquals(first, nested[0][0]);
        public bool ReadOnly(Item first, ReadOnlyCollection<IItem> views) => ReferenceEquals(first, views[0]);
        public JsonObject Node() => new() { ["value"] = 1 };
        public bool Same(JsonObject node, object value) => ReferenceEquals(node, value);
    }

    [Fact]
    public Task AssignableResultsKeepTheirIdentityInBaseAndInterfaceArguments() =>
        CheckExecution<IAssignableApi, bool>("""
            {"@steps":[{"@func":"Make"},{"@func":"Match","@args":[
                {"@ref":0},{"@func":"Make"},[{"@ref":0},{"@func":"Make"}]
            ]}]}
            """, new Api<IAssignableApi>(new AssignableApi()), value => Assert.True(value));

    [Fact]
    public async Task InterfaceLiteralsRequireAnExistingInstanceOrAConstructionContract()
    {
        var api = new Api<IAssignableApi>(new AssignableApi());
        int calls = 0;
        api.CallCompleted += (_, _, _) => calls++;
        using var invalid = Json.Parse<Program>("""
            {"@steps":[{"@func":"Make"},{"@func":"Match","@args":[{"@ref":0},{},[]]}]}
            """);
        Assert.False(new FunctionCallValidator<IAssignableApi>(api).ValidateProgram(invalid).Success);
        Assert.False(new ProgramValidator<IAssignableApi>(api).ValidateProgram(invalid).Success);
        Assert.Throws<ProgramException>(() => invalid.Run(api));
        await Assert.ThrowsAsync<ProgramException>(() => invalid.RunAsync(api));
        Assert.Throws<ProgramException>(() => CSharpProgramTranspiler.GenerateCode(invalid, api.Type));
        Assert.Equal(0, calls);

        await CheckExecution<IAssignableApi, int>("""
            {"@steps":[{"@func":"Populated","@args":[{"Item":{"Id":23}}]}]}
            """, api, id => Assert.Equal(23, id));
    }

    [Fact]
    public Task DirectJsonNodeReferencesPreserveIdentityAsObject() =>
        CheckExecution<IAssignableApi, bool>("""
            {"@steps":[{"@func":"Node"},{"@func":"Same","@args":[{"@ref":0},{"@ref":0}]}]}
            """, new Api<IAssignableApi>(new AssignableApi()), value => Assert.True(value));

    [Fact]
    public Task CollectionsUseAssignableResultsAndBindOnlyLiterals() =>
        CheckExecution<IAssignableApi, bool>("""
            {"@steps":[{"@func":"Make"},{"@func":"Lists","@args":[
                {"@ref":0},[{"@ref":0},{"@func":"Make"}],[{"@ref":0},{}],[[{"@ref":0}]]
            ]}]}
            """, new Api<IAssignableApi>(new AssignableApi()), value => Assert.True(value));

    [Fact]
    public Task ReadOnlyCollectionsRetainAssignedResults() =>
        CheckExecution<IAssignableApi, bool>("""
            {"@steps":[{"@func":"Make"},{"@func":"ReadOnly","@args":[{"@ref":0},[{"@ref":0}]]}]}
            """, new Api<IAssignableApi>(new AssignableApi()), value => Assert.True(value));

    public sealed class SizedList(int capacity) : List<int>(capacity) { }
    public sealed class SizedMap(int capacity) : Dictionary<string, int>(capacity) { }
    public sealed class ExistingCollections
    {
        [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
        public SizedList Values { get; set; } = new(1);
        [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
        public SizedMap Map { get; } = new(1);
    }

    [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
    [JsonDerivedType(typeof(KnownItem), "item")]
    public abstract class TaggedItem { }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed class KnownItem : TaggedItem
    {
        public int Id { get; set; }
    }

    public sealed class ContractApi
    {
        public int Start() => 1;
        public bool Pending(Task<string> value) => value.IsCompleted;
        public int Values(SizedList items) => items.Count;
        public int Segment(ArraySegment<int> items) => items.Count;
        public int Map(SizedMap items) => items.Count;
        public int Tagged(TaggedItem item) => ((KnownItem)item).Id;
        public int Strict(TestSchema.Box<string> box) => box.Value.Length;
        public TestSchema.Box<string?> Optional(TestSchema.Box<string?> box) => box;
        public int Supported(ExistingCollections existing, ImmutableArray<int> values, IReadOnlyDictionary<string, int> map) =>
            existing.Values[0] + existing.Map["x"] + values[0] + map["y"];
    }

    [Theory]
    [InlineData("Pending", "\"text\"")]
    [InlineData("Values", "[1]")]
    [InlineData("Values", """[{"@ref":0}]""")]
    [InlineData("Segment", "[1]")]
    [InlineData("Map", """{"a":1}""")]
    [InlineData("Tagged", """{"kind":"item","Id":1,"extra":42}""")]
    [InlineData("Strict", """{"Value":null}""")]
    [InlineData("Strict", """{"Value":"ok","Items":[null]}""")]
    [InlineData("Strict", """{"Value":"ok","Next":{"Value":null}}""")]
    public async Task UnsupportedContractsFailBeforeEarlierCallsRun(string method, string argument)
    {
        var api = new Api<ContractApi>(new ContractApi());
        int calls = 0;
        api.CallCompleted += (_, _, _) => calls++;
        using var program = Json.Parse<Program>($$"""
            {"@steps":[{"@func":"Start"},{"@func":"{{method}}","@args":[{{argument}}]}]}
            """);
        Assert.False(new FunctionCallValidator<ContractApi>(api).ValidateProgram(program).Success);
        Assert.False(new ProgramValidator<ContractApi>(api).ValidateProgram(program).Success);
        Assert.Throws<ProgramException>(() => program.Run(api));
        await Assert.ThrowsAsync<ProgramException>(() => program.RunAsync(api));
        Assert.Throws<ProgramException>(() => CSharpProgramTranspiler.GenerateCode(program, api.Type));
        Assert.Equal(0, calls);
    }

    [Fact]
    public Task PreflightPreservesPopulatedCollectionsFactoriesAndDiscriminators() =>
        CheckExecution<ContractApi, int>("""
            {"@steps":[{"@func":"Tagged","@args":[{"kind":"item","Id":1}]},
                {"@func":"Supported","@args":[{"Values":[{"@ref":0}],"Map":{"x":2}},[3],{"y":4}]}]}
            """, new Api<ContractApi>(new ContractApi()), total => Assert.Equal(10, total));

    [Fact]
    public Task GenericMembersUseTheReceivingArgumentsAnnotations() =>
        CheckExecution<ContractApi, TestSchema.Box<string?>>("""
            {"@steps":[{"@func":"Strict","@args":[{"Value":"ok","Note":null}]},
                {"@func":"Optional","@args":[{"Value":null,"Items":[null],"Next":{"Value":null}}]}]}
            """, new Api<ContractApi>(new ContractApi()), box =>
        {
            Assert.Null(box.Value);
            Assert.Null(Assert.Single(box.Items));
            Assert.Null(box.Next.Value);
        });

    [Fact]
    public Task ArrayListPreservesCallsAndRepeatedReferences() =>
        CheckExecution<ArrayList>("""
            {"@steps":[{"@func":"GetDetail"},{"@func":"Legacy","@args":[[
                {"@ref":0},{"@func":"Inspect","@args":[{}]},{"@ref":0}
            ]]}]}
            """, items =>
        {
            Assert.IsType<NumberedItem>(items[0]);
            Assert.IsType<JsonObject>(items[1]);
            Assert.Same(items[0], items[2]);
        });

    [Fact]
    public Task NumericResultsWidenForReferencesAndNestedCalls() =>
        CheckExecution<double>("""
            {"@steps":[
                {"@func":"Set","@args":[49]},
                {"@func":"Sqrt","@args":[{"@func":"Long","@args":[{"@ref":0}]}]}
            ]}
            """, value => Assert.Equal(7, value));

    [Fact]
    public void CollectionResultsWidenWithoutRoundingThroughJson()
    {
        const float input = 0.1f;
        var values = (double?[])Api.BindCollection(typeof(double?[]), [input, null]);
        Assert.Equal((double)input, values[0]);
        Assert.Null(values[1]);
        Assert.Throws<ProgramException>(() => Api.BindCollection(typeof(int[]), [1L]));
        Assert.Throws<ProgramException>(() => Api.BindResult(typeof(int), "1"));
    }

    [Fact]
    public async Task JsonNodeResultsBindToCompatibleParameterContracts()
    {
        await CheckExecution<ProgramEntry>("""
            {"@steps":[
                {"@func":"Inspect","@args":[{"Count":1,"Revision":83}]},
                {"@func":"Read","@args":[{"@ref":0}]}
            ]}
            """, entry => Assert.Equal(83, entry.Revision));
        await CheckExecution<int[]>("""
            {"@steps":[{"@func":"Numbers","@args":[{"@func":"Rows","@args":[[1,2]]}]}]}
            """, values => Assert.Equal([1, 2], values));
    }

    [Fact]
    public Task AnAssignableJsonNodeKeepsItsIdentityWhenBoundToJsonObject() =>
        CheckExecution<JsonObject[]>("""
            {"@steps":[
                {"@func":"Document","@args":[{"value":1}]},
                {"@func":"Objects","@args":[[{"@ref":0},{"@func":"Inspect","@args":[{"@ref":0}]}]]}
            ]}
            """, values => Assert.Same(values[0], values[1]));

    public sealed class ExtensionEntry
    {
        public string Title { get; set; } = "default";
        [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; } = [];
    }

    public sealed class NullableExtensions
    {
        [JsonExtensionData] public Dictionary<string, object?> Extra { get; set; } = [];
    }

    public sealed class StrictExtensions
    {
        [JsonExtensionData] public Dictionary<string, object> Extra { get; set; } = [];
    }

    public sealed class NodeExtensions
    {
        [JsonExtensionData] public JsonObject Extra = new();
    }

    public sealed class IgnoredExtensions
    {
        [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; } = [];
    }

    public interface IExtensionProgram
    {
        ExtensionEntry Capture(ExtensionEntry entry);
        NullableExtensions Nullable(NullableExtensions entry);
        StrictExtensions Strict(StrictExtensions entry);
        JsonObject Produce();
    }

    private sealed class ExtensionProgram : IExtensionProgram
    {
        public ExtensionEntry Capture(ExtensionEntry entry) => entry;
        public NullableExtensions Nullable(NullableExtensions entry) => entry;
        public StrictExtensions Strict(StrictExtensions entry) => entry;
        public JsonObject Produce() => new() { ["Extra"] = 42, ["note"] = null };
    }

    [Fact]
    public async Task ExtensionDataUsesFlattenedKeysAndPreservesJsonNull()
    {
        var api = new Api<IExtensionProgram>(new ExtensionProgram());
        await CheckExecution<IExtensionProgram, ExtensionEntry>("""
            {"@steps":[{"@func":"Capture","@args":[{"Title":"named","Extra":42,"nested":[null],"note":null}]}]}
            """, api, entry =>
        {
            Assert.Equal("named", entry.Title);
            Assert.False(entry.Extra.ContainsKey("Title"));
            Assert.Equal(42, entry.Extra["Extra"].GetInt32());
            Assert.Equal(JsonValueKind.Null, entry.Extra["nested"][0].ValueKind);
            Assert.Equal(JsonValueKind.Null, entry.Extra["note"].ValueKind);
        });
        await CheckExecution<IExtensionProgram, ExtensionEntry>("""
            {"@steps":[{"@func":"Produce"},{"@func":"Capture","@args":[{"@ref":0}]}]}
            """, api, entry => Assert.Equal(JsonValueKind.Null, entry.Extra["note"].ValueKind));
        await CheckExecution<IExtensionProgram, NullableExtensions>("""
            {"@steps":[{"@func":"Nullable","@args":[{"note":null}]}]}
            """, api, entry => Assert.Null(entry.Extra["note"]));
    }

    [Theory]
    [InlineData("Strict", """{"note":null}""")]
    [InlineData("Capture", """{"Title":null}""")]
    [InlineData("Capture", """{"extra":{"@ref":1}}""")]
    public void ExtensionDataDoesNotDisableInputOrReferenceChecks(string method, string argument)
    {
        var api = new Api<IExtensionProgram>(new ExtensionProgram());
        using var program = Json.Parse<Program>($$"""{"@steps":[{"@func":"{{method}}","@args":[{{argument}}]}]}""");
        Assert.False(new FunctionCallValidator<IExtensionProgram>(api).ValidateProgram(program).Success);
        Assert.False(new ProgramValidator<IExtensionProgram>(api).ValidateProgram(program).Success);
        Assert.Throws<ProgramException>(() => program.Run(api));
    }

    [Fact]
    public void OnlyActiveExtensionDataCapturesUnknownNulls()
    {
        var node = JsonNode.Parse("""{"note":null}""");
        var entry = Assert.IsType<NodeExtensions>(Api.BindResult(typeof(NodeExtensions), node));
        Assert.True(entry.Extra.ContainsKey("note"));
        Assert.Null(entry.Extra["note"]);
        Assert.Throws<ProgramException>(() => Api.BindResult(typeof(IgnoredExtensions), node));
    }

    [Fact]
    public async Task JsonValueResultsCanSerializeAsObjectsAndArrays()
    {
        await CheckExecution<ProgramEntry>("""
            {"@steps":[{"@func":"WrappedEntry"},{"@func":"Read","@args":[{"@ref":0}]}]}
            """, entry => Assert.Equal(42, entry.Id));
        await CheckExecution<ProgramOrder>("""
            {"@steps":[{"@func":"Order","@args":[{"Previous":{"@func":"WrappedEntry"}}]}]}
            """, order => Assert.Equal(42, order.Previous.Id));
        await CheckExecution<int[]>("""
            {"@steps":[{"@func":"Numbers","@args":[{"@func":"WrappedNumbers"}]}]}
            """, numbers => Assert.Equal([5, 7], numbers));
    }

    [Theory]
    [InlineData("""{"@func":"Read","@args":[{"@func":"WrappedNumbers"}]}""", "entry")]
    [InlineData("""{"@func":"WrappedEntry"},{"@func":"Numbers","@args":[{"@ref":0}]}""", "values")]
    [InlineData("""{"@func":"Inspect","@args":[{"Count":1,"Category":null}]},{"@func":"Read","@args":[{"@ref":0}]}""", "Category")]
    [InlineData("""{"@func":"Read","@args":[{"@func":"Inspect","@args":[{"Count":1,"Title":null}]}]}""", "Title")]
    [InlineData("""{"@func":"Inspect","@args":[{"Count":1,"Names":[null]}]},{"@func":"Collect","@args":[[{"@ref":0}]]}""", "Names[0]")]
    [InlineData("""{"@func":"Rows","@args":[[{"Count":1,"Title":null}]]},{"@func":"Save","@args":[{"@ref":0}]}""", "[0].Title")]
    [InlineData("""{"@func":"Order","@args":[{"Previous":{"@func":"InvalidEntry"}}]}""", "Previous.Category")]
    [InlineData("""{"@func":"Inspect","@args":[{"name":null}]},{"@func":"Titles","@args":[{"@ref":0}]}""", "name")]
    [InlineData("""{"@func":"NoObject"},{"@func":"Read","@args":[{"@ref":0}]}""", "entry")]
    [InlineData("""{"@func":"MissingNumber"},{"@func":"RequiredNumber","@args":[{"@ref":0}]}""", "value")]
    [InlineData("""{"@func":"Inspect","@args":[{"@func":"NoObject"}]}""", "value")]
    [InlineData("""{"@func":"Collect","@args":[[{"@func":"NoObject"}]]}""", "entries[0]")]
    [InlineData("""{"@func":"Sequence","@args":[[{"@func":"NoObject"}]]}""", "values[0]")]
    [InlineData("""{"@func":"Numbers","@args":[{"@func":"NullableRow"}]}""", "values[0]")]
    [InlineData("""{"@func":"NullableRow"},{"@func":"Sequence","@args":[{"@ref":0}]}""", "values[0]")]
    [InlineData("""{"@func":"NullableNames"},{"@func":"Names","@args":[{"@ref":0}]}""", "values[0]")]
    [InlineData("""{"@func":"Labels","@args":[{"key":null}]},{"@func":"Titles","@args":[{"@ref":0}]}""", "values.key")]
    [InlineData("""{"@func":"Inspect","@args":[{"key":null}]},{"@func":"NodeMap","@args":[{"@ref":0}]}""", "values.key")]
    [InlineData("""{"@func":"NodeMap","@args":[{"key":{"@func":"NoObject"}}]}""", "values.key")]
    [InlineData("""{"@func":"Inspect","@args":[{"Names":null}]},{"@func":"Order","@args":[{"@ref":0}]}""", "order.Names")]
    public async Task InvalidEvaluatedJsonStopsBeforeTheReceivingCall(string steps, string path)
    {
        var implementation = new EntryProgram();
        var api = new Api<IEntryProgram>(implementation);
        using var program = Json.Parse<Program>($$"""{"@steps":[{{steps}}]}""");
        Assert.True(new FunctionCallValidator<IEntryProgram>(api).ValidateProgram(program).Success);
        var compiled = CSharpProgramCompiler.Compile(program, api.Type);
        Assert.True(compiled.Success, compiled.Message);
        Assert.Equal(0, implementation.Calls);

        void Check(Exception error, int producers)
        {
            var failure = Assert.IsType<ProgramException>(error);
            Assert.Equal(ProgramException.ErrorCode.TypeMismatch, failure.Code);
            Assert.Contains(path, failure.Message);
            Assert.Equal(producers, implementation.Calls);
        }

        Check(Assert.Throws<ProgramException>(() => program.Run(api)), 1);
        Check(await Assert.ThrowsAsync<ProgramException>(() => program.RunAsync(api)), 2);
        var validation = new ProgramValidator<IEntryProgram>(api).ValidateProgram(program);
        Assert.True(validation.Success, validation.Message);
        Check(Assert.Throws<TargetInvocationException>(() => program.Run(api)).InnerException, 3);
        Check(Assert.Throws<TargetInvocationException>(() => compiled.Value.Run(implementation)).InnerException, 4);
    }

    [Fact]
    public Task NullResultsCanFlowToNullableParametersAndCollectionElements() =>
        CheckExecution<ProgramEntry?[]>("""
            {"@steps":[
                {"@func":"OptionalObject","@args":[{"@func":"NoObject"}]},
                {"@func":"Save","@args":[[{"@ref":0}]]}
            ]}
            """, entries => Assert.Null(Assert.Single(entries)));

    [Fact]
    public Task ReturnedJsonArraysUseTheReceivingElementNullability() =>
        CheckExecution<int?[]>("""
            {"@steps":[{"@func":"NullableRow"},{"@func":"OptionalNumbers","@args":[{"@ref":0}]}]}
            """, values => Assert.Equal(new int?[] { null, 1 }, values));

    [Fact]
    public Task NullableCollectionViewsKeepTheOriginalJsonNodes() =>
        CheckExecution<bool>("""
            {"@steps":[
                {"@func":"NullableRow"},
                {"@func":"Inspect","@args":[{"key":null}]},
                {"@func":"SameViews","@args":[{"@ref":0},{"@ref":0},{"@ref":1},{"@ref":1}]}
            ]}
            """, same => Assert.True(same));

    [Fact]
    public Task EvaluatedMapsKeepTheReceivingParametersNullableValues() =>
        CheckExecution<Dictionary<string, string?>>("""
            {"@steps":[{"@func":"Inspect","@args":[{"label":null}]},{"@func":"Labels","@args":[{"@ref":0}]}]}
            """, labels => Assert.Null(labels["label"]));

    [Fact]
    public void EvaluatedJsonTreatsProgramMarkersAsData()
    {
        var node = JsonNode.Parse("""{"@ref":7,"Count":1,"Labels":{"@func":"label","@ref":"text"}}""");
        var entry = Assert.IsType<ProgramEntry>(Api.BindResult(typeof(ProgramEntry), node));
        Assert.Equal("text", entry.Labels["@ref"]);
        node["Category"] = null;
        var error = Assert.Throws<ProgramException>(() => Api.BindResult(typeof(ProgramEntry), node));
        Assert.Contains("Category", error.Message);
    }

    [Fact]
    public async Task ScalarParametersUseTheirDeclaredJsonContract()
    {
        await CheckExecution<int?>("""{"@steps":[{"@func":"Optional","@args":[1]}]}""",
            value => Assert.Equal(1, value));
        await CheckExecution<long>("""{"@steps":[{"@func":"Long","@args":[9007199254740993]}]}""",
            value => Assert.Equal(9007199254740993L, value));
        await CheckExecution<decimal>("""{"@steps":[{"@func":"Decimal","@args":[12.1000000000000001]}]}""",
            value => Assert.Equal(12.1000000000000001m, value));
    }

    [Fact]
    public async Task StringBackedScalarsBindInArraysAndDictionaryKeys()
    {
        const string guid = "01234567-89ab-cdef-0123-456789abcdef";
        await CheckExecution<Guid[][]>($$"""{"@steps":[{"@func":"Ids","@args":[[["{{guid}}"]]]}]}""",
            ids => Assert.Equal(Guid.Parse(guid), Assert.Single(Assert.Single(ids))));
        await CheckExecution<DateTimeOffset[]>("""
            {"@steps":[{"@func":"Dates","@args":[["2026-12-01T10:30:00+03:00"]]}]}
            """, dates => Assert.Equal(TimeSpan.FromHours(3), Assert.Single(dates).Offset));
        await CheckExecution<bool>("""
            {"@steps":[{"@func":"Formats","@args":[
                "00000000-0000-0000-0000-000000000000",["A"],[["https://example.invalid"]],["00:00:02"],["1.2"]
            ]}]}
            """, ok => Assert.True(ok));
        await CheckExecution<Dictionary<Guid, int>>($$"""{"@steps":[{"@func":"ById","@args":[{"{{guid}}":1}]}]}""",
            map => Assert.Equal(1, map[Guid.Parse(guid)]));
    }

    [Fact]
    public async Task UntypedCallbacksRejectEmbeddedFutureReferencesBeforeDispatch()
    {
        using var program = Json.Parse<Program>("""
            {"@steps":[{"@func":"One"},{"@func":"Two","@args":[{"items":[{"@ref":1}]}]}]}
            """);
        var interpreter = new ProgramInterpreter();
        int calls = 0;
        Assert.Throws<ProgramException>(() => interpreter.Run(program, (_, _) => ++calls));
        await Assert.ThrowsAsync<ProgramException>(() => interpreter.RunAsync(program, (_, _) => Task.FromResult<dynamic>(++calls)));
        Assert.Equal(0, calls);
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
                "Data":[null,{"value":null}],
                "Document":{"entries":[null]},
                "Properties":{"note":null},
                "Rows":[null]
            }]}]}
            """, order =>
        {
            var payload = Assert.IsType<JsonElement>(order.Payload);
            Assert.Equal(JsonValueKind.Null, payload.GetProperty("value").ValueKind);
            Assert.Equal(JsonValueKind.Null, payload.GetProperty("items")[1].ValueKind);
            Assert.Equal(JsonValueKind.Null, order.Data[0].ValueKind);
            Assert.Equal(JsonValueKind.Null, order.Data[1].GetProperty("value").ValueKind);
            Assert.Null(Assert.Single(order.Document["entries"].AsArray()));
            Assert.True(order.Properties.ContainsKey("note"));
            Assert.Null(Assert.Single(order.Rows));
        });

    [Theory]
    [InlineData("Inspect")]
    [InlineData("Document")]
    public Task JsonObjectArgumentsAllowNullsInsideTheObject(string method) =>
        CheckExecution<JsonObject>($$"""
            {"@steps":[{"@func":"{{method}}","@args":[{"nested":[null]}]}]}
            """, obj => Assert.Null(Assert.Single(obj["nested"].AsArray())));

    [Theory]
    [InlineData("Rows")]
    [InlineData("Document")]
    [InlineData("Element")]
    [InlineData("Elements")]
    [InlineData("Untyped")]
    [InlineData("Sequence")]
    public Task ArrayInputsAllowNullsOnlyAfterEnteringAnObject(string method) =>
        CheckExecution<object>($$"""
            {"@steps":[{"@func":"{{method}}","@args":[[[{"note":null}],1,true,"text"]]}]}
            """, value =>
        {
            var wire = JsonSerializer.SerializeToElement(value);
            Assert.Equal(JsonValueKind.Null, wire[0][0].GetProperty("note").ValueKind);
            Assert.Equal(1, wire[1].GetInt32());
            Assert.True(wire[2].GetBoolean());
            Assert.Equal("text", wire[3].GetString());
        });

    [Fact]
    public Task ListsBindNullableMembersOnTheDeclaredElementType() =>
        CheckExecution<List<ProgramEntry>>("""
            {"@steps":[{"@func":"Collect","@args":[[{"Count":null,"memo":null,"Revision":9}]]}]}
            """, entries =>
        {
            var entry = Assert.Single(entries);
            Assert.Null(entry.Memo);
            Assert.Null(entry.Count);
            Assert.Equal(9, entry.Revision);
        });

    [Fact]
    public async Task NumericCollectionsBindToTheDeclaredElementType()
    {
        await CheckExecution<int[]>("""{"@steps":[{"@func":"Numbers","@args":[[1,2]]}]}""",
            values => Assert.Equal([1, 2], values));
        await CheckExecution<int?[]>("""{"@steps":[{"@func":"OptionalNumbers","@args":[[1,2]]}]}""",
            values => Assert.Equal([1, 2], values));
        await CheckExecution<byte[]>("""{"@steps":[{"@func":"Bytes","@args":[[0,255]]}]}""",
            values => Assert.Equal(new byte[] { 0, 255 }, values));
    }

    [Fact]
    public Task EnumArraysBindThroughTheDeclaredSerializer() =>
        CheckExecution<ProgramColor[]>("""{"@steps":[{"@func":"Pick","@args":[[1,0]]}]}""",
            colors => Assert.Equal([ProgramColor.Blue, ProgramColor.Red], colors));

    [Fact]
    public async Task ByteArraysBindInsideCollectionsAndObjects()
    {
        Assert.True(Api.ArgumentOptions.IsReadOnly);
        byte[] bytes = [0, 255];
        Assert.Equal("[0,255]", JsonSerializer.Serialize(bytes, Api.ArgumentOptions));
        Assert.Equal("\"AP8=\"", JsonSerializer.Serialize(bytes));
        await CheckExecution<List<byte[]>>("""
            {"@steps":[{"@func":"Batches","@args":[[[0,255],[],"AP8="]]}]}
            """, batches =>
        {
            Assert.Equal(new byte[] { 0, 255 }, batches[0]);
            Assert.Empty(batches[1]);
            Assert.Equal(batches[0], batches[2]);
        });
        await CheckExecution<ProgramOrder>("""
            {"@steps":[{"@func":"Order","@args":[{"Files":{"first":[0,255],"second":"AP8="}}]}]}
            """, order =>
        {
            Assert.Equal(new byte[] { 0, 255 }, order.Files["first"]);
            Assert.Equal(order.Files["first"], order.Files["second"]);
        });
    }

    public sealed class CodeConverter : JsonConverter<int>
    {
        public static int Reads { get; set; }

        public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            Reads++;
            return reader.GetString() == "ready" ? 7 : throw new JsonException();
        }

        public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) =>
            writer.WriteStringValue("ready");
    }

    [JsonConverter(typeof(KeyConverter))]
    public readonly record struct CustomKey(string Text);

    public sealed class KeyConverter : JsonConverter<CustomKey>
    {
        public static int Reads { get; set; }

        public override CustomKey ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            Reads++;
            return new CustomKey(reader.GetString());
        }

        public override CustomKey Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, CustomKey value, JsonSerializerOptions options) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task PreflightRespectsNumberHandlingAndDefersCustomReads()
    {
        CodeConverter.Reads = 0;
        KeyConverter.Reads = 0;
        await CheckExecution<ProgramOrder>("""
            {"@steps":[{"@func":"Order","@args":[{
                "Amount":"5","Quantities":["1",2],"Code":"ready","Entries":{"one":{"Count":null}},
                "Indexed":{"-1":"ok"},"CustomKeys":{"custom":7}
            }]}]}
            """, order =>
        {
            Assert.Equal(5, order.Amount);
            Assert.Equal([1, 2], order.Quantities);
            Assert.Equal(7, order.Code);
            Assert.Null(order.Entries["one"].Count);
            Assert.Equal("ok", order.Indexed[-1]);
            Assert.Equal(7, order.CustomKeys[new CustomKey("custom")]);
        });
        Assert.Equal(4, CodeConverter.Reads);
        Assert.Equal(4, KeyConverter.Reads);
    }

    [Fact]
    public Task JsonObjectPropertiesKeepSourceOrderAcrossCallsAndLiterals() =>
        CheckExecution<JsonObject>("""
            {"@steps":[{"@func":"Set","@args":[3]},{"@func":"Inspect","@args":[{
                "first":{"@ref":0},"second":9007199254740993,
                "nested":{"inside":{"@func":"Set","@args":[2]},"last":null},
                "flag":true,"items":[],"end":"done"
            }]}]}
            """, obj => Assert.Equal(
                """{"first":3,"second":9007199254740993,"nested":{"inside":2,"last":null},"flag":true,"items":[],"end":"done"}""",
                obj.ToJsonString()));

    [Fact]
    public Task JsonBindingKeepsIntegerTokensBeyondDoublePrecision() =>
        CheckExecution<JsonElement>("""
            {"@steps":[{"@func":"Element","@args":[[9007199254740993,{"id":9007199254740993}]]}]}
            """, result =>
        {
            Assert.Equal(9007199254740993L, result[0].GetInt64());
            Assert.Equal(9007199254740993L, result[1].GetProperty("id").GetInt64());
        });

    [Fact]
    public async Task UntypedNumericLiteralsKeepTheirTokensInMixedAndNestedArrays()
    {
        await CheckExecution<object>("""{"@steps":[{"@func":"Untyped","@args":[9007199254740993]}]}""",
            value => Assert.Equal("9007199254740993", JsonSerializer.Serialize(value)));
        await CheckExecution<IEnumerable<object>>("""
            {"@steps":[
                {"@func":"Set","@args":[3]},
                {"@func":"Sequence","@args":[[9007199254740993,{"@ref":0},[1.01234567890123456789]]]}
            ]}
            """, values => Assert.Equal("[9007199254740993,3,[1.01234567890123456789]]", JsonSerializer.Serialize(values)));
        await CheckExecution<IStringAPI, string>("""
            {"@steps":[{"@func":"concat","@args":[[9007199254740993,{"Key":1}]]}]}
            """, new Api<IStringAPI>(TextApis.Default), text => Assert.Equal("9007199254740993(Key, 1)", text));
    }

    [Fact]
    public Task JsonCollectionElementsKeepDeclaredPolymorphicContracts() =>
        CheckExecution<JsonElement[]>("""
            {"@steps":[
                {"@func":"GetDetail"},
                {"@func":"Details","@args":[[{"@ref":0}]]},
                {"@func":"Elements","@args":[[{"@ref":0},{"@func":"GetDetail"},{"@ref":1}]]}
            ]}
            """, elements =>
        {
            foreach (var element in new[] { elements[0], elements[1], elements[2][0] })
            {
                var item = element.Deserialize<CustomItem>(Api.ArgumentOptions);
                Assert.Equal(37, Assert.IsType<NumberedItem>(item).Revision);
            }
        });

    [Fact]
    public void FunctionCallValidationChecksJsonAndCollectionArguments()
    {
        var api = new Api<IEntryProgram>(new EntryProgram());
        var validator = new FunctionCallValidator<IEntryProgram>(api);
        using var valid = Json.Parse<Program>("""
            {"@steps":[
                {"@func":"Read","@args":[{"Count":1}]},
                {"@func":"Collect","@args":[[{"Count":null}]]},
                {"@func":"Document","@args":[[{"value":null}]]}
            ]}
            """);
        using var invalid = Json.Parse<Program>("""{"@steps":[{"@func":"Sequence","@args":[[null]]}]}""");
        var result = validator.ValidateProgram(valid);
        Assert.True(result.Success, result.Message);
        Assert.False(validator.ValidateProgram(invalid).Success);
    }

    [Theory]
    [InlineData("Inspect", "[1]")]
    [InlineData("Scalar", "{}")]
    [InlineData("Scalar", "[]")]
    [InlineData("Inspect", """{"nested":[{"@ref":1}]}""")]
    [InlineData("Sequence", """[{"@ref":2}]""")]
    [InlineData("Untyped", """{"@func":"Inspect","@args":[{"x":{"@ref":3}}]}""")]
    [InlineData("Order", """{"Names":1}""")]
    [InlineData("Order", """{"Indexed":{"bad":"value"}}""")]
    [InlineData("ById", """{"invalid":2}""")]
    [InlineData("Read", "\"wrong shape\"")]
    [InlineData("Collect", "\"wrong shape\"")]
    [InlineData("Set", "1.7")]
    [InlineData("Set", "2147483648")]
    [InlineData("Set", "\"123\"")]
    [InlineData("Set", """{"@func":"Sqrt","@args":[4]}""")]
    [InlineData("Set", """{"@func":"Inspect","@args":[{}]}""")]
    [InlineData("Read", """{"@func":"Rows","@args":[[]]}""")]
    [InlineData("Numbers", """[{"@func":"Long","@args":[1]}]""")]
    [InlineData("Objects", """[{"@func":"Rows","@args":[[]]}]""")]
    [InlineData("Optional", "null")]
    [InlineData("Optional", "1.7")]
    [InlineData("Dates", """["not a date"]""")]
    [InlineData("Rows", """{"note":1}""")]
    [InlineData("Collect", """["not an entry"]""")]
    [InlineData("Collect", """{"Count":1}""")]
    [InlineData("Collect", "[{}]")]
    [InlineData("Order", """{"Previous":{}}""")]
    [InlineData("Read", """{"Count":1,"Id":{"@ref":0}}""")]
    [InlineData("Order", """{"Indexed":{"1":{"@ref":0}}}""")]
    [InlineData("Order", """{"Quantities":[{"@func":"Inspect","@args":[{}]}]}""")]
    [InlineData("Order", """{"Entries":{"item":{"@func":"Rows","@args":[[]]}}}""")]
    [InlineData("Order", """{"Entries":{"item":{}}}""")]
    [InlineData("Order", """{"Entries":{"item":{"Count":1,"Labels":{"key":2}}}}""")]
    [InlineData("Order", """{"Detail":{"Number":1,"kind":7}}""")]
    [InlineData("Order", """{"Detail":{"Number":1}}""")]
    [InlineData("Order", """{"Detail":{"kind":7,"Revision":"bad"}}""")]
    [InlineData("Order", """{"Amount":"bad"}""")]
    [InlineData("Order", """{"Quantities":["1","bad"]}""")]
    [InlineData("Order", """{"Previous":{"Count":"1"}}""")]
    [InlineData("Collect", """[{"Count":"bad"}]""")]
    [InlineData("Collect", """[{"Count":null,"Scores":[null,"bad"]}]""")]
    [InlineData("Pick", "[256]")]
    [InlineData("Pick", """["Blue"]""")]
    [InlineData("Batches", "[[0,256]]")]
    [InlineData("Batches", """["bad!"]""")]
    [InlineData("Order", """{"Files":{"first":[-1]}}""")]
    [InlineData("Numbers", "[1.5]")]
    [InlineData("OptionalNumbers", "[null]")]
    public async Task WrongLiteralShapesFailBeforeEarlierCallsRun(string method, string argument)
    {
        var implementation = new EntryProgram();
        var api = new Api<IEntryProgram>(implementation);
        using var program = Json.Parse<Program>($$"""
            {"@steps":[{"@func":"Inspect","@args":[{}]},{"@func":"{{method}}","@args":[{{argument}}]}]}
            """);
        Assert.False(new FunctionCallValidator<IEntryProgram>(api).ValidateProgram(program).Success);
        Assert.False(new ProgramValidator<IEntryProgram>(api).ValidateProgram(program).Success);
        Assert.Throws<ProgramException>(() => program.Run(api));
        await Assert.ThrowsAsync<ProgramException>(() => program.RunAsync(api));
        Assert.Throws<ProgramException>(() => CSharpProgramTranspiler.GenerateCode(program, api.Type));
        Assert.Equal(0, implementation.Calls);
    }

    [Fact]
    public Task EnumerableInputsBindPolymorphicLiteralsAndReferences() =>
        CheckExecution<IEnumerable<CustomItem>>("""
            {"@steps":[{"@func":"GetDetail"},{"@func":"Details","@args":[[
                {"kind":7,"Number":null,"Revision":13},{"@ref":0},{"@func":"GetDetail"}
            ]]}]}
            """, entries => Assert.Equal([13, 37, 37], entries.Select(item => Assert.IsType<NumberedItem>(item).Revision)));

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
    public async Task SynchronousInterpreterRejectsNestedAsyncCallsBeforeDispatch()
    {
        var implementation = new EntryProgram();
        var api = new Api<IAsyncEntryProgram>(implementation);
        using var program = Json.Parse<Program>("""
            {"@steps":[
                {"@func":"Order","@args":[{}]},
                {"@func":"Order","@args":[{"Detail":{"@func":"GetDetail"}}]}
            ]}
            """);
        var error = Assert.Throws<NotSupportedException>(() => program.Run(api));
        Assert.Contains(nameof(Program.RunAsync), error.Message);
        Assert.Equal(0, implementation.Calls);

        var order = (ProgramOrder)await program.RunAsync(api);
        Assert.Equal(37, Assert.IsType<NumberedItem>(order.Detail).Revision);
        using var sync = Json.Parse<Program>("""{"@steps":[{"@func":"Order","@args":[{}]}]}""");
        Assert.IsType<ProgramOrder>((object)sync.Run(api));
    }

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
    public Task EmbeddedResultsPreservePublicFieldsAndIgnoreComputedNulls() =>
        CheckExecution<ProgramOrder>("""
            {"@steps":[
                {"@func":"Read","@args":[{"Count":1,"memo":null,"Revision":37}]},
                {"@func":"Order","@args":[{
                    "Previous":{"@ref":0},
                    "Current":{"@func":"Read","@args":[{"Count":2,"memo":null,"Revision":null}]}
                }]}
            ]}
            """, order =>
        {
            Assert.Equal(37, order.Previous.Revision);
            Assert.Null(order.Current.Revision);
            Assert.Null(order.Previous.Memo);
            Assert.Null(order.Current.Memo);
        });

    [Theory]
    [InlineData("null")]
    [InlineData("""{"Count":1,"Id":null}""")]
    [InlineData("""{"Count":1,"Title":null}""")]
    [InlineData("""{"Count":1,"Display":null}""")]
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
    [InlineData("""{"Document":null}""", "Order")]
    [InlineData("""{"Properties":null}""", "Order")]
    [InlineData("""{"Rows":null}""", "Order")]
    [InlineData("[null]", "Untyped")]
    [InlineData("[[null]]", "Document")]
    [InlineData("[null]", "Rows")]
    [InlineData("[[null]]", "Elements")]
    [InlineData("[null]", "Sequence")]
    [InlineData("[null]", "Collect")]
    [InlineData("""[{"Count":1,"Title":null}]""", "Collect")]
    [InlineData("""[{"kind":7,"Revision":null}]""", "Details")]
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
