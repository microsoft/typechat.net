// Copyright (c) Microsoft. All rights reserved.

using System.Text.Json;
using Microsoft.TypeChat.Tests;

namespace Microsoft.TypeChat.UnitTests;

public class TestLanguageModel : TypeChatTest
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreCancelledRestCompletionDoesNotSend(bool responses)
    {
        var config = MockOpenAIConfig(azure: false);
        config.UseResponsesApi = responses;
        var handler = new MockHttpHandler(CannedResponse().Item1);
        using var model = new LanguageModel(config, client: new HttpClient(handler));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            model.CompleteWithMetadataAsync("Hello", cancelToken: new CancellationToken(true)));
        Assert.Equal(0, handler.RequestCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestTemperatureIsZeroUnlessSetOrExplicitlyOmitted(bool responses)
    {
        var config = MockOpenAIConfig(azure: false);
        config.UseResponsesApi = responses;
        var handler = new MockHttpHandler(responses ? ResponsesBody("{}", "hello") : CannedResponse().Item1);
        using var model = new LanguageModel(config, client: new HttpClient(handler));

        await model.CompleteAsync("Hello");
        Assert.Equal(0, JsonNode.Parse(handler.LastRequestBody)["temperature"].GetValue<double>());
        var settings = new TranslationSettings { Temperature = 0 };
        await model.CompleteAsync("Hello", settings);
        Assert.Equal(0, JsonNode.Parse(handler.LastRequestBody)["temperature"].GetValue<double>());

        settings.Temperature = 0.4;
        settings.OmitTemperature = true;
        await model.CompleteAsync("Hello", settings);
        Assert.False(JsonNode.Parse(handler.LastRequestBody).AsObject().ContainsKey("temperature"));
        settings.OmitTemperature = false;
        await model.CompleteAsync("Hello", settings);
        Assert.Equal(0.4, JsonNode.Parse(handler.LastRequestBody)["temperature"].GetValue<double>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NonFiniteTemperatureFailsBeforeDispatch(bool responses)
    {
        var config = MockOpenAIConfig(azure: false);
        config.UseResponsesApi = responses;
        var handler = new MockHttpHandler(CannedResponse().Item1);
        using var model = new LanguageModel(config, client: new HttpClient(handler));

        foreach (double temperature in new[] { double.NaN, double.NegativeInfinity, double.PositiveInfinity })
        {
            var settings = new TranslationSettings { Temperature = temperature };
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => model.CompleteAsync("Hello", settings));
        }
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task CancellationDuringBackoffPreventsRetry()
    {
        var config = MockOpenAIConfig(azure: false);
        config.MaxPauseMs = 60_000;
        var handler = new BackoffHandler();
        using var cancel = new CancellationTokenSource();
        using var model = new LanguageModel(config, client: new HttpClient(handler));
        Task<string> request = model.CompleteAsync("Hello", cancelToken: cancel.Token);
        await handler.FirstRequest.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, handler.Calls);
    }

    private sealed class BackoffHandler : HttpMessageHandler
    {
        public TaskCompletionSource<bool> FirstRequest { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            FirstRequest.TrySetResult(true);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        }
    }

    [Fact]
    public async Task TestRetry()
    {
        var handler = MockHttpHandler.ErrorResponder(429);
        var config = MockOpenAIConfig();
        config.MaxRetries = 2;
        await RunRetry(config);

        config.MaxPauseMs = 0;
        await RunRetry(config);

        config.MaxRetries = 0;
        await RunRetry(config);
    }

    private async Task RunRetry(OpenAIConfig config)
    {
        var handler = MockHttpHandler.ErrorResponder(429);
        using LanguageModel model = new LanguageModel(config, null, new HttpClient(handler));
        await Assert.ThrowsAnyAsync<Exception>(() => model.CompleteAsync("Hello"));
        Assert.Equal(config.MaxRetries + 1, handler.RequestCount);
    }

    [Theory]
    [InlineData(null, 1000)]
    [InlineData(" \t002\t ", 2000)]
    [InlineData("0", 0)]
    [InlineData("999999999999999999999", 3000)]
    [InlineData("-1", 1000)]
    [InlineData("+2", 1000)]
    [InlineData("\u00a02", 1000)]
    [InlineData("\u0662", 1000)]
    [InlineData("2.5", 1000)]
    [InlineData("2oops", 1000)]
    [InlineData("Fri, 25 Dec 2026 15:00:02 GMT", 2000)]
    [InlineData("Friday, 25-Dec-26 15:00:02 GMT", 2000)]
    [InlineData("Fri Dec 25 15:00:02 2026", 2000)]
    [InlineData("Fri, 25 Dec 2026 15:00:10 GMT", 3000)]
    [InlineData("Fri, 25 Dec 2026 14:59:59 GMT", 0)]
    [InlineData("Friday, 25-Dec-76 15:00:00 GMT", 3000)]
    [InlineData("Saturday, 25-Dec-76 15:00:00 GMT", 0)]
    [InlineData("Fri, 25 Dec 2026 15:00:00 UTC", 1000)]
    [InlineData("Mon, 01 Jan 0001 00:00:00 GMT", 1000)]
    [InlineData("Thu, 25 Dec 2026 15:00:00 GMT", 1000)]
    [InlineData("Sat, 31 Dec 2016 23:59:60 GMT", 0)]
    [InlineData("Sun, 31 Dec 2017 23:59:60 GMT", 1000)]
    public void RetryAfterUsesBoundedSecondsOrHttpDates(string? header, long expectedMs)
    {
        using var response = new HttpResponseMessage();
        if (header is not null)
        {
            response.Headers.TryAddWithoutValidation("Retry-After", header);
        }
        var now = new DateTimeOffset(2026, 12, 25, 15, 0, 0, TimeSpan.Zero);
        Assert.Equal(expectedMs, RetryAfter.GetDelayMs(response.Headers, 1000, 3, now));
    }

    [Fact]
    public void RetryAfterCapsEachDelayWithoutOverflow()
    {
        using var response = new HttpResponseMessage();
        response.Headers.TryAddWithoutValidation("Retry-After", "3000000");
        Assert.Equal(2_400_000_000L, RetryAfter.GetDelayMs(response.Headers, 1_200_000_000, 2, DateTimeOffset.UnixEpoch));
        response.Headers.TryAddWithoutValidation("Retry-After", "1");
        Assert.Equal(500, RetryAfter.GetDelayMs(response.Headers, 500, 3, DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void RetryAfterAppliesTheFullCapToEachHint()
    {
        var now = new DateTimeOffset(2026, 12, 25, 15, 0, 0, TimeSpan.Zero);
        string[] hints = [new string('9', 40), new string('9', 400), "Fri, 25 Dec 2026 15:00:10 GMT", "1.5"];
        var delays = hints.Select(hint =>
        {
            using var response = new HttpResponseMessage();
            response.Headers.TryAddWithoutValidation("Retry-After", hint);
            return RetryAfter.GetDelayMs(response.Headers, 750, 4, now);
        });
        Assert.Equal([3000L, 3000L, 3000L, 750L], delays);
    }

    [Theory]
    [InlineData(2028, 2, 29, "Tuesday, 01-Mar-78 12:00:00 GMT", 1000)]
    [InlineData(2028, 3, 1, "Tuesday, 01-Mar-78 12:00:00 GMT", 3000)]
    [InlineData(2050, 12, 25, "Tuesday, 29-Feb-00 00:00:00 GMT", 0)]
    [InlineData(2350, 12, 25, "Tuesday, 29-Feb-00 00:00:00 GMT", 3000)]
    public void RetryAfterResolvesRfc850CenturyAcrossLeapDays(int year, int month, int day, string hint, int delayMs)
    {
        var now = new DateTimeOffset(year, month, day, 12, 0, 0, TimeSpan.Zero);
        using var response = new HttpResponseMessage();
        response.Headers.TryAddWithoutValidation("Retry-After", hint);
        Assert.Equal(delayMs, RetryAfter.GetDelayMs(response.Headers, 1000, 3, now));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ZeroRetryAfterOverridesTheConfiguredPause(bool responses)
    {
        var config = MockOpenAIConfig();
        config.UseResponsesApi = responses;
        config.MaxRetries = 1;
        config.MaxPauseMs = 60_000;
        var handler = new RetryOnceHandler(responses ? ResponsesBody("{}", "ok") : CannedResponse().Item1);
        using var model = new LanguageModel(config, client: new HttpClient(handler));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        string text = await model.CompleteAsync("hello", cancelToken: timeout.Token);
        Assert.Equal(responses ? "ok" : "Hello there!", text.Trim());
        Assert.Equal(2, handler.Calls);
    }

    private sealed class RetryOnceHandler(string reply) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (++Calls == 1)
            {
                var response = new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable);
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
                return Task.FromResult(response);
            }
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(reply) });
        }
    }

    [Fact]
    public async Task TestResponse()
    {
        var config = MockOpenAIConfig();
        var (jsonResponse, expected) = CannedResponse();
        var handler = new MockHttpHandler(jsonResponse);
        using LanguageModel model = new LanguageModel(config, null, new HttpClient(handler));
        var modelResponse = await model.CompleteAsync("Hello");
        Assert.Equal(expected, modelResponse.Trim());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"choices":[]}""")]
    [InlineData("""{"choices":{}}""")]
    [InlineData("""{"choices":[null]}""")]
    [InlineData("""{"choices":[{}]}""")]
    [InlineData("""{"choices":[{"message":null}]}""")]
    [InlineData("""{"choices":[{"message":{}}]}""")]
    [InlineData("""{"choices":[{"message":{"role":false,"content":"partial"}}]}""", "partial")]
    [InlineData("""{"choices":[{"message":{"role":{},"content":""}}]}""", "")]
    [InlineData("""{"choices":[{"message":{"content":null}}]}""")]
    [InlineData("""{"choices":[{"message":{"content":[]}}]}""")]
    public async Task MalformedChatReplyCannotTriggerRepair(string body, string? expectedText = null)
    {
        var reply = JsonNode.Parse(body);
        reply["model"] = "chat-model";
        reply["usage"] = new JsonObject { ["total_tokens"] = 15 };
        var choice = reply["choices"] is JsonArray { Count: > 0 } choices ? choices[0] as JsonObject : null;
        if (choice is not null)
        {
            choice["finish_reason"] = "length";
        }
        var handler = new MockHttpHandler(reply.ToJsonString());
        using var model = new LanguageModel(MockOpenAIConfig(), client: new HttpClient(handler));
        var translator = new JsonTranslator<SentimentResponse>(model);

        var error = await Assert.ThrowsAsync<JsonException>(() => translator.TranslateAsync("hello"));
        Assert.Equal(1, handler.RequestCount);
        var info = Assert.IsType<CompletionInfo>(error.Data[CompletionInfo.ExceptionDataKey]);
        Assert.Equal("chat-model", info.Model);
        Assert.Equal(15, info.Usage.TotalTokens);
        Assert.Equal(handler.JsonResponse, info.Raw.Value.GetRawText());
        Assert.Equal(choice is null ? null : CompletionFinishReason.Length, info.FinishReason);
        if (expectedText is null)
        {
            Assert.False(error.Data.Contains(FailureInfo.ExceptionDataKey));
        }
        else
        {
            Assert.Contains("role", error.Message);
            Assert.DoesNotContain("partial", error.Message);
            var failure = Assert.IsType<FailureInfo>(error.Data[FailureInfo.ExceptionDataKey]);
            Assert.Equal(expectedText, failure.ResponseText);
            Assert.False(failure.HasValue);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeepProviderJsonIsNotRetried(bool responses)
    {
        var config = MockOpenAIConfig();
        config.UseResponsesApi = responses;
        var handler = new MockHttpHandler("{\"nested\":" + new string('[', 100) + new string(']', 100) + "}");
        using var model = new LanguageModel(config, client: new HttpClient(handler));

        await Assert.ThrowsAsync<JsonException>(() => model.CompleteAsync("hello"));
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task TestConfig_Azure()
    {
        OpenAIConfig config = MockOpenAIConfig();
        config.Endpoint = "https://yourresourcename.openai.azure.com/openai/deployments/deploymentid/chat/completions?api-version=";
        config.Model = "YOUR_MODEL";
        config.ApiVersion = "53";

        var (jsonResponse, expected) = CannedResponse();
        var handler = new MockHttpHandler(jsonResponse);
        LanguageModel model = new LanguageModel(config, null, new HttpClient(handler));
        await model.CompleteAsync("Hello");

        Assert.Equal(config.Endpoint.ToLower(), handler.LastRequest.RequestUri.AbsoluteUri.ToLower());

        model.Dispose();

        config.Endpoint = "https://yourresourcename.openai.azure.com/";
        model = new LanguageModel(config, null, new HttpClient(handler));
        await model.CompleteAsync("Hello");

        string requestUrl = handler.LastRequest.RequestUri.AbsoluteUri.ToLower();
        string expectedUrl = $"{config.Endpoint}openai/deployments/{config.Model}/chat/completions?api-version={config.ApiVersion}".ToLower();
        Assert.Equal(expectedUrl, requestUrl);
    }

    private sealed class TestTokenProvider : IApiTokenProvider
    {
        private int _attempt;
        public string Prefix { get; init; } = "test-token-";
        public Task<string> GetAccessTokenAsync(CancellationToken cancelToken) => Task.FromResult($"{Prefix}{++_attempt}");
        public object GetCredential() => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExplicitAzureProviderNeedsNoKeyAndRunsForEachAttempt(bool responses)
    {
        var config = MockOpenAIConfig();
        config.UseResponsesApi = responses;
        config.ApiKey = null;
        config.MaxRetries = 1;
        config.MaxPauseMs = 0;
        Assert.Throws<ArgumentException>(() => config.Validate());
        config.ApiTokenProvider = new TestTokenProvider();
        var handler = MockHttpHandler.ErrorResponder(429);
        using var model = new LanguageModel(config, client: new HttpClient(handler));

        await Assert.ThrowsAsync<HttpRequestException>(() => model.CompleteAsync("hello"));
        Assert.Equal(2, handler.RequestCount);
        Assert.Equal("Bearer test-token-2", handler.LastRequest.Headers.Authorization.ToString());
        Assert.False(handler.LastRequest.Headers.Contains("api-key"));
    }

    [Fact]
    public async Task InvalidAzureTokenFailsBeforeDispatch()
    {
        var config = MockOpenAIConfig();
        config.ApiKey = null;
        config.ApiTokenProvider = new TestTokenProvider { Prefix = "invalid token " };
        var handler = new MockHttpHandler(CannedResponse().Item1);
        using var model = new LanguageModel(config, client: new HttpClient(handler));

        await Assert.ThrowsAsync<InvalidOperationException>(() => model.CompleteAsync("hello"));
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task TestConfig_OAI()
    {
        OpenAIConfig config = MockOpenAIConfig();
        config.Azure = false;
        config.Endpoint = "https://api.openai.com/v1/chat/completions";
        config.Model = "yourmodel";
        config.Organization = "yourorg";

        var (jsonResponse, expected) = CannedResponse();
        var handler = new MockHttpHandler(jsonResponse);
        using LanguageModel model = new LanguageModel(config, null, new HttpClient(handler));
        await model.CompleteAsync("Hello");

        HttpRequestMessage lastRequest = handler.LastRequest;
        lastRequest.Headers.Contains("OpenAI-Organization");
        lastRequest.Headers.Contains("Bearer");

        string requestUrl = handler.LastRequest.RequestUri.AbsoluteUri.ToLower();
        Assert.Equal(config.Endpoint.ToLower(), requestUrl);
    }

    private (string, string) CannedResponse()
    {
        const string jsonResponse = @"{
          ""id"": ""chatcmpl-123"",
          ""object"": ""chat.completion"",
          ""created"": 1677652288,
          ""model"": ""gpt-3.5-turbo-0613"",
          ""choices"": [{
            ""index"": 0,
            ""message"": {
              ""role"": ""assistant"",
              ""content"": ""\n\nHello there!"",
            },
            ""finish_reason"": ""stop""
          }],
          ""usage"": {
            ""prompt_tokens"": 9,
            ""completion_tokens"": 12,
            ""total_tokens"": 21
          }
        }";
        return (jsonResponse, "Hello there!");
    }

    [Fact]
    public async Task TestCompletionInfo()
    {
        var config = MockOpenAIConfig();
        var (jsonResponse, expected) = CannedResponse();
        var handler = new MockHttpHandler(jsonResponse);
        using LanguageModel model = new LanguageModel(config, null, new HttpClient(handler));

        LanguageModelResponse response = await model.CompleteWithMetadataAsync("Hello");

        Assert.Equal(expected, response.Text.Trim());
        Assert.NotNull(response.Info);
        Assert.Equal("gpt-3.5-turbo-0613", response.Info.Model);
        Assert.Equal(CompletionFinishReason.Stop, response.Info.FinishReason);
        Assert.NotNull(response.Info.Usage);
        Assert.Equal(9, response.Info.Usage.PromptTokens);
        Assert.Equal(12, response.Info.Usage.CompletionTokens);
        Assert.Equal(21, response.Info.Usage.TotalTokens);
        Assert.NotNull(response.Info.Raw);
        Assert.Equal("chatcmpl-123", response.Info.Raw.Value.GetProperty("id").GetString());
    }

    [Fact]
    public async Task TestResponsesApi()
    {
        OpenAIConfig config = MockOpenAIConfig(azure: false);
        config.Endpoint = "https://api.openai.com/v1/responses";
        const string jsonResponse = @"{
          ""id"": ""resp-123"",
          ""object"": ""response"",
          ""status"": ""completed"",
          ""model"": ""gpt-4.1-2025-04-14"",
          ""output"": [{
            ""type"": ""message"",
            ""role"": ""assistant"",
            ""content"": [{ ""type"": ""output_text"", ""text"": ""Hi there!"" }]
          }],
          ""usage"": { ""input_tokens"": 20, ""output_tokens"": 5, ""total_tokens"": 25 }
        }";
        var handler = new MockHttpHandler(jsonResponse);
        using LanguageModel model = new LanguageModel(config, null, new HttpClient(handler));

        LanguageModelResponse response = await model.CompleteWithMetadataAsync("Hello");

        // Routed to the /responses endpoint.
        Assert.Equal("https://api.openai.com/v1/responses", handler.LastRequest.RequestUri.AbsoluteUri);
        // Text + normalized info parsed from the Responses response shape.
        Assert.Equal("Hi there!", response.Text);
        Assert.Equal(CompletionFinishReason.Stop, response.Info.FinishReason);
        Assert.NotNull(response.Info.Usage);
        Assert.Equal(20, response.Info.Usage.PromptTokens);
        Assert.Equal(5, response.Info.Usage.CompletionTokens);
        Assert.Equal(25, response.Info.Usage.TotalTokens);
    }

    private static string ResponsesBody(string fields, params string[] fragments)
    {
        var body = JsonNode.Parse(fields);
        body["output"] = JsonSerializer.SerializeToNode(new[]
        {
            new { type = "message", content = fragments.Select(text => new { type = "output_text", text }) }
        });
        body["usage"] = new JsonObject { ["total_tokens"] = 12 };
        return body.ToJsonString();
    }

    [Theory]
    [InlineData("""{"status":"incomplete","incomplete_details":{"reason":"max_output_tokens"}}""", CompletionFinishReason.Length)]
    [InlineData("""{"status":"failed"}""", CompletionFinishReason.Other)]
    [InlineData("""{"status":"in_progress"}""", CompletionFinishReason.Other)]
    [InlineData("""{"status":false}""", CompletionFinishReason.Other)]
    [InlineData("""{"status":"completed","incomplete_details":{"reason":"content_filter"}}""", CompletionFinishReason.ContentFilter)]
    [InlineData("""{"incomplete_details":false}""", CompletionFinishReason.Other)]
    [InlineData("""{"error":{}}""", CompletionFinishReason.Other)]
    public async Task IncompleteResponsesFailBeforeValidationAndKeepDiagnostics(string fields, CompletionFinishReason reason)
    {
        var config = MockOpenAIConfig(azure: false);
        config.UseResponsesApi = true;
        var handler = new MockHttpHandler(ResponsesBody(fields, "{\"sentiment\":", "\"positive\"}"));
        using var model = new LanguageModel(config, client: new HttpClient(handler));
        var translator = new JsonTranslator<SentimentResponse>(model);

        var error = await Assert.ThrowsAsync<JsonException>(() => translator.TranslateToResultAsync("hello"));
        Assert.Equal(1, handler.RequestCount);
        var failure = Assert.IsType<FailureInfo>(error.Data[FailureInfo.ExceptionDataKey]);
        Assert.False(failure.HasValue);
        Assert.Equal("""{"sentiment":"positive"}""", failure.ResponseText);
        Assert.DoesNotContain("positive", error.Message);
        var info = Assert.IsType<CompletionInfo>(error.Data[CompletionInfo.ExceptionDataKey]);
        Assert.Equal(reason, info.FinishReason);
        Assert.Equal(12, info.Usage.TotalTokens);
        Assert.Equal(handler.JsonResponse, info.Raw.Value.GetRawText());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("""{"text":"untyped"}""")]
    [InlineData("""{"type":null,"text":"untyped"}""")]
    [InlineData("""{"type":false,"text":"untyped"}""")]
    [InlineData("""{"type":" ","text":"untyped"}""")]
    [InlineData("""{"type":"output_text"}""")]
    [InlineData("""{"type":"output_text","text":null}""")]
    [InlineData("""{"type":"output_text","text":42}""")]
    [InlineData("""{"type":"refusal","refusal":"declined"}""")]
    [InlineData("""{"type":"refusal"}""")]
    [InlineData("""{"type":"blocked"}""")]
    [InlineData("""{"type":"other","text":"not output text"}""")]
    public async Task BadTextFragmentRejectsOtherwiseValidJsonAndRetainsBothSides(string fragment)
    {
        var config = MockOpenAIConfig(azure: false);
        config.UseResponsesApi = true;
        var body = JsonNode.Parse(ResponsesBody("""{"status":"completed","model":"test-model"}""", "{\"sentiment\":", "\"positive\"}"));
        body["output"][0]["content"].AsArray().Insert(1, JsonNode.Parse(fragment));
        var handler = new MockHttpHandler(body.ToJsonString());
        using var model = new LanguageModel(config, client: new HttpClient(handler));
        var translator = new JsonTranslator<SentimentResponse>(model);

        var error = await Assert.ThrowsAsync<JsonException>(() => translator.TranslateAsync("hello"));
        Assert.Equal(1, handler.RequestCount);
        Assert.DoesNotContain("positive", error.Message);
        var failure = Assert.IsType<FailureInfo>(error.Data[FailureInfo.ExceptionDataKey]);
        Assert.False(failure.HasValue);
        Assert.Equal("""{"sentiment":"positive"}""", failure.ResponseText);
        var info = Assert.IsType<CompletionInfo>(error.Data[CompletionInfo.ExceptionDataKey]);
        Assert.Equal("test-model", info.Model);
        Assert.Equal(12, info.Usage.TotalTokens);
        Assert.Equal(handler.JsonResponse, info.Raw.Value.GetRawText());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{"type":"message","content":"not an array"}""")]
    [InlineData("""{"type":"message","content":null}""")]
    [InlineData("""{"content":[{"type":"output_text","text":"untyped"}]}""")]
    public async Task MalformedOutputItemDoesNotDiscardOtherMessages(string badItem)
    {
        var config = MockOpenAIConfig();
        config.UseResponsesApi = true;
        var body = JsonNode.Parse(ResponsesBody("""{"status":"completed"}""", "first"));
        body["output"].AsArray().Add(JsonNode.Parse(badItem));
        body["output"].AsArray().Add(JsonNode.Parse(ResponsesBody("{}", "last"))["output"][0].DeepClone());
        var handler = new MockHttpHandler(body.ToJsonString());
        using var model = new LanguageModel(config, client: new HttpClient(handler));

        var error = await Assert.ThrowsAsync<JsonException>(() => model.CompleteAsync("hello"));
        Assert.Equal(1, handler.RequestCount);
        var info = Assert.IsType<CompletionInfo>(error.Data[CompletionInfo.ExceptionDataKey]);
        Assert.Equal(12, info.Usage.TotalTokens);
        Assert.Equal(handler.JsonResponse, info.Raw.Value.GetRawText());
        Assert.Equal("firstlast", Assert.IsType<FailureInfo>(error.Data[FailureInfo.ExceptionDataKey]).ResponseText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MalformedUsageKeepsAvailableMetadataWithoutAcceptingTheReply(bool responses)
    {
        var config = MockOpenAIConfig();
        config.UseResponsesApi = responses;
        var body = JsonNode.Parse(responses ? ResponsesBody("{}", "partial") : CannedResponse().Item1,
            documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true });
        body["model"] = "reported";
        body["usage"][responses ? "input_tokens" : "prompt_tokens"] = "not a number";
        body["usage"]["total_tokens"] = 18;
        body["usage"][responses ? "input_tokens_details" : "prompt_tokens_details"] = new JsonObject { ["cached_tokens"] = 4 };
        body["usage"][responses ? "output_tokens_details" : "completion_tokens_details"] = new JsonObject { ["reasoning_tokens"] = 2 };
        var handler = new MockHttpHandler(body.ToJsonString());
        using var model = new LanguageModel(config, client: new HttpClient(handler));

        var error = await Assert.ThrowsAsync<JsonException>(() => model.CompleteWithMetadataAsync("hello"));
        Assert.Equal(1, handler.RequestCount);
        var info = Assert.IsType<CompletionInfo>(error.Data[CompletionInfo.ExceptionDataKey]);
        Assert.Equal("reported", info.Model);
        Assert.Equal(18, info.Usage.TotalTokens);
        Assert.Equal(4, info.Usage.CachedPromptTokens);
        Assert.Equal(2, info.Usage.ReasoningTokens);
        Assert.Equal(handler.JsonResponse, info.Raw.Value.GetRawText());
        var failure = Assert.IsType<FailureInfo>(error.Data[FailureInfo.ExceptionDataKey]);
        Assert.Equal(responses ? "partial" : CannedResponse().Item2, failure.ResponseText.Trim());
        Assert.DoesNotContain("not a number", error.Message);
    }

    [Theory]
    [InlineData("""{"status":"completed","output":[]}""")]
    [InlineData("""{"output":[{"type":"message","content":[{"type":"output_text","text":"\ud800"}]}]}""")]
    [InlineData("""{"output":[{"type":"message","status":false,"content":[{"type":"output_text","text":"partial"}]}]}""")]
    [InlineData("""{"output":[{"type":"message","content":[{"type":"output_text","text":"{"},{"type":"output_text"}]}]}""")]
    [InlineData("""{"output":[{"type":"message","content":[{"type":"output_text","text":"{"}]},{"type":"message","content":[{"type":"refusal"}]}]}""")]
    [InlineData("""{"output":[{"type":"message","status":"incomplete","content":[{"type":"output_text","text":"{"}]}]}""")]
    [InlineData("""{"status":"incomplete","output":[{"type":"message","content":[{"type":"output_text","text":"{"}]}]}""")]
    public async Task MissingOrTruncatedResponsesTextIsNotRepaired(string body)
    {
        var config = MockOpenAIConfig();
        config.UseResponsesApi = true;
        var handler = new MockHttpHandler(body);
        using var model = new LanguageModel(config, client: new HttpClient(handler));

        var error = await Assert.ThrowsAsync<JsonException>(() => new JsonTranslator<SentimentResponse>(model).TranslateAsync("hello"));
        var info = Assert.IsType<CompletionInfo>(error.Data[CompletionInfo.ExceptionDataKey]);
        Assert.Equal(body, info.Raw.Value.GetRawText());
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task CompletedMalformedModelTextCanStillBeRepaired()
    {
        var config = MockOpenAIConfig();
        config.UseResponsesApi = true;
        var handler = new MockHttpHandler(ResponsesBody("""{"status":"completed"}""", "{\"sentiment\":"));
        using var model = new LanguageModel(config, client: new HttpClient(handler));
        var translator = new JsonTranslator<SentimentResponse>(model);
        translator.AttemptingRepair += _ =>
            handler.JsonResponse = ResponsesBody("""{"status":null,"incomplete_details":null}""", """{"sentiment":"positive"}""");

        Assert.Equal("positive", (await translator.TranslateAsync("hello")).Sentiment);
        Assert.Equal(2, handler.RequestCount);
    }

    [Theory]
    [InlineData(true, true, "https://resource.example/", "https://resource.example/openai/responses?api-version=2025-04-01-preview")]
    [InlineData(true, true, "https://resource.example/openai/deployments/test-model/chat/completions?api-version=old", "https://resource.example/openai/responses?api-version=2025-04-01-preview")]
    [InlineData(true, true, "https://resource.example/openai/v1/chat/completions", "https://resource.example/openai/v1/responses")]
    [InlineData(true, true, "https://resource.example/openai/v1/", "https://resource.example/openai/v1/responses")]
    [InlineData(true, false, "https://resource.example/openai/responses?api-version=old", "https://resource.example/openai/deployments/test-model/chat/completions?api-version=2025-04-01-preview")]
    [InlineData(true, false, "https://resource.example/openai/v1/responses", "https://resource.example/openai/v1/chat/completions")]
    [InlineData(true, false, "https://resource.example/openai/v1/", "https://resource.example/openai/v1/chat/completions")]
    [InlineData(true, false, "https://resource.example/openai/v1?test=1", "https://resource.example/openai/v1/chat/completions?test=1")]
    [InlineData(false, true, "https://api.example/v1/chat/completions?test=1", "https://api.example/v1/responses?test=1")]
    [InlineData(false, true, "https://api.example/v1/?test=1", "https://api.example/v1/responses?test=1")]
    [InlineData(false, false, "https://api.example/v1/responses/?test=1", "https://api.example/v1/chat/completions?test=1")]
    public async Task ApiSelectionPreservesEndpointAndRequestShape(bool azure, bool responsesApi, string endpoint, string expectedEndpoint)
    {
        var config = MockOpenAIConfig(azure);
        config.Endpoint = endpoint;
        config.Model = "test-model";
        config.ApiVersion = "2025-04-01-preview";
        config.UseResponsesApi = responsesApi;
        string json = responsesApi ?
            "{\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"hello\"}]}]}" :
            "{\"choices\":[{\"message\":{\"content\":\"hello\"}}]}";
        var handler = new MockHttpHandler(json);
        using var model = new LanguageModel(config, client: new HttpClient(handler));
        var settings = new TranslationSettings { MaxTokens = 32, Temperature = 0.3 };

        Task<string> completion = model.CompleteAsync("Hello", settings);
        Assert.Equal("hello", await completion);
        Assert.Equal(expectedEndpoint, handler.LastRequest.RequestUri.AbsoluteUri);
        JsonObject body = JsonNode.Parse(handler.LastRequestBody).AsObject();
        Assert.True(body.ContainsKey(responsesApi ? "input" : "messages"));
        Assert.False(body.ContainsKey(responsesApi ? "messages" : "input"));
        Assert.Equal(32, body[responsesApi ? "max_output_tokens" : "max_tokens"].GetValue<int>());
        Assert.Equal(0.3, body["temperature"].GetValue<double>());
        bool needsModel = responsesApi || !azure || expectedEndpoint.Contains("/openai/v1/");
        Assert.Equal(needsModel ? "test-model" : null, body["model"]?.GetValue<string>());
    }

    [Fact]
    public async Task ResponsesIncludeAllTextPartsAndMessages()
    {
        var config = MockOpenAIConfig(azure: false);
        config.Endpoint = "https://api.example/v1/responses";
        const string json = """
            {
              "status": "completed",
              "output": [
                {"type": "reasoning"},
                {"type": "message", "content": [
                  {"type": "output_text", "text": "first"},
                  {"type": "output_text", "text": "second"}
                ]},
                {"type": "message", "content": [{"type": "output_text", "text": "third"}]}
              ]
            }
            """;
        using var model = new LanguageModel(config, client: new HttpClient(new MockHttpHandler(json)));

        var response = await model.CompleteWithMetadataAsync("Hello");

        Assert.Equal("firstsecondthird", response.Text);
        Assert.Equal(CompletionFinishReason.Stop, response.Info.FinishReason);
    }

    [Fact]
    public void Test_Prompt()
    {
        Prompt prompt = new Prompt();
        prompt.AppendInstruction("Help the user translate approximate date ranges into precise ones");
        prompt.Add(PromptLibrary.Now());
        prompt.AppendResponse("OK, thank you");

        Assert.Equal(PromptSection.Sources.System, prompt[0].Source);
        Assert.Equal(PromptSection.Sources.System, prompt[1].Source);
        Assert.Equal(PromptSection.Sources.Assistant, prompt[2].Source);

    }

}
