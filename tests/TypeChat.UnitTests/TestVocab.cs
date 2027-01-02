// Copyright (c) Microsoft. All rights reserved.

namespace Microsoft.TypeChat.Tests;

public class TestVocab : TypeChatTest
{
    public class Choice
    {
        [JsonVocab("red | blue", Name = "Colors")]
        public string Color { get; set; }

        [JsonVocab("small | large", Name = "Sizes", Inline = false)]
        public string Size { get; set; }

        public string Description => $"{Color} {Size}";
    }

    public interface IChoiceApi
    {
        Choice Save(Choice value);
    }

    public class VocabOrder
    {
        [JsonVocab("in | out", Name = "VocabOrderInput", Inline = false)]
        public string Mode { get; set; }

        [JsonVocab("red | blue", Name = "JsonArgument", Inline = false)]
        public string Color { get; set; }

        public string Display => $"{Mode}: {Color}";
    }

    public interface IOrderApi
    {
        VocabOrder Save(VocabOrder value, object extra);
    }

    [Fact]
    public void NamedVocabulariesTakePrecedenceOverGeneratedAliases()
    {
        var schema = TypescriptExporter.GenerateAPI(typeof(IOrderApi));
        string text = schema.Schema.Text;
        Assert.Contains("Save(value: VocabOrderInput2, extra: JsonArgument2): VocabOrder;", text);
        Assert.Contains("Mode: VocabOrderInput;", text);
        Assert.Contains("Color: JsonArgument;", text);
        Assert.Contains("type VocabOrderInput = 'in' | 'out';", text);
        Assert.Contains("type JsonArgument = 'red' | 'blue';", text);
        Assert.Contains("type JsonArgument2 =", text);
        Assert.True(schema.Vocabs.Get("VocabOrderInput").Vocab.Contains("out"));
    }

    [Fact]
    public void LaterVocabulariesDoNotOverwriteEarlierJsonAliases()
    {
        using var writer = new StringWriter();
        var exporter = new TypescriptExporter(writer);
        exporter.ExportAPI(typeof(IStringAPI));
        string original = writer.ToString();
        exporter.ExportAPI(typeof(IOrderApi));
        string text = writer.ToString();
        Assert.StartsWith(original, text);
        Assert.Single(text.Lines(), line => line.StartsWith("type JsonArgument =", StringComparison.Ordinal));
        Assert.Contains("Color: JsonArgument2;", text);
        Assert.Contains("type JsonArgument2 = 'red' | 'blue';", text);
        Assert.True(exporter.UsedVocabs.Get("JsonArgument").Vocab.Contains("red"));
        exporter.Clear();
        writer.GetStringBuilder().Clear();
        exporter.ExportAPI(typeof(IOrderApi));
        Assert.Equal(TypescriptExporter.GenerateAPI(typeof(IOrderApi)).Schema.Text, writer.ToString());
    }

    [Fact]
    public void SplitApiDeclarationsShareEnforcedVocabularies()
    {
        var schema = TypescriptExporter.GenerateAPI(typeof(IChoiceApi));
        Assert.Contains("Save(value: ChoiceInput): Choice;", schema.Schema.Text);
        Assert.Single(schema.Schema.Text.Lines(), line => line.StartsWith("type Sizes =", StringComparison.Ordinal));
        Assert.Equal(2, schema.Vocabs.Count());
        Assert.True(schema.Vocabs.Get("Colors").Vocab.Contains("red"));
        Assert.True(schema.Vocabs.Get("Sizes").Vocab.Contains("large"));

        var validator = new TypeValidator<Choice>();
        Assert.True(validator.Validate("""{"Color":"red","Size":"large"}""").Success);
        Assert.False(validator.Validate("""{"Color":"red","Size":"unknown"}""").Success);
    }

    public class ConflictingChoices
    {
        [JsonVocab("red | blue", Name = "Colors")] public string First { get; set; }
        [JsonVocab("green | blue", Name = "Colors")] public string Second { get; set; }
    }

    [Fact]
    public void ConflictingVocabulariesAreNotSilentlyMerged()
    {
        var error = Assert.Throws<SchemaException>(() => TypescriptExporter.GenerateSchema(typeof(ConflictingChoices)));
        Assert.Contains("Colors", error.Message);
    }

    public record ExternalChoice([property: JsonVocab(Name = "Sizes", Inline = false)] string Size);
    public record InlineChoice([property: JsonVocab(Name = "Sizes")] string Size);
    public record OtherChoice([property: JsonVocab(Name = "Sizes")] string Size);

    [Fact]
    public void InlineVocabulariesKeepTheirEmittedEntriesAndCanShareAnAlias()
    {
        var sizes = new Vocab("small");
        using var writer = new StringWriter();
        var exporter = new TypescriptExporter(writer) { Vocabs = new VocabCollection { { "Sizes", sizes } } };
        exporter.Export(typeof(InlineChoice));
        sizes.Add("large");
        Assert.True(exporter.UsedVocabs.Get("Sizes").Vocab.Contains("large"));
        var error = Assert.Throws<SchemaException>(() => exporter.Export(typeof(OtherChoice)));
        Assert.Contains("Sizes", error.Message);

        exporter.Clear();
        writer.GetStringBuilder().Clear();
        exporter.Export(typeof(InlineChoice));
        exporter.Export(typeof(ExternalChoice));
        Assert.Contains("Size: 'small' | 'large';", writer.ToString());
        Assert.Contains("type Sizes = 'small' | 'large';", writer.ToString());
    }

    [Fact]
    public void ExternalVocabularyChangesCannotRedefineAnEmittedAlias()
    {
        var sizes = new Vocab("small");
        using var writer = new StringWriter();
        var exporter = new TypescriptExporter(writer) { Vocabs = new VocabCollection { { "Sizes", sizes } } };
        exporter.Export(typeof(ExternalChoice));
        Assert.Contains("type Sizes = 'small';", writer.ToString());

        sizes.Add("large");
        Assert.True(exporter.UsedVocabs.Get("Sizes").Vocab.Contains("large"));
        var error = Assert.Throws<SchemaException>(() => exporter.Export(typeof(Choice)));
        Assert.Contains("Sizes", error.Message);

        exporter.Clear();
        writer.GetStringBuilder().Clear();
        exporter.Export(typeof(ExternalChoice));
        Assert.Contains("type Sizes = 'small' | 'large';", writer.ToString());
    }

    [Fact]
    public void TestVocabAttribute()
    {
        JsonVocabAttribute attribute = new JsonVocabAttribute
        {
            Entries = "One | Two | Three",
            Name = "Test"
        };
        Vocab? vocab = attribute.ToVocab();
        Assert.NotNull(vocab);
        Assert.True(vocab.Count == 3);

        NamedVocab? type = attribute.ToVocabType();
        Assert.NotNull(type);
        Assert.Equal(type.Name, attribute.Name);
        VocabEquals(vocab, type.Vocab);
    }

    [Fact]
    public void ExportHardcoded()
    {
        JsonVocabAttribute? vattr = typeof(HardcodedVocabObj).GetProperties()[0].JsonVocabAttribute();
        Assert.NotNull(vattr);
        Vocab vocab = vattr.ToVocab();

        using StringWriter writer = new StringWriter();
        TypescriptExporter exporter = new TypescriptExporter(writer);
        exporter.Export(typeof(HardcodedVocabObj));
        Assert.NotNull(exporter.UsedVocabs);
        Assert.True(exporter.UsedVocabs.Count == 1);
        IVocab localVocab = exporter.UsedVocabs.Get(HardcodedVocabObj.VocabName).Vocab;
        VocabEquals(vocab, localVocab);
    }

    [Fact]
    public void ExportVocabDirect()
    {
        string vocabName = "Foo";
        using StringWriter sw = new StringWriter();
        VocabCollection store = new VocabCollection
        {
            {vocabName, new Vocab("One", "Two", "Three") }
        };
        NamedVocab? type = store.Get(vocabName);
        Assert.NotNull(type);

        var exporter = new TypescriptVocabExporter(new TypescriptWriter(sw), store);
        exporter.Export(type);
        string text = sw.ToString();
        Assert.NotEmpty(text);

        // TODO: better checks for correctness
        Assert.EndsWith(";", text.Trim());
        ValidateVocab(text, type.Vocab);
    }

    [Fact]
    public void ExportVocabInline()
    {
        var milks = TestVocabs.Milks();
        VocabCollection vocabs = new VocabCollection { milks };
        var schema = TypescriptExporter.GenerateSchema(typeof(Milk), vocabs);
        ValidateBasic(typeof(Milk), schema);
        ValidateVocabInline(schema, milks);
    }

    [Fact]
    public void ExportVocab()
    {
        var dessertVocab = TestVocabs.Desserts();
        var fruitsVocab = TestVocabs.Fruits();

        VocabCollection vocabs = new VocabCollection { dessertVocab, fruitsVocab };
        var schema = TypescriptExporter.GenerateSchema(typeof(DessertOrder), vocabs);
        ValidateBasic(typeof(DessertOrder), schema);
        ValidateVocab(schema, dessertVocab);

        schema = TypescriptExporter.GenerateSchema(typeof(Order), vocabs);
        ValidateBasic(typeof(Order), schema);
        ValidateVocab(schema, dessertVocab);
        ValidateVocab(schema, fruitsVocab);
    }

    [Fact]
    public async Task TestVocabFile()
    {
        VocabCollection vocabs = await VocabFile.LoadAsync("TestVocabs.json");
        Assert.True(vocabs.Contains("Desserts"));
        Assert.True(vocabs.Contains("Fruits"));

        var fruitType = vocabs.Get("Fruits");
        Assert.NotNull(fruitType);
        Assert.Contains("Banana", fruitType.Vocab);
        Assert.Contains("Pear", fruitType.Vocab);
    }

    [Fact]
    public void JsonVocab()
    {
        var obj = new ConverterTestObj();
        obj.Milk = "Cream";

        string json = Json.Stringify(obj);
        Assert.Throws<SchemaException>(() => Json.Parse<ConverterTestObj>(json));

        obj.Milk = "Whole";
        json = Json.Stringify(obj);
        var obj2 = Json.Parse<ConverterTestObj>(json);
        Assert.Equal(obj.Milk, obj2.Milk);

        obj.Milk = "Almond";
        json = Json.Stringify(obj);
        obj2 = Json.Parse<ConverterTestObj>(json);
    }

    public void ValidateVocab(TypeSchema schema, NamedVocab vocab)
    {
        ValidateVocab(schema.Schema.Text, vocab.Vocab);
    }

    public void ValidateVocabInline(TypeSchema schema, NamedVocab vocab)
    {
        // Type should not be emitted. Kludgy test
        Assert.False(schema.Schema.Text.Contains(vocab.Name));
        ValidateVocab(schema.Schema.Text, vocab.Vocab);
    }

    public void ValidateVocab(string text, NamedVocab vocabType) => ValidateVocab(text, vocabType.Vocab);

    public void ValidateVocab(string text, IVocab vocab)
    {
        // Kludgy for now
        foreach (var entry in vocab)
        {
            Assert.True(text.Contains($"'{entry}'"));
        }
    }

    // Workaround for Xunit issues
    private void VocabEquals(IVocab left, IVocab right)
    {
        var l = left.ToArray();
        var r = right.ToArray();
        Assert.Equal(l.Length, r.Length);
        for (int i = 0; i < l.Length; ++i)
        {
            Assert.True(l[i].Equals(r[i]));
        }
    }

}
