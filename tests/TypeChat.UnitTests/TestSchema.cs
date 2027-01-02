// Copyright (c) Microsoft. All rights reserved.

using System.Collections.Immutable;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Microsoft.TypeChat.Tests;

public class TestSchema : TypeChatTest
{
    public class Invoice
    {
        public Invoice() { }

        [JsonConstructor]
        public Invoice(int quantity, int id) => (Quantity, Id) = (quantity, id);

        [JsonPropertyName("units")]
        public int Quantity { get; }
        public readonly int Id;
        public int Total => Quantity * 2;
        public readonly int Revision = 8;
        public int Code { get; private set; }
        [JsonInclude] public int Included { get; private set; }
        [JsonIgnore] public int Ignored { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenReading)] public int OutputOnly { get; set; }
        [JsonPropertyName("delivery-note")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Memo { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public int Priority;
    }

    [Fact]
    public void ExportMatchesConstructorAndWritableInputs()
    {
        var validator = new TypeValidator<Invoice>();
        string schema = validator.Schema.Schema.Text;
        var result = validator.Validate("""
            {"units":3,"Id":7,"Total":999,"Revision":52,"Code":99,"Included":6,
             "Ignored":1,"OutputOnly":1,"delivery-note":"hello","Priority":2}
            """);
        Assert.True(result.Success, result.Message);
        Invoice invoice = result.Value;
        Assert.Equal(3, invoice.Quantity);
        Assert.Equal(7, invoice.Id);
        Assert.Equal(6, invoice.Total);
        Assert.Equal(8, invoice.Revision);
        Assert.Equal(0, invoice.Code);
        Assert.Equal(6, invoice.Included);
        Assert.Equal(0, invoice.Ignored);
        Assert.Equal(0, invoice.OutputOnly);
        Assert.Equal("hello", invoice.Memo);
        Assert.Equal(2, invoice.Priority);
        Assert.Contains("units: number;", schema);
        Assert.Contains("Id: number;", schema);
        Assert.Contains("Included: number;", schema);
        Assert.Contains("\"delivery-note\"?: string | null;", schema);
        Assert.Contains("Priority: number;", schema);
        foreach (string name in new[] { "Quantity", "Total", "Revision", "Code", "Ignored", "OutputOnly" })
        {
            Assert.DoesNotContain(name, schema);
        }
    }

    public class CounterSale : Invoice { }

    [Fact]
    public void ParameterlessChildDoesNotRequireBaseConstructorInputs()
    {
        var validator = new TypeValidator<CounterSale>();
        var result = validator.Validate("""{"units":3,"Id":7,"Included":6}""");
        Assert.True(result.Success, result.Message);
        Assert.Equal(0, result.Value.Quantity);
        Assert.Equal(0, result.Value.Id);
        Assert.Equal(6, result.Value.Included);
        string schema = validator.Schema.Schema.Text;
        string child = schema.Substring(schema.IndexOf("interface CounterSale", StringComparison.Ordinal));
        Assert.DoesNotContain("extends Invoice", child);
        Assert.DoesNotContain("units:", child);
        Assert.DoesNotContain("Id:", child);
        Assert.Contains("Included: number;", child);
    }

    public interface IInvoiceApi
    {
        Invoice GetInvoice();
        DefaultNamedItem[] GetItems();
    }

    [Fact]
    public void ApiReturnTypesStillIncludeComputedOutputs()
    {
        string schema = TypescriptExporter.GenerateAPI(typeof(IInvoiceApi)).Schema.Text;
        Assert.Contains("Total: number;", schema);
        Assert.Contains("interface DefaultNamedItem extends NamedItem", schema);
        Assert.Contains("Name: string;", schema);
    }

    public interface IEditInvoiceApi
    {
        Invoice Update(Invoice invoice);
    }

    public class RequestWithPrivateInput
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
        public Item InputOnly { get; set; }
        public int Total => 1;
    }

    public interface IReadRequestApi
    {
        RequestWithPrivateInput Read();
    }

    [Fact]
    public void DirectClassAfterApiEmitsNewInputOnlyDependencies()
    {
        using var writer = new StringWriter();
        var exporter = new TypescriptExporter(writer);
        exporter.ExportAPI(typeof(IReadRequestApi));
        Assert.DoesNotContain("interface Item ", writer.ToString());
        exporter.ExportClass(typeof(RequestWithPrivateInput));
        Assert.Contains("InputOnly: Item;", writer.ToString());
        Assert.Contains("interface Item {", writer.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StandaloneRootAfterResultEmitsTheMissingInputOnce(bool direct)
    {
        using var writer = new StringWriter();
        var exporter = new TypescriptExporter(writer);
        exporter.ExportAPI(typeof(IInvoiceApi));
        string original = writer.ToString();
        Assert.DoesNotContain("interface InvoiceInput", original);
        if (direct)
        {
            exporter.ExportClass(typeof(Invoice));
        }
        else
        {
            TypeExporter<Type> throughBase = exporter;
            throughBase.Export(typeof(Invoice));
        }
        string schema = writer.ToString();
        Assert.StartsWith(original, schema);
        Assert.Matches(@"interface InvoiceInput\s*\{[^}]*units: number;", schema);
        Assert.DoesNotMatch(@"interface InvoiceInput\s*\{[^}]*Total:", schema);
        exporter.Export(typeof(Invoice));
        exporter.ExportClass(typeof(Invoice));
        Assert.Equal(schema, writer.ToString());
        exporter.ExportAPI(typeof(IEditInvoiceApi));
        Assert.Contains("Update(invoice: InvoiceInput): Invoice;", writer.ToString());
        Assert.Single(writer.ToString().Lines(), line => line == "interface InvoiceInput {");
    }

    [Fact]
    public void ReusedExporterAddsTheMissingInputWithoutRepeatingTheResult()
    {
        using var writer = new StringWriter();
        var exporter = new TypescriptExporter(writer);
        exporter.ExportAPI(typeof(IInvoiceApi));
        exporter.ExportAPI(typeof(IEditInvoiceApi));
        exporter.ExportAPI(typeof(ISummaryApi));
        string schema = writer.ToString();
        Assert.Contains("Update(invoice: InvoiceInput): Invoice;", schema);
        Assert.Contains("Process(invoice: InvoiceInput): Summary;", schema);
        Assert.Contains("Extra: InvoiceInput2;", schema);
        Assert.Matches(@"interface InvoiceInput\s*\{[^}]*units: number;", schema);
        Assert.DoesNotMatch(@"interface InvoiceInput\s*\{[^}]*Total:", schema);
        Assert.Single(schema.Lines(), line => line == "interface Invoice {");
        Assert.Single(schema.Lines(), line => line == "interface InvoiceInput {");
    }

    public class Summary { }
    public class DetailSummary : Summary
    {
        public Invoice Receipt { get; set; }
        public InvoiceInput Extra { get; set; }
    }
    public class ExtendedSummary : DetailSummary { }

    public class InvoiceInput
    {
        public int Code { get; set; }
    }
    public interface ISummaryApi
    {
        Summary Process(Invoice invoice);
    }

    [Fact]
    public void DiscoveredResultMembersParticipateInSplittingAndNameAllocation()
    {
        string schema = TypescriptExporter.GenerateAPI(typeof(ISummaryApi)).Schema.Text;
        Assert.Contains("Process(invoice: InvoiceInput2): Summary;", schema);
        Assert.Contains("Receipt: Invoice;", schema);
        Assert.Contains("Extra: InvoiceInput;", schema);
        Assert.Matches(@"interface InvoiceInput\s*\{[^}]*Code: number;", schema);
        Assert.Matches(@"interface Invoice\s*\{[^}]*Total: number;", schema);
        Assert.DoesNotMatch(@"interface InvoiceInput2\s*\{[^}]*Total:", schema);
        Assert.Matches(@"interface ExtendedSummary\s*\{[^}]*\$type: 'ExtendedSummary';[^}]*Receipt: Invoice;", schema);
    }

    [Fact]
    public void StandaloneSchemaAfterApiUsesInputMembersForItsDependencies()
    {
        using var writer = new StringWriter();
        var exporter = new TypescriptExporter(writer);
        exporter.ExportAPI(typeof(IInvoiceApi));
        exporter.Export(typeof(DetailSummary));
        string schema = writer.ToString();
        Assert.Contains("GetInvoice(): Invoice;", schema);
        Assert.Contains("Receipt: InvoiceInput2;", schema);
        Assert.Matches(@"interface Invoice\s*\{[^}]*Total: number;", schema);
        Assert.DoesNotMatch(@"interface InvoiceInput2\s*\{[^}]*Total:", schema);
    }

    public class ApiEntry
    {
        public string? Memo { get; set; }
        public string? DisplayMemo => Memo;
        [AllowNull] public string Alias { get; set; }
        public required string? Label { get; init; }
        [JsonRequired] public int? Count { get; set; }
        [Required] public string? Name { get; set; }
    }

    public interface IEntryApi
    {
        void Save(ApiEntry entry);
        ApiEntry Read();
        Task<ILists<string?>> RoundTrip(ILists<string?> input);
    }

    [Fact]
    public void ReferencedApiClassesRetainNullSeparatelyFromOmission()
    {
        var schema = TypescriptExporter.GenerateAPI(typeof(IEntryApi)).Schema.Text;
        Assert.Contains("Save(entry: ApiEntryInput): void;", schema);
        Assert.DoesNotMatch(@"interface ApiEntryInput\s*\{[^}]*DisplayMemo", schema);
        Assert.Matches(@"interface ApiEntryInput\s*\{[^}]*Alias\?: string \| null;", schema);
        Assert.Matches(@"interface ApiEntry\s*\{[^}]*Alias: string;", schema);
        Assert.Contains("Memo?: string | null;", schema);
        Assert.Matches(@"interface ApiEntry\s*\{[^}]*DisplayMemo\?: string \| null;", schema);
        Assert.Contains("Label: string | null;", schema);
        Assert.Contains("Count: number | null;", schema);
        Assert.Contains("Name: string;", schema);
        Assert.Contains("RoundTrip(input: string[][]): ((string | null)[] | null)[];", schema);
    }

    public class RequiredValue
    {
        [Required] public string? Name { get; set; }
    }

    public class ElementValues
    {
        public JsonElement Data { get; set; }
        public JsonElement[] Items { get; set; }
        public Dictionary<string, JsonElement> Map { get; set; }
    }

    public interface IResultApi
    {
        RequiredValue Save(RequiredValue entry);
        JsonElement Get();
        Task<JsonElement> GetAsync();
        ElementValues RoundTrip(ElementValues values);
        JsonElement[] List();
    }

    [Fact]
    public void RequiredAnnotationsConstrainOnlyInputs()
    {
        Assert.Equal(JsonValueKind.Null, JsonSerializer.SerializeToElement(new RequiredValue()).GetProperty("Name").ValueKind);
        var schema = TypescriptExporter.GenerateAPI(typeof(IResultApi)).Schema.Text;
        Assert.Contains("Save(entry: RequiredValueInput): RequiredValue;", schema);
        Assert.Matches(@"interface RequiredValueInput\s*\{[^}]*Name: string;", schema);
        Assert.Matches(@"interface RequiredValue\s*\{\s*Name\?: string \| null;", schema);
    }

    [Fact]
    public void JsonElementResultsIncludeJsonNullWithoutRelaxingInputs()
    {
        var jsonNull = JsonSerializer.SerializeToElement<object?>(null);
        var values = new ElementValues { Data = jsonNull, Items = [jsonNull], Map = new() { ["a"] = jsonNull } };
        var wire = JsonSerializer.SerializeToElement(values);
        Assert.Equal(JsonValueKind.Null, wire.GetProperty("Data").ValueKind);
        Assert.Equal(JsonValueKind.Null, wire.GetProperty("Items")[0].ValueKind);
        Assert.Equal(JsonValueKind.Null, wire.GetProperty("Map").GetProperty("a").ValueKind);

        string schema = TypescriptExporter.GenerateAPI(typeof(IResultApi)).Schema.Text;
        Assert.Contains("Get(): JsonElement | null;", schema);
        Assert.Contains("GetAsync(): JsonElement | null;", schema);
        Assert.Contains("List(): (JsonElement | null)[];", schema);
        Assert.Contains("RoundTrip(values: ElementValuesInput): ElementValues;", schema);
        Assert.Matches(@"interface ElementValuesInput\s*\{[^}]*Data: JsonElement;[^}]*Items: JsonElement\[\];[^}]*Map: Record<string, JsonElement>;", schema);
        Assert.Matches(@"interface ElementValues\s*\{[^}]*Data: JsonElement \| null;[^}]*Items: \(JsonElement \| null\)\[\];[^}]*Map: Record<string, JsonElement \| null>;", schema);
    }

    public interface IAnnotatedApi
    {
        [return: MaybeNull] string Find();
        [return: NotNull] string? Read();
        [return: NotNull] int? Count();
        Task<string?> ReadAsync();
        void Copy([AllowNull] string first, [DisallowNull] string? last);
    }

    [Fact]
    public void ApiReturnsUseReadAnnotationsAndArgumentsRequireEveryPosition()
    {
        string schema = TypescriptExporter.GenerateAPI(typeof(IAnnotatedApi)).Schema.Text;
        Assert.Contains("Find(): string | null;", schema);
        Assert.Contains("Read(): string;", schema);
        Assert.Contains("Count(): number;", schema);
        Assert.Contains("ReadAsync(): string | null;", schema);
        Assert.Contains("Copy(first: string, last: string): void;", schema);
    }

    public class AnnotatedNumber
    {
        [DisallowNull] public int? Value { get; set; }
    }

    public interface ITaskInput { bool Use(Task<string> value); }
    public interface ITaskListInput { bool Use(List<Task<string>> values); }

    [Theory]
    [InlineData(typeof(ITaskInput))]
    [InlineData(typeof(ITaskListInput))]
    public void AutomaticSchemasDoNotAdvertiseTaskInputsAsTheirResults(Type type)
    {
        var error = Assert.Throws<SchemaException>(() => TypescriptExporter.GenerateAPI(type));
        Assert.Equal(SchemaException.ErrorCode.UnsupportedType, error.Code);
        Assert.Contains("Task", error.Message);
        Assert.Contains("input", error.Message);
    }

    [Fact]
    public void NullableValueTypeRespectsDisallowNullOnInput()
    {
        string schema = TypescriptExporter.GenerateSchema(typeof(AnnotatedNumber)).Schema.Text;
        Assert.Contains("Value: number;", schema);
        Assert.Throws<ProgramException>(() => Api.BindResult(typeof(AnnotatedNumber), JsonNode.Parse("""{"Value":null}""")));
    }

    public class ConditionalValues
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int Count { get; set; }

        [JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Label { get; set; }
    }

    public interface IConditionalApi
    {
        ConditionalValues Update(ConditionalValues values);
    }

    public interface IWriteValuesApi
    {
        void Save(ConditionalValues values);
    }

    [Fact]
    public void ReusedExporterKeepsEarlierInputReferencesStableUntilCleared()
    {
        using var writer = new StringWriter();
        var exporter = new TypescriptExporter(writer);
        exporter.ExportAPI(typeof(IWriteValuesApi));
        exporter.ExportAPI(typeof(IConditionalApi));
        string schema = writer.ToString();
        Assert.Contains("Save(values: ConditionalValues): void;", schema);
        Assert.Contains("Update(values: ConditionalValues): ConditionalValuesResult;", schema);
        Assert.Matches(@"interface ConditionalValuesResult\s*\{[^}]*Count\?: number;", schema);
        Assert.Single(schema.Lines(), line => line == "interface ConditionalValues {");

        exporter.Clear();
        writer.GetStringBuilder().Clear();
        exporter.ExportAPI(typeof(IConditionalApi));
        Assert.Equal(TypescriptExporter.GenerateAPI(typeof(IConditionalApi)).Schema.Text, writer.ToString());
    }

    [Fact]
    public void ConditionalWritesAffectOnlyTheResultShape()
    {
        var values = JsonSerializer.Deserialize<ConditionalValues>("""{"Count":0,"Label":null}""");
        Assert.Equal("{}", JsonSerializer.Serialize(values));
        values.Count = 1;
        values.Label = "";
        var serialized = JsonSerializer.SerializeToElement(values);
        Assert.Equal(1, serialized.GetProperty("Count").GetInt32());
        Assert.Equal("", serialized.GetProperty("Label").GetString());

        string schema = TypescriptExporter.GenerateAPI(typeof(IConditionalApi)).Schema.Text;
        Assert.Contains("Update(values: ConditionalValuesInput): ConditionalValues;", schema);
        Assert.Matches(@"interface ConditionalValuesInput\s*\{[^}]*Count: number;[^}]*Label: string \| null;", schema);
        Assert.Matches(@"interface ConditionalValues\s*\{[^}]*Count\?: number;[^}]*Label\?: string;", schema);
    }

    [Fact]
    public void ArrayArgumentsExcludeBareNullsWithoutChangingMembersOrResults()
    {
        string schema = TypescriptExporter.GenerateAPI(typeof(IEntryProgram)).Schema.Text;
        Assert.Contains("Save(entries: ProgramEntryInput[]): (ProgramEntry | null)[];", schema);
        Assert.Contains("SaveRows(rows: ProgramEntryInput[][]): (ProgramEntry | null)[][];", schema);
        Assert.Contains("Scores: (number | null)[];", schema);
        Assert.Contains("Labels: Record<string, string | null>;", schema);
        Assert.Contains("Payload: JsonElement;", schema);
        Assert.Contains("Data: JsonElement;", schema);
        Assert.DoesNotContain("ValueKind: JsonValueKind;", schema);
    }

    [Fact]
    public void FreeFormArgumentArraysSwitchToOrdinaryJsonOnlyInsideObjects()
    {
        string schema = TypescriptExporter.GenerateAPI(typeof(IEntryProgram)).Schema.Text;
        Assert.Contains("Untyped(value: JsonArgument): JsonElement | null;", schema);
        Assert.Contains("Element(value: JsonArgument): JsonElement | null;", schema);
        Assert.Contains("Elements(values: JsonArgument[]): (JsonElement | null)[];", schema);
        Assert.Contains("Sequence(values: JsonArgument[]): (JsonElement | null)[];", schema);
        Assert.Contains("Document(value: JsonArgument): JsonElement | null;", schema);
        Assert.Contains("Rows(values: JsonArgument[]): (JsonElement | null)[];", schema);
        Assert.Contains("Properties: Record<string, JsonElement | null>;", schema);
        Assert.Contains("type JsonArgument = string | number | boolean | { [key: string]: JsonElement | null } | JsonArgument[];", schema);
        Assert.DoesNotContain("interface JsonNode", schema);
        Assert.DoesNotContain("JsonNodeOptions", schema);
    }

    [Fact]
    public void ExtensionDataIsAnIndexSignatureNotANamedDictionary()
    {
        string schema = TypescriptExporter.GenerateAPI(typeof(TestNullableProgram.IExtensionProgram)).Schema.Text;
        Assert.Contains("Capture(entry: ExtensionEntry): ExtensionEntry;", schema);
        Assert.Contains("Title: string;", schema);
        Assert.DoesNotContain("Extra:", schema);
        Assert.Matches(@"interface ExtensionEntry\s*\{[^}]*\[key: string\]: JsonElement \| null;", schema);
        Assert.Matches(@"interface NullableExtensions\s*\{[^}]*\[key: string\]: JsonElement \| null;", schema);
        Assert.Matches(@"interface StrictExtensionsInput\s*\{[^}]*\[key: string\]: JsonElement;", schema);
        Assert.Matches(@"interface StrictExtensions\s*\{[^}]*\[key: string\]: JsonElement \| null;", schema);
    }

    public record WrappedValue(JsonValue[] Values)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public JsonNode? Optional { get; init; }
        public object Boxed { get; init; }
    }

    public interface IWrappedValueApi
    {
        WrappedValue Echo(WrappedValue value);
    }

    [Fact]
    public void JsonValueOutputsCanCarryMoreThanScalarInputs()
    {
        using var document = JsonDocument.Parse("null");
        var token = JsonValue.Create(document);
        Assert.NotNull(token);
        var value = new WrappedValue([token]) { Optional = token, Boxed = document.RootElement };
        var json = JsonSerializer.SerializeToElement(value);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("Values")[0].ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("Optional").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("Boxed").ValueKind);

        string schema = TypescriptExporter.GenerateAPI(typeof(IEntryProgram)).Schema.Text;
        Assert.Contains("Scalar(value: (string | number | boolean)): JsonElement | null;", schema);
        Assert.Contains("WrappedEntry(): JsonElement | null;", schema);
        schema = TypescriptExporter.GenerateAPI(typeof(IWrappedValueApi)).Schema.Text;
        Assert.Contains("Echo(value: WrappedValueInput): WrappedValue;", schema);
        Assert.Matches(@"interface WrappedValueInput\s*\{[^}]*Values: \(string \| number \| boolean\)\[\];[^}]*Boxed: JsonElement;", schema);
        Assert.Matches(@"interface WrappedValue\s*\{[^}]*Values: \(JsonElement \| null\)\[\];[^}]*Optional\?: JsonElement \| null;[^}]*Boxed: JsonElement \| null;", schema);
    }

    [Fact]
    public void DiscriminatorsBelongToTheDeclaredBaseNotTheRuntimeClass()
    {
        var detail = new NumberedItem();
        Assert.Equal(7, JsonSerializer.SerializeToElement<CustomItem>(detail).GetProperty("kind").GetInt32());
        Assert.Equal("numbered", JsonSerializer.SerializeToElement<AlternateItem>(detail).GetProperty("alternateKind").GetString());

        foreach (string schema in new[]
        {
            TypescriptExporter.GenerateAPI(typeof(IEntryProgram)).Schema.Text,
            TypescriptExporter.GenerateSchema(typeof(ProgramOrder)).Schema.Text
        })
        {
            Assert.Matches(@"type CustomItem =\s*\| \{ kind: 7; \} & NumberedItem;", schema);
            Assert.Matches(@"type AlternateItem =\s*\| \{ alternateKind: ""numbered""; \} & NumberedItem;", schema);
            Assert.Contains("""{ $type: "Pizza"; } & PizzaItem""", schema);
            Assert.DoesNotContain("$type: 'NumberedItem'", schema);
            Assert.DoesNotContain("extends AlternateItem", schema);
        }
    }

    [JsonPolymorphic(TypeDiscriminatorPropertyName = "item-kind")]
    [JsonDerivedType(typeof(TaggedLine), "order\"line")]
    public interface ITaggedLine { }

    public record TaggedLine(int Quantity) : ITaggedLine
    {
        public int Total => Quantity * 2;
    }

    public interface ITaggedApi
    {
        ITaggedLine Save(ITaggedLine item);
    }

    [Fact]
    public void RegisteredVariantsUseTheirOwnInputAndResultMembers()
    {
        string schema = TypescriptExporter.GenerateAPI(typeof(ITaggedApi)).Schema.Text;
        Assert.Contains("Save(item: ITaggedLineInput): ITaggedLine;", schema);
        Assert.Contains("""{ "item-kind": "order\u0022line"; } & TaggedLineInput;""", schema);
        Assert.Contains("""{ "item-kind": "order\u0022line"; } & TaggedLine;""", schema);
        Assert.DoesNotMatch(@"interface TaggedLineInput\s*\{[^}]*Total:", schema);
        Assert.Matches(@"interface TaggedLine\s*\{[^}]*Total: number;", schema);
    }

    [Fact]
    public void ConcretePolymorphicBasesStillAllowUntaggedBaseValues()
    {
        string schema = TypescriptExporter.GenerateSchema(typeof(Drawing)).Schema.Text;
        Assert.Matches(@"type Shape =\s*\| \{[^}]*\$type\?: never;[^}]*Id: string;", schema);
        Assert.Contains("""{ $type: "Circle"; } & Circle""", schema);
        Assert.Matches(@"interface Circle\s*\{[^}]*Id: string;", schema);
    }

    [JsonDerivedType(typeof(TaggedEntry), "tagged")]
    public class OpenEntry
    {
        public int Id { get; set; }
        [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; } = [];
    }

    public class TaggedEntry : OpenEntry { }

    [Fact]
    public void OptionalDiscriminatorDoesNotWidenTheExtensionIndex()
    {
        string schema = TypescriptExporter.GenerateSchema(typeof(OpenEntry)).Schema.Text;
        Assert.Matches(@"type OpenEntry =\s*\| \{\s*\$type\?: never;\s*\} & \{[^}]*\[key: string\]: JsonElement \| null;", schema);
        Assert.Contains("""{ $type: "tagged"; } & TaggedEntry""", schema);
        Assert.DoesNotContain("undefined", schema);
    }

    [JsonDerivedType(typeof(Middle), "middle")]
    public abstract class Root
    {
        public int Id { get; set; }
    }

    [JsonDerivedType(typeof(Leaf), "leaf")]
    public class Middle : Root
    {
        public int Count { get; set; }
        public int Total => Count * 2;
    }

    public class Leaf : Middle
    {
        public string Text { get; set; }
    }

    public interface IHierarchyApi
    {
        Root Save(Root item);
        Middle Update(Middle item);
    }

    [Fact]
    public void OuterVariantUsesConcreteMembersNotTheInnerDiscriminator()
    {
        var middle = new Middle { Id = 1, Count = 2 };
        var wire = JsonSerializer.SerializeToElement<Root>(middle);
        Assert.Equal("middle", wire.GetProperty("$type").GetString());
        Assert.Equal(4, wire.GetProperty("Total").GetInt32());
        Assert.False(JsonSerializer.SerializeToElement(middle).TryGetProperty("$type", out _));
        Assert.Equal("leaf", JsonSerializer.SerializeToElement<Middle>(new Leaf()).GetProperty("$type").GetString());

        string schema = TypescriptExporter.GenerateAPI(typeof(IHierarchyApi)).Schema.Text;
        Assert.Matches(@"type RootInput =\s*\| \{\s*\$type: ""middle"";[^}]*Count: number;[^}]*Id: number;", schema);
        Assert.DoesNotMatch(@"type RootInput =[^}]*Total:", schema);
        Assert.Matches(@"type Root =\s*\| \{\s*\$type: ""middle"";[^}]*Total: number;", schema);
        Assert.Contains("""{ $type: "leaf"; } & Leaf""", schema);
        Assert.DoesNotContain("""{ $type: "middle"; } & Middle""", schema);
    }

    public record Line(int Quantity)
    {
        public int Total => Quantity * 2;
    }

    public record Batches(Dictionary<string, ArraySegment<Line>?> Groups);

    public interface IBatchApi
    {
        ImmutableArray<Line>? Save(ImmutableArray<Line>? items);
        Batches Echo(Batches batches);
    }

    [Fact]
    public void NullableCollectionStructsPreserveTheElementProjection()
    {
        ImmutableArray<Line>? items = ImmutableArray.Create(new Line(3));
        Assert.Equal(6, JsonSerializer.SerializeToElement(items)[0].GetProperty("Total").GetInt32());
        string schema = TypescriptExporter.GenerateAPI(typeof(IBatchApi)).Schema.Text;
        Assert.Contains("Save(items: LineInput[]): Line[] | null;", schema);
        Assert.Contains("Echo(batches: BatchesInput): Batches;", schema);
        Assert.Contains("Groups: Record<string, LineInput[] | null>;", schema);
        Assert.Contains("Groups: Record<string, Line[] | null>;", schema);
        Assert.DoesNotMatch(@"interface LineInput\s*\{[^}]*Total:", schema);
        Assert.Matches(@"interface Line\s*\{[^}]*Total: number;", schema);
    }

    public class Cart
    {
        [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
        public List<Line> Lines { get; } = new();
        public List<Line> Summary { get; } = new();
    }

    [Fact]
    public void ExportKeepsPopulatedCollectionsAndRecordInputs()
    {
        var validator = new TypeValidator<Cart>();
        var result = validator.Validate("""{"Lines":[{"Quantity":2}],"Summary":[{"Quantity":4}]}""");
        Assert.True(result.Success, result.Message);
        Assert.Equal(2, Assert.Single(result.Value.Lines).Quantity);
        Assert.Empty(result.Value.Summary);
        string schema = validator.Schema.Schema.Text;
        Assert.Contains("Lines: Line[];", schema);
        Assert.Contains("Quantity: number;", schema);
        Assert.DoesNotContain("Total", schema);
        Assert.DoesNotContain("Summary", schema);
    }

    [Fact]
    public void PopulatedGettersAllowNullElementsButNotNullReplacement()
    {
        const string names = "Names?: (string | null)[];";
        Assert.Contains(names, TypescriptExporter.GenerateSchema(typeof(ProgramOrder)).Schema.Text);
        string schema = TypescriptExporter.GenerateAPI(typeof(IEntryProgram)).Schema.Text;
        Assert.Contains("Order(order: ProgramOrderInput): ProgramOrder;", schema);
        Assert.Matches(@"interface ProgramOrderInput\s*\{[^}]*Names\?: \(string \| null\)\[\];", schema);
        Assert.DoesNotMatch(@"interface ProgramOrderInput\s*\{[^}]*Unbound", schema);
        Assert.Matches(@"interface ProgramOrder\s*\{[^}]*Unbound: \(string \| null\)\[\];", schema);
        Assert.Contains("Read(entry: ProgramEntryInput): ProgramEntry;", schema);
    }

    public class Item
    {
        public Item() { }
        protected Item(int key) => Key = key;
        public int Key { get; }
        public int Price { get; init; }
    }

    public class OrderItem : Item
    {
        public OrderItem(int key) : base(key) { }
    }

    [Fact]
    public void DerivedConstructorCanBindAnInheritedGetter()
    {
        var validator = new TypeValidator<OrderItem>();
        var result = validator.Validate("""{"Key":3,"Price":10}""");
        Assert.True(result.Success, result.Message);
        Assert.Equal(3, result.Value.Key);
        Assert.Equal(10, result.Value.Price);
        string schema = validator.Schema.Schema.Text;
        Assert.Contains("interface OrderItem extends Item", schema);
        Assert.Matches(@"interface Item\s*\{\s*Price: number;\s*\}", schema);
        Assert.Matches(@"interface OrderItem extends Item\s*\{[^}]*Key: number;", schema);
    }

    public class NamedItem(string name)
    {
        public string Name { get; } = name;
    }

    public class DefaultNamedItem(string? name) : NamedItem(name ?? "default") { }
    public class SameNamedItem(string name) : NamedItem(name) { }

    public interface INamedItemApi
    {
        Invoice Save(DefaultNamedItem[] items);
        SameNamedItem Copy(SameNamedItem item);
    }

    public interface ISiblingApi
    {
        DefaultNamedItem Copy(SameNamedItem item);
    }

    [Fact]
    public void ReturnOnlySiblingKeepsItsGetterContract()
    {
        string schema = TypescriptExporter.GenerateAPI(typeof(ISiblingApi)).Schema.Text;
        Assert.Contains("interface DefaultNamedItem extends NamedItem", schema);
        Assert.Contains("Name: string;", schema);
        Assert.DoesNotContain("Name?: string | null;", schema);
    }

    public class NamedPage
    {
        public DefaultNamedItem[] Items { get; set; }
        public NamedPage? Next { get; set; }
    }

    // A discovered subclass already owns the natural input name.
    public class NamedPageInput : NamedPage { }

    public interface IPageApi
    {
        Task<NamedPage> Update(NamedPage page);
    }

    [Fact]
    public void NestedConstructorDifferencesPropagateThroughSharedApiTypes()
    {
        string schema = TypescriptExporter.GenerateAPI(typeof(IPageApi)).Schema.Text;
        Assert.Contains("interface NamedPageInput extends NamedPage", schema);
        Assert.Contains("Update(page: NamedPageInput2): NamedPage;", schema);
        Assert.Matches(@"interface NamedPageInput2\s*\{[^}]*Items: DefaultNamedItemInput\[\];", schema);
        Assert.Contains("Next?: NamedPageInput2 | null;", schema);
        Assert.Matches(@"interface NamedPage\s*\{[^}]*Items: DefaultNamedItem\[\];", schema);
        Assert.Contains("Next?: NamedPage | null;", schema);
        Assert.Matches(@"interface DefaultNamedItemInput\s*\{[^}]*Name\?: string \| null;", schema);
        Assert.Contains("interface DefaultNamedItem extends NamedItem", schema);
    }

    [Fact]
    public void ApiInputsUseConcreteConstructorsWithoutLosingComputedOutputs()
    {
        string schema = TypescriptExporter.GenerateAPI(typeof(INamedItemApi)).Schema.Text;
        Assert.Matches(@"interface DefaultNamedItem\s*\{[^}]*Name\?: string \| null;", schema);
        Assert.Contains("interface SameNamedItem extends NamedItem", schema);
        Assert.Matches(@"interface Invoice\s*\{[^}]*Total: number;", schema);
    }

    [Fact]
    public void DerivedConstructorCanAcceptNullForAnInheritedGetter()
    {
        var validator = new TypeValidator<DefaultNamedItem>();
        string schema = validator.Schema.Schema.Text;
        Assert.Matches(@"interface NamedItem\s*\{[^}]*Name: string;", schema);
        Assert.Matches(@"interface DefaultNamedItem\s*\{[^}]*Name\?: string \| null;", schema);
        Assert.Contains("interface SameNamedItem extends NamedItem", schema);
        var result = validator.Validate("""{"Name":null}""");
        Assert.True(result.Success, result.Message);
        Assert.Equal("default", result.Value.Name);
    }

    public class NamedBatch(string[] names)
    {
        public string[] Names { get; } = names;
    }

    public class DefaultNamedBatch(string?[] names) : NamedBatch(names.Select(name => name ?? "default").ToArray()) { }

    [Fact]
    public void InheritedConstructorInputsCompareElementNullability()
    {
        var schema = TypescriptExporter.GenerateSchema(typeof(DefaultNamedBatch)).Schema.Text;
        Assert.Matches(@"interface DefaultNamedBatch\s*\{[^}]*Names: \(string \| null\)\[\];", schema);
    }

    [Fact]
    public void ExportBasic()
    {
        TypeSchema schema = TypescriptExporter.GenerateSchema(typeof(SentimentResponse));
        ValidateBasic(typeof(SentimentResponse), schema);
        Assert.True(schema.Schema.Text.Contains("sentiment"));

        schema = TypescriptExporter.GenerateSchema(typeof(Order), TestVocabs.All());
        ValidateBasic(typeof(Order), schema);

        var lines = schema.Schema.Text.Lines();
        Assert.True(lines.ContainsSubstring("coffee", "CoffeeOrder[]"));
        Assert.True(lines.ContainsSubstring("desserts", "DessertOrder[]"));
        Assert.True(lines.ContainsSubstring("fruits", "FruitOrder[]"));
    }

    public class NullableInputs
    {
        [JsonRequired]
        public int? Count { get; set; }
        public required string? Label { get; init; }
        public int? Optional;
        public int?[] Values { get; set; }
        public List<string?[]?>? Rows { get; set; }
        public Dictionary<string, int?> Map { get; set; }
        [JsonVocab("red | blue")]
        public string? Color { get; set; }
    }

    [Fact]
    public void RequiredPresenceIsIndependentOfNullableValues()
    {
        var validator = new TypeValidator<NullableInputs>();
        string schema = validator.Schema.Schema.Text;
        Assert.Contains("Count: number | null;", schema);
        Assert.Contains("Label: string | null;", schema);
        Assert.Contains("Optional?: number | null;", schema);
        Assert.Contains("Values: (number | null)[];", schema);
        Assert.Contains("Rows?: ((string | null)[] | null)[] | null;", schema);
        Assert.Contains("Map: Record<string, number | null>;", schema);
        Assert.Contains("Color?: 'red' | 'blue' | null;", schema);

        var result = validator.Validate("""
            {"Count":null,"Label":null,"Values":[null,3],"Rows":[null,["x",null]],"Map":{"key":null},"Color":null}
            """);
        Assert.True(result.Success, result.Message);
        Assert.Null(result.Value.Values[0]);
        Assert.Null(result.Value.Rows[1][1]);
        Assert.False(validator.Validate("""{"Label":null}""").Success);
        Assert.False(validator.Validate("""{"Count":null}""").Success);
        Assert.False(validator.Validate("""{"Label":null,"Count":null,"Values":["not a number"]}""").Success);
    }

    public class ConstrainedInputs
    {
        [Required] public int? Count { get; set; }
        [Required, JsonRequired] public string? Name { get; set; }
        [Required] public string?[]? Tags { get; set; }
    }

    [Fact]
    public void RequiredConstraintsExcludeNullOnlyOnTheAnnotatedMember()
    {
        var validator = new TypeValidator<ConstrainedInputs>();
        string schema = validator.Schema.Schema.Text;
        Assert.Contains("Count: number;", schema);
        Assert.Contains("Name: string;", schema);
        Assert.Contains("Tags: (string | null)[];", schema);

        var result = validator.Validate("""{"Count":null,"Name":"item","Tags":[null]}""");
        Assert.True(result.Success, result.Message);
        var constraints = new ConstraintsValidator<ConstrainedInputs>();
        Assert.False(constraints.Validate(result.Value).Success);
        result.Value.Count = 1;
        Assert.True(constraints.Validate(result.Value).Success);
    }

    public class StringMap<T> : Dictionary<string, T> { }
    public class TaggedList<TTag, TItem> : List<TItem> { }
    public class GroupMap<T> : Dictionary<string, List<T>> { }

    public class CollectionInputs
    {
        public StringMap<string?> Map { get; set; }
        public TaggedList<string, string?> Values { get; set; }
        public TaggedList<string?, string> Names { get; set; }
        public GroupMap<string?> Groups { get; set; }
    }

    [Fact]
    public void CollectionAnnotationsFollowTheImplementedInterfaceNotTheDeclaredArgumentOrder()
    {
        var validator = new TypeValidator<CollectionInputs>();
        string schema = validator.Schema.Schema.Text;
        Assert.Contains("Map: Record<string, string | null>;", schema);
        Assert.Contains("Values: (string | null)[];", schema);
        Assert.Contains("Names: string[];", schema);
        Assert.Contains("Groups: Record<string, (string | null)[]>;", schema);
        var result = validator.Validate("""
            {"Map":{"key":null},"Values":[null],"Names":["x"],"Groups":{"group":[null]}}
            """);
        Assert.True(result.Success, result.Message);
        Assert.Null(result.Value.Map["key"]);
        Assert.Null(Assert.Single(result.Value.Values));
        Assert.Null(Assert.Single(result.Value.Groups["group"]));
    }

    public class Names : List<string?> { }
    public class MoreNames : Names { }
    public class OptionalItems<T> : List<T?> where T : class { }
    public class OptionalGroups<T> : Dictionary<int, List<T?>?> where T : class { }
    public class NamedValues<T> : StringMap<T?> where T : class { }

    public class DerivedCollections
    {
        public MoreNames Names { get; set; }
        public OptionalItems<string> Items { get; set; }
        public OptionalGroups<string> Groups { get; set; }
        public NamedValues<string> Values { get; set; }
        public StringMap<List<string?>?> Other { get; set; }
    }

    [Fact]
    public void BaseCollectionAnnotationsCombineWithSuppliedArguments()
    {
        var validator = new TypeValidator<DerivedCollections>();
        string schema = validator.Schema.Schema.Text;
        Assert.Contains("Names: (string | null)[];", schema);
        Assert.Contains("Items: (string | null)[];", schema);
        Assert.Contains("Groups: Record<number, (string | null)[] | null>;", schema);
        Assert.Contains("Values: Record<string, string | null>;", schema);
        Assert.Contains("Other: Record<string, (string | null)[] | null>;", schema);
        var result = validator.Validate("""
            {"Names":[null],"Items":[null],"Groups":{"1":[null],"2":null},"Values":{"x":null},"Other":{"y":[null]}}
            """);
        Assert.True(result.Success, result.Message);
        Assert.Null(Assert.Single(result.Value.Names));
        Assert.Null(Assert.Single(result.Value.Items));
        Assert.Null(Assert.Single(result.Value.Groups[1]));
        Assert.Null(result.Value.Groups[2]);
        Assert.Null(result.Value.Values["x"]);
    }

    public interface INames : IEnumerable<string?> { }
    public interface ILines : IEnumerable<Line?> { }
    public interface ILookup<T> : IReadOnlyDictionary<int, T?> where T : class { }
    public interface ILists<T> : IEnumerable<List<T>?> { }
    public interface IMoreNames : INames { }
    public interface IMoreLists<T> : ILists<T?> where T : class { }
    public interface ITaggedLists<T, TTag> : IMoreLists<T> where T : class { }
    public interface IMoreValues<T> : IReadOnlyDictionary<int, List<T?>?> where T : class { }
    public interface ITaggedValues<TTag, T> : IMoreValues<T> where T : class { }

    public class InterfaceCollections
    {
        public INames Names { get; set; }
        public ILookup<string> Lookup { get; set; }
        public ILists<string?> Nested { get; set; }
        public ILists<string> NonNullElements { get; set; }
        public IMoreNames MoreNames { get; set; }
        public ITaggedLists<string, int> Tagged { get; set; }
        public ITaggedValues<int, string> Values { get; set; }
    }

    [Fact]
    public void InterfaceAnnotationsApplyToTheRightUseOfEachType()
    {
        string schema = TypescriptExporter.GenerateSchema(typeof(InterfaceCollections)).Schema.Text;
        Assert.Contains("Names: (string | null)[];", schema);
        Assert.Contains("Lookup: Record<number, string | null>;", schema);
        Assert.Contains("Nested: ((string | null)[] | null)[];", schema);
        Assert.Contains("NonNullElements: (string[] | null)[];", schema);
    }

    [Fact]
    public void InterfaceAnnotationsFollowIntermediateDeclarations()
    {
        string schema = TypescriptExporter.GenerateSchema(typeof(InterfaceCollections)).Schema.Text;
        Assert.Contains("MoreNames: (string | null)[];", schema);
        Assert.Contains("Tagged: ((string | null)[] | null)[];", schema);
        Assert.Contains("Values: Record<number, (string | null)[] | null>;", schema);
    }

    [Fact]
    public void RetryInterfaceMetadataWhenTheAssemblyFileReturns()
    {
        var type = new RetryableInterface(typeof(ILines));
        Assert.Throws<FileNotFoundException>(() => TypescriptExporter.GenerateSchema(type));
        type.Available = true;
        Assert.Contains("interface Line {", TypescriptExporter.GenerateSchema(type).Schema.Text);
    }

    // Simulate a missing path without modifying or locking an assembly used by other tests.
    private sealed class RetryableInterface(Type type) : TypeDelegator(type)
    {
        public bool Available { get; set; }
        public override Module Module => Available ? base.Module : new MissingModule();
        public override int MetadataToken => typeImpl.MetadataToken;
        public override Type[] GetGenericArguments() => typeImpl.GetGenericArguments();

        private sealed class MissingModule : Module
        {
            public override string FullyQualifiedName { get; } = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        }
    }

    public sealed class NullableLines : List<Line?> { }

    [Fact]
    public void NullableReferenceElementsStillExportTheirRootDeclaration()
    {
        Assert.Contains("interface Line {", TypescriptExporter.GenerateSchema(typeof(NullableLines)).Schema.Text);
    }

    [Fact]
    public void FilelessInterfaceInheritsItsParentContractsAnnotations()
    {
        // Unlike the C# compiler, this assembly doesn't duplicate transitive InterfaceImpl rows.
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("MoreCollections"), AssemblyBuilderAccess.RunAndCollect);
        var module = assembly.DefineDynamicModule("MoreCollections");
        var child = module.DefineType("IMore", TypeAttributes.Interface | TypeAttributes.Abstract | TypeAttributes.Public);
        child.AddInterfaceImplementation(typeof(ITaggedLists<string, int>));
        var holder = typeof(Child<>).MakeGenericType(child.CreateType());
        string schema = TypescriptExporter.GenerateSchema(holder).Schema.Text;
        Assert.Contains("Value: ((string | null)[] | null)[];", schema);
    }

    public enum Operation : long
    {
        [Comment("negative")] Remove = -3,
        Save = 10,
        Write = Save,
        [Comment("positive")] Append = 20
    }

    public interface IOperations
    {
        Operation[] Select(Operation[] operations);
    }

    [Fact]
    public void NumericEnumsPreserveConstantsAliasesAndComments()
    {
        string schema = TypescriptExporter.GenerateAPI(typeof(IOperations)).Schema.Text;
        Assert.Matches(@"// negative\s+Remove = -3", schema);
        Assert.Contains("Save = 10", schema);
        Assert.Contains("Write = 10", schema);
        Assert.Matches(@"// positive\s+Append = 20", schema);

        using var writer = new StringWriter();
        new TypescriptExporter(writer) { EnumsAsLiterals = true }.ExportAPI(typeof(IOperations));
        Assert.Matches(@"// negative\s+'Remove'", writer.ToString());
        Assert.DoesNotContain("Remove = -3", writer.ToString());
    }

    [Fact]
    public void InMemoryCollectionsRetainReflectedBaseAndUseSiteAnnotations()
    {
        var context = new AssemblyLoadContext("in-memory schemas", isCollectible: true);
        try
        {
            using var stream = File.OpenRead(typeof(TestSchema).Assembly.Location);
            var assembly = context.LoadFromStream(stream);
            using var writer = new StringWriter();
            var exporter = new TypescriptExporter(writer) { IncludeSubclasses = false };
            exporter.Export(assembly.GetType(typeof(DerivedCollections).FullName, throwOnError: true));
            exporter.Export(assembly.GetType(typeof(InterfaceCollections).FullName, throwOnError: true));
            string schema = writer.ToString();
            Assert.Contains("Groups: Record<number, (string | null)[] | null>;", schema);
            Assert.Contains("Nested: (string | null)[][];", schema);
        }
        finally
        {
            context.Unload();
        }
    }

    public class DescribedField
    {
        [Comment("coordinate\r\nunit: string;\rsecond\nthird\u2028fourth\u2029fifth")]
        public int X { get; set; }
    }

    [Fact]
    public void MultilineDescriptionsCannotDeclareFields()
    {
        string schema = TypescriptExporter.GenerateSchema(typeof(DescribedField)).Schema.Text;
        Assert.Contains("  // coordinate\n  // unit: string;\n  // second\n  // third\n  // fourth\n  // fifth\n  X: number;", schema);
    }

    [Fact]
    public void ExportNullable()
    {
        var schema = TypescriptExporter.GenerateSchema(typeof(NullableTestObj));
        // Need better verifier
        var lines = schema.Schema.Text.Lines();
        Assert.True(lines.ContainsSubstring("optionalText?", "string"));
        Assert.True(lines.ContainsSubstring("OptionalAmt?", "number"));

        VocabCollection vocabs = new VocabCollection { TestVocabs.Milks() };
        schema = TypescriptExporter.GenerateSchema(typeof(WrapperNullableObj), vocabs);
        lines = schema.Schema.Text.Lines();
        Assert.True(lines.ContainsSubstring("optionalText?", "string"));
        Assert.True(lines.ContainsSubstring("OptionalAmt?", "number"));
        Assert.True(lines.ContainsSubstring("milk?"));
    }

    [Fact]
    public void ExportMathAPI()
    {
        var schema = TypescriptExporter.GenerateAPI(typeof(IMathAPI));
        // Need better verifier
        var lines = schema.Schema.Text.Lines();
        Assert.True(lines.ContainsSubstring("interface", "IMathAPI"));
        Assert.True(lines.ContainsSubstring("number", "add", "x", "y"));
    }

    [Fact]
    public void ExportStringAPI()
    {
        var schema = TypescriptExporter.GenerateAPI(typeof(IStringAPI));
        // Need better verifier
        var lines = schema.Schema.Text.Lines();
        Assert.True(lines.ContainsSubstring("interface", "IStringAPI"));
        Assert.Contains("concat(args: JsonArgument[]): string;", schema.Schema.Text);
        Assert.Contains("type JsonElement =", schema.Schema.Text);
        Assert.True(lines.ContainsSubstring("string", "lowercase", "string"));
    }

    [Fact]
    public void ExportObjectAPI()
    {
        var schema = TypescriptExporter.GenerateAPI(typeof(IPersonApi));
        // Need better verifier
        var lines = schema.Schema.Text.Lines();
        Assert.True(lines.ContainsSubstring("interface", "IPersonApi"));
        Assert.True(lines.ContainsSubstring("toJsonArray", "Person[]"));
        Assert.True(lines.ContainsSubstring("interface", "Person"));
        Assert.True(lines.ContainsSubstring("interface", "Name"));
        Assert.True(lines.ContainsSubstring("interface", "Location"));
    }

    [Fact]
    public void ExportAsyncApi()
    {
        var schema = TypescriptExporter.GenerateAPI(typeof(IAsyncService));
        var lines = schema.Schema.Text.Lines();
        Assert.False(lines.ContainsSubstring("Task"));
        Assert.True(lines.ContainsSubstring("interface", "IAsyncService"));
        Assert.True(lines.ContainsSubstring("DoWork", "void"));
        Assert.True(lines.ContainsSubstring("Name", "GetNameOf"));
        Assert.True(lines.ContainsSubstring("interface", "Name"));
        Assert.False(lines.ContainsSubstring("interface", "string"));
    }

    public sealed record Box<T>(T Value)
    {
        public List<T> Items { get; init; } = [];
        public T? Note;
        public Box<T>? Next { get; init; }
    }

    public interface IBoxApi
    {
        Box<string> Strict(Box<string> box);
        Box<string?> Optional(Box<string?> box);
        Box<List<string?>> Nested(Box<List<string>> box);
        Box<string?[]> Arrays(Box<string[]> box);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GenericFlowAnnotationsOnThePropertyOverrideTheSuppliedArgument(bool allowNull)
    {
        // C# moves these attributes to accessors. Other emitters can put them on the property itself.
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("FlowContracts"), AssemblyBuilderAccess.RunAndCollect);
        var module = assembly.DefineDynamicModule("Flow");
        var type = module.DefineType("FlowBox`1", TypeAttributes.Public);
        var item = type.DefineGenericParameters("T")[0];
        var field = type.DefineField("_value", item, FieldAttributes.Private);
        var property = type.DefineProperty("Value", PropertyAttributes.None, item, null);
        foreach (var annotation in new[] { allowNull ? typeof(AllowNullAttribute) : typeof(DisallowNullAttribute),
            allowNull ? typeof(MaybeNullAttribute) : typeof(NotNullAttribute) })
        {
            property.SetCustomAttribute(new CustomAttributeBuilder(annotation.GetConstructor(Type.EmptyTypes), []));
        }
        const MethodAttributes access = MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig;
        var getter = type.DefineMethod("get_Value", access, item, Type.EmptyTypes);
        var il = getter.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, field);
        il.Emit(OpCodes.Ret);
        property.SetGetMethod(getter);
        var setter = type.DefineMethod("set_Value", access, typeof(void), [item]);
        il = setter.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Stfld, field);
        il.Emit(OpCodes.Ret);
        property.SetSetMethod(setter);

        var box = type.CreateType().MakeGenericType(typeof(string));
        var api = module.DefineType("IFlow", TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        var echo = api.DefineMethod("Echo", MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual, box, [box]);
        var nullable = typeof(System.Runtime.CompilerServices.NullableAttribute).GetConstructor([typeof(byte[])]);
        var annotationFlags = new CustomAttributeBuilder(nullable, [new byte[] { 1, allowNull ? (byte)1 : (byte)2 }]);
        echo.DefineParameter(0, ParameterAttributes.None, null).SetCustomAttribute(annotationFlags);
        echo.DefineParameter(1, ParameterAttributes.None, "box").SetCustomAttribute(annotationFlags);
        var contract = api.CreateType();
        string schema = TypescriptExporter.GenerateAPI(contract).Schema.Text;
        Assert.Contains("Echo(box: FlowBox_String): FlowBox_String;", schema);
        Assert.Contains(allowNull ? "Value?: string | null;" : "Value: string;", schema);
        var parameter = contract.GetMethod("Echo").GetParameters()[0];
        var json = JsonNode.Parse("""{"Value":null}""");
        if (allowNull)
        {
            Assert.NotNull(Api.BindArgument(parameter, json));
        }
        else
        {
            Assert.Throws<ProgramException>(() => Api.BindArgument(parameter, json));
        }
    }

    [Fact]
    public void GenericDeclarationsDistinguishNullableArgumentsIncludingRecursiveMembers()
    {
        string schema = TypescriptExporter.GenerateAPI(typeof(IBoxApi)).Schema.Text;
        Assert.Contains("Strict(box: Box_String): Box_String;", schema);
        Assert.Contains("Optional(box: Box_String2): Box_String2;", schema);
        Assert.Contains("Nested(box: Box_List_String): Box_List_String2;", schema);
        Assert.Contains("Arrays(box: Box_StringArray): Box_StringArray2;", schema);
        Assert.Matches(@"interface Box_String\s*\{[^}]*Value: string;[^}]*Items: string\[\];[^}]*Next\?: Box_String \| null;", schema);
        Assert.Matches(@"interface Box_String2\s*\{[^}]*Value\?: string \| null;[^}]*Items: \(string \| null\)\[\];[^}]*Next\?: Box_String2 \| null;", schema);
        Assert.Matches(@"interface Box_String\s*\{[^}]*Note\?: string \| null;", schema);
        Assert.Matches(@"interface Box_List_String2\s*\{[^}]*Value: \(string \| null\)\[\];", schema);
    }

    [Fact]
    public void ExportGenerics()
    {
        var schema = TypescriptExporter.GenerateSchema(typeof(Parent<Name, Location>));
        var lines = schema.Schema.Text.Lines();
        // This is how generics are currently handled. This will be refined as we test out
        // how the AI does with generic type definitions.
        Assert.True(lines.ContainsSubstring("interface", "Parent_Name_Location"));
        Assert.True(lines.ContainsSubstring("Child_Name[]"));
        Assert.True(lines.ContainsSubstring("Child_Location[]"));
    }

    [Fact]
    public void ExportEnumerable_Issue218()
    {
        var schema = TypescriptExporter.GenerateSchema(typeof(Pizza));
        var lines = schema.Schema.Text.Lines();

        // IEnumerable<string> must be exported as a JSON array of strings...
        Assert.True(lines.ContainsSubstring("Toppings", "string[]"));
        Assert.True(lines.ContainsSubstring("Size", "string"));
        // ...and NOT as a leaky List_String interface exposing Capacity/Count/Item
        Assert.False(lines.ContainsSubstring("List_String"));
        Assert.False(lines.ContainsSubstring("Capacity"));
    }

    [Fact]
    public void ExportCollections()
    {
        var schema = TypescriptExporter.GenerateSchema(typeof(CollectionsObj));
        var lines = schema.Schema.Text.Lines();

        // IEnumerable<T>, List<T>, IList<T>, ICollection<T>, IReadOnlyList<T>, HashSet<T> and arrays => T[]
        Assert.True(lines.ContainsSubstring("Tags", "string[]"));
        Assert.True(lines.ContainsSubstring("Names", "Name[]"));
        Assert.True(lines.ContainsSubstring("Scores", "number[]"));
        Assert.True(lines.ContainsSubstring("Locations", "Location[]"));
        Assert.True(lines.ContainsSubstring("Ratings", "number[]"));
        Assert.True(lines.ContainsSubstring("UniqueTags", "string[]"));
        Assert.True(lines.ContainsSubstring("Aliases", "string[]"));

        // Dictionaries => Record<Key, Value>, including a dictionary whose value is itself a collection
        Assert.True(lines.ContainsSubstring("Counts", "Record<string, number>"));
        Assert.True(lines.ContainsSubstring("LocationsByCity", "Record<string, Location>"));
        Assert.True(lines.ContainsSubstring("NamesById", "Record<string, Name>"));
        Assert.True(lines.ContainsSubstring("Buckets", "Record<string, number[]>"));
        Assert.Contains("Rows: number[][];", schema.Schema.Text);
        Assert.Contains("Matrices: Record<string, number[][]>;", schema.Schema.Text);

        // Element/value types are still exported as interfaces
        Assert.True(lines.ContainsSubstring("interface", "Name"));
        Assert.True(lines.ContainsSubstring("interface", "Location"));

        // The internals of List<T>/Dictionary<> must NOT leak into the schema
        Assert.False(lines.ContainsSubstring("Capacity"));
        Assert.False(lines.ContainsSubstring("KeyValuePair"));
        Assert.False(lines.ContainsSubstring("interface", "List_"));
    }

    [Fact]
    public void SelfReferentialEnumerable_Terminates()
    {
        // Composite : IEnumerable<Composite> has no finite "array of..." representation.
        // Schema generation must terminate rather than loop forever while unwrapping it.
        TypescriptSchema schema = null;
        var worker = new System.Threading.Thread(
            () => schema = TypescriptExporter.GenerateSchema(typeof(CompositeHolder)))
        {
            IsBackground = true
        };
        worker.Start();
        bool finished = worker.Join(System.TimeSpan.FromSeconds(5));

        Assert.True(finished, "Schema generation did not terminate for a self-referential IEnumerable type");

        var lines = schema.Schema.Text.Lines();
        // A List<Composite> is still a normal array...
        Assert.True(lines.ContainsSubstring("Nodes", "Composite[]"));
        // ...but the self-enumerating Composite itself falls back to a plain object interface
        Assert.True(lines.ContainsSubstring("interface", "Composite"));
        Assert.True(lines.ContainsSubstring("Name", "string"));
    }

    [Fact]
    public void ExportStructs()
    {
        var schema = TypescriptExporter.GenerateSchema(typeof(StructHolder));
        var lines = schema.Schema.Text.Lines();

        // Structs export as interfaces, because Json serializes their public members as an object
        Assert.True(lines.ContainsSubstring("Price", "Money"));
        Assert.True(lines.ContainsSubstring("interface", "Money"));
        Assert.True(lines.ContainsSubstring("Amount", "number"));
        Assert.True(lines.ContainsSubstring("Currency", "string"));

        Assert.True(lines.ContainsSubstring("Location", "Coordinates"));
        Assert.True(lines.ContainsSubstring("interface", "Coordinates"));

        Assert.True(lines.ContainsSubstring("Pair", "KeyValuePair"));
        Assert.True(lines.ContainsSubstring("Key", "string"));
        Assert.True(lines.ContainsSubstring("Value", "number"));

        // Scalar value types map to string, NOT to empty interfaces
        Assert.True(lines.ContainsSubstring("Id", "string"));
        Assert.True(lines.ContainsSubstring("When", "string"));
        Assert.False(lines.ContainsSubstring("interface", "Guid"));
        Assert.False(lines.ContainsSubstring("interface", "DateTimeOffset"));
    }
}
