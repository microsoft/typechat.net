// Copyright (c) Microsoft. All rights reserved.

namespace Microsoft.TypeChat.Tests.Netstandard20;

public class TestSchema
{
    public void ValidateBasic(Type type, TypeSchema schema)
    {
        Assert.NotNull(schema);
        Assert.Equal(type, schema.Type);
        Assert.False(string.IsNullOrEmpty(schema.Schema));
    }
    
    [Fact]
    public void TestExportBasic()
    {
        TypeSchema schema = TypescriptExporter.GenerateSchema(typeof(SentimentResponse));
        this.ValidateBasic(typeof(SentimentResponse), schema);
        Assert.True(schema.Schema.Text.Contains("sentiment"));

        schema = TypescriptExporter.GenerateSchema(typeof(Order), TestVocabs.All());
        this.ValidateBasic(typeof(Order), schema);

        Assert.Contains("coffee: CoffeeOrder[];", schema.Schema.Text);
        Assert.Contains("desserts: DessertOrder[];", schema.Schema.Text);
        Assert.Contains("fruits: FruitOrder[];", schema.Schema.Text);
    }
    
    [Fact]
    public void TestExportNullable()
    {
        var schema = TypescriptExporter.GenerateSchema(typeof(NullableTestObj));
        Assert.Contains("optionalText: string;", schema.Schema.Text);
        Assert.Contains("OptionalAmt?: number | null;", schema.Schema.Text);

        VocabCollection vocabs = new VocabCollection { TestVocabs.Milks() };
        schema = TypescriptExporter.GenerateSchema(typeof(WrapperNullableObj), vocabs);
        Assert.Contains("optionalText: string;", schema.Schema.Text);
        Assert.Contains("OptionalAmt?: number | null;", schema.Schema.Text);
        Assert.Contains("milk: 'whole milk'", schema.Schema.Text);
    }
}
