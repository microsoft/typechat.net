// Copyright (c) Microsoft. All rights reserved.

using System.Net.Http;
using System.Text.Json;

namespace Microsoft.TypeChat.Tests.Netstandard20;

public class TestLanguageModel
{
    [Fact]
    public async Task IncompleteReplyKeepsItsExceptionAndDiagnosticsOnFramework()
    {
        var config = new OpenAIConfig
        {
            Azure = false, Endpoint = "https://example.invalid/v1/responses", ApiKey = "test", Model = "test"
        };
        using var model = new LanguageModel(config, client: new HttpClient(new IncompleteResponseHandler()));

        var error = await Assert.ThrowsAsync<JsonException>(() => model.CompleteAsync("request"));
        var info = Assert.IsType<CompletionInfo>(error.Data[CompletionInfo.ExceptionDataKey]);
        Assert.Equal(12, info.Usage?.TotalTokens);
        Assert.Equal("incomplete", info.Raw?.GetProperty("status").GetString());
        var failure = Assert.IsType<FailureInfo>(error.Data[FailureInfo.ExceptionDataKey]);
        Assert.Equal("partial", failure.ResponseText);
        Assert.False(failure.HasValue);
    }

    private sealed class IncompleteResponseHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            const string body = "{\"status\":\"incomplete\",\"usage\":{\"total_tokens\":12}," +
                "\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"partial\"}]}]}";
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(body) });
        }
    }
}
