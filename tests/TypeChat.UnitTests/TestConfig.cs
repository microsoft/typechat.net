// Copyright (c) Microsoft. All rights reserved.

namespace Microsoft.TypeChat.Tests;

using static OpenAIConfig.VariableNames;

public class TestConfig : TypeChatTest
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public void BlankSettingsAreUnsetButNonblankValuesArePreserved(string? blank)
    {
        string[] names = [AZURE_OPENAI_API_KEY, AZURE_OPENAI_ENDPOINT, OPENAI_API_KEY, OPENAI_MODEL, OPENAI_ENDPOINT, OPENAI_ORGANIZATION];
        var previous = names.ToDictionary(name => name, GetEnv);
        try
        {
            SetEnv(AZURE_OPENAI_API_KEY, blank);
            SetEnv(AZURE_OPENAI_ENDPOINT, blank);
            SetEnv(OPENAI_API_KEY, " openai ");
            SetEnv(OPENAI_MODEL, " model ");
            SetEnv(OPENAI_ENDPOINT, blank);
            SetEnv(OPENAI_ORGANIZATION, blank);
            var config = OpenAIConfig.FromEnvironment();
            Assert.False(config.Azure);
            Assert.Equal(" openai ", config.ApiKey);
            Assert.Equal(" model ", config.Model);
            Assert.Equal("https://api.openai.com/v1/chat/completions", config.Endpoint);
            Assert.Null(config.Organization);

            SetEnv(AZURE_OPENAI_API_KEY, "azure");
            Assert.Contains(AZURE_OPENAI_ENDPOINT, Assert.Throws<ArgumentException>(() => OpenAIConfig.FromEnvironment()).Message);
            SetEnv(AZURE_OPENAI_ENDPOINT, "https://example.invalid/azure");
            config = OpenAIConfig.FromEnvironment();
            Assert.True(config.Azure);
            Assert.Equal("azure", config.ApiKey);

            SetEnv(AZURE_OPENAI_API_KEY, blank);
            SetEnv(OPENAI_MODEL, blank);
            var missingModel = OpenAIConfig.FromEnvironment();
            Assert.Null(missingModel.Model);
            Assert.Contains(OPENAI_MODEL, Assert.Throws<ArgumentException>(() => new LanguageModel(missingModel)).Message);
            SetEnv(OPENAI_API_KEY, blank);
            Assert.Throws<ArgumentException>(() => OpenAIConfig.FromEnvironment());
        }
        finally
        {
            foreach (var pair in previous)
            {
                SetEnv(pair.Key, pair.Value);
            }
        }
    }

    [Theory]
    [InlineData("https://example.invalid/v1/chat/completions", null)]
    [InlineData("https://example.invalid/v1/responses", " \t")]
    public async Task ExplicitModelWorksWithoutAnEnvironmentModel(string endpoint, string? modelName)
    {
        string[] names = [AZURE_OPENAI_API_KEY, OPENAI_API_KEY, OPENAI_ENDPOINT, OPENAI_MODEL];
        var previous = names.ToDictionary(name => name, GetEnv);
        try
        {
            SetEnv(AZURE_OPENAI_API_KEY, null);
            SetEnv(OPENAI_API_KEY, "test");
            SetEnv(OPENAI_ENDPOINT, endpoint);
            SetEnv(OPENAI_MODEL, modelName);
            var handler = new MockHttpHandler("""
                {"choices":[{"message":{"content":"ok"}}],
                 "output":[{"type":"message","content":[{"type":"output_text","text":"ok"}]}]}
                """);
            using var model = new LanguageModel(OpenAIConfig.FromEnvironment(), new ModelInfo("explicit"), new HttpClient(handler));
            Assert.Equal("ok", await model.CompleteAsync("hello"));
            Assert.Equal("explicit", JsonNode.Parse(handler.LastRequestBody)["model"].GetValue<string>());
            Assert.Equal(endpoint, handler.LastRequest.RequestUri.AbsoluteUri);
        }
        finally
        {
            foreach (var pair in previous)
            {
                SetEnv(pair.Key, pair.Value);
            }
        }
    }

    [Fact]
    public void TestEnvOpenAI()
    {
        string? prevAzureKey = null;
        string? prevAzureEndpoint = null;
        string? prevEndpoint = null;
        string? prevKey = null;
        string? prevOrg = null;
        string? prevModel = null;
        try
        {
            prevAzureKey = SetEnv(OpenAIConfig.VariableNames.AZURE_OPENAI_API_KEY, string.Empty);
            prevAzureEndpoint = SetEnv(OpenAIConfig.VariableNames.AZURE_OPENAI_ENDPOINT, string.Empty);
            prevEndpoint = SetEnv(OpenAIConfig.VariableNames.OPENAI_ENDPOINT, "O_ENDPOINT");
            prevKey = SetEnv(OpenAIConfig.VariableNames.OPENAI_API_KEY, "O_API");
            prevOrg = SetEnv(OpenAIConfig.VariableNames.OPENAI_ORGANIZATION, "O_ORG");
            prevModel = SetEnv(OpenAIConfig.VariableNames.OPENAI_MODEL, "O_MODEL");

            var config = OpenAIConfig.FromEnvironment();
            Assert.False(config.Azure);
            Assert.Equal("O_ENDPOINT", config.Endpoint);
            Assert.Equal("O_API", config.ApiKey);
            Assert.Equal("O_ORG", config.Organization);
            Assert.Equal("O_MODEL", config.Model);
        }
        finally
        {
            SetEnv(OpenAIConfig.VariableNames.AZURE_OPENAI_API_KEY, prevAzureKey);
            SetEnv(OpenAIConfig.VariableNames.AZURE_OPENAI_ENDPOINT, prevAzureEndpoint);
            SetEnv(OpenAIConfig.VariableNames.OPENAI_ENDPOINT, prevEndpoint);
            SetEnv(OpenAIConfig.VariableNames.OPENAI_API_KEY, prevKey);
            SetEnv(OpenAIConfig.VariableNames.OPENAI_ORGANIZATION, prevOrg);
            SetEnv(OpenAIConfig.VariableNames.OPENAI_MODEL, prevModel);
        }
    }

    [Fact]
    public void TestEnvOpenAIEmbedding()
    {
        string? prevAzureKey = null;
        string? prevAzureEndpoint = null;
        string? prevEndpoint = null;
        string? prevKey = null;
        string? prevOrg = null;
        string? prevModel = null;
        try
        {
            prevAzureKey = SetEnv(OpenAIConfig.VariableNames.AZURE_OPENAI_API_KEY, string.Empty);
            prevAzureEndpoint = SetEnv(OpenAIConfig.VariableNames.AZURE_OPENAI_ENDPOINT, string.Empty);
            prevEndpoint = SetEnv(OpenAIConfig.VariableNames.OPENAI_ENDPOINT, "O_ENDPOINT");
            prevKey = SetEnv(OpenAIConfig.VariableNames.OPENAI_API_KEY, "O_API");
            prevOrg = SetEnv(OpenAIConfig.VariableNames.OPENAI_ORGANIZATION, "O_ORG");
            prevModel = SetEnv(OpenAIConfig.VariableNames.OPENAI_EMBEDDINGMODEL, "O_EMBEDDING");

            var config = OpenAIConfig.FromEnvironment(true);
            Assert.False(config.Azure);
            Assert.Equal("O_ENDPOINT", config.Endpoint);
            Assert.Equal("O_API", config.ApiKey);
            Assert.Equal("O_ORG", config.Organization);
            Assert.Equal("O_EMBEDDING", config.Model);
        }
        finally
        {
            SetEnv(OpenAIConfig.VariableNames.AZURE_OPENAI_API_KEY, prevAzureKey);
            SetEnv(OpenAIConfig.VariableNames.AZURE_OPENAI_ENDPOINT, prevAzureEndpoint);
            SetEnv(OpenAIConfig.VariableNames.OPENAI_ENDPOINT, prevEndpoint);
            SetEnv(OpenAIConfig.VariableNames.OPENAI_API_KEY, prevKey);
            SetEnv(OpenAIConfig.VariableNames.OPENAI_ORGANIZATION, prevOrg);
            SetEnv(OpenAIConfig.VariableNames.OPENAI_EMBEDDINGMODEL, prevModel);
        }
    }

    [Fact]
    public void TestEnvAzure()
    {
        string? prevEndpoint = null;
        string? prevKey = null;
        try
        {
            prevEndpoint = SetEnv(OpenAIConfig.VariableNames.AZURE_OPENAI_ENDPOINT, "A_ENDPOINT");
            prevKey = SetEnv(OpenAIConfig.VariableNames.AZURE_OPENAI_API_KEY, "A_API");

            var config = OpenAIConfig.FromEnvironment();
            Assert.True(config.Azure);
            Assert.Equal("A_ENDPOINT", config.Endpoint);
            Assert.Equal("A_API", config.ApiKey);
        }
        finally
        {
            SetEnv(OpenAIConfig.VariableNames.AZURE_OPENAI_ENDPOINT, prevEndpoint);
            SetEnv(OpenAIConfig.VariableNames.AZURE_OPENAI_API_KEY, prevKey);
        }
    }
}
