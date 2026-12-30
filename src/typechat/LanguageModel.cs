// Copyright (c) Microsoft. All rights reserved.

using System.Text.Json;

namespace Microsoft.TypeChat;

/// <summary>
/// A lightweight ILanguageModel implementation over OpenAI or Azure OpenAI Chat Completion or
/// Responses REST API endpoints
/// </summary>
public class LanguageModel : ILanguageModelWithMetadata, IDisposable
{
    private static readonly TranslationSettings s_defaultSettings = new TranslationSettings();

    private readonly OpenAIConfig _config;
    private readonly ModelInfo _model;
    private HttpClient _client;
    private string _endPoint;
    private bool _useResponsesApi;

    /// <summary>
    /// Create an OpenAILanguageModel object using the given OpenAIConfig
    /// config.Endpoint must support the selected Chat Completions or Responses API.
    /// </summary>
    /// <param name="config">configuration to use</param>
    /// <param name="model">information about the target model</param>
    /// <param name="client">http client to use</param>
    public LanguageModel(OpenAIConfig config, ModelInfo? model = null, HttpClient? client = null)
    {
        ArgumentVerify.ThrowIfNull(config, nameof(config));
        config.Validate();
        if (string.IsNullOrWhiteSpace(model?.Name ?? config.Model))
        {
            throw new ArgumentException($"Set {OpenAIConfig.VariableNames.OPENAI_MODEL} or supply a model or deployment name.", nameof(model));
        }

        _config = config;
        _model = model ?? _config.Model;
        _client = client ?? new HttpClient();
        ConfigureClient();
    }

    /// <summary>
    /// Information about the language model
    /// </summary>
    public ModelInfo ModelInfo => _model;

    /// <summary>
    /// Get a completion for the given prompt
    /// </summary>
    /// <param name="prompt">prompt</param>
    /// <param name="settings">translation settings such as temperature</param>
    /// <param name="cancelToken">cancellation token</param>
    /// <returns></returns>
    public async Task<string> CompleteAsync(Prompt prompt, TranslationSettings? settings = null, CancellationToken cancelToken = default)
    {
        LanguageModelResponse response = await CompleteWithMetadataAsync(prompt, settings, cancelToken).ConfigureAwait(false);
        return response.Text;
    }

    /// <inheritdoc cref="ILanguageModelWithMetadata.CompleteWithMetadataAsync"/>
    public async Task<LanguageModelResponse> CompleteWithMetadataAsync(Prompt prompt, TranslationSettings? settings = null, CancellationToken cancelToken = default)
    {
        ArgumentVerify.ThrowIfNullOrEmpty<IPromptSection>(prompt, nameof(prompt));
        cancelToken.ThrowIfCancellationRequested();

        double? temperature = GetRequestTemperature(settings ?? s_defaultSettings);
        if (_useResponsesApi)
        {
            var responsesRequest = CreateResponsesRequest(prompt, settings);
            responsesRequest.temperature = temperature;
            var reply = await _client.GetJsonResponseAsync(_endPoint, responsesRequest, _config.MaxRetries, _config.MaxPauseMs, _config.ApiTokenProvider, cancelToken).ConfigureAwait(false);
            return ReadResponsesCompletion(reply);
        }

        var request = CreateRequest(prompt, settings);
        request.temperature = temperature;
        var response = await _client.GetJsonResponseAsync(_endPoint, request, _config.MaxRetries, _config.MaxPauseMs, _config.ApiTokenProvider, cancelToken).ConfigureAwait(false);
        return ReadChatCompletion(response);
    }

    private static double? GetRequestTemperature(TranslationSettings settings)
    {
        double value = settings.Temperature;
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            throw new ArgumentOutOfRangeException(nameof(settings), value, "Temperature must be finite.");
        }
        return settings.OmitTemperature ? null : Math.Max(0, value);
    }

    private Request CreateRequest(Prompt prompt, TranslationSettings? settings = null)
    {
        var request = Request.Create(prompt, settings ?? s_defaultSettings);
        if (!_config.Azure || EndpointUsesAzureV1(_endPoint))
        {
            request.model = _model.Name;
        }
        return request;
    }

    private ResponsesRequest CreateResponsesRequest(Prompt prompt, TranslationSettings? settings = null)
    {
        // The Responses API always carries the model/deployment in the request body.
        return ResponsesRequest.Create(_model.Name, prompt, settings ?? s_defaultSettings);
    }

    private void ConfigureClient()
    {
        if (_config.Azure)
        {
            bool wantResponses = _config.UseResponsesApi ?? EndpointTargetsResponses(_config.Endpoint);
            if (wantResponses)
            {
                // Route to the Responses API regardless of how the endpoint is written (base url,
                // a chat/completions url, or an explicit /responses url).
                _endPoint = BuildAzureResponsesEndpoint(_config.Endpoint, _config.ApiVersion);
            }
            else if (_config.Endpoint.IndexOf(@"chat/completions", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                // A fully qualified chat/completions endpoint was supplied - use it as-is.
                _endPoint = _config.Endpoint;
            }
            else if (EndpointUsesAzureV1(_config.Endpoint))
            {
                _endPoint = BuildApiEndpoint(_config.Endpoint, "/responses", "/chat/completions");
            }
            else
            {
                string path = $"openai/deployments/{_model.Name}/chat/completions?api-version={_config.ApiVersion}";
                Uri baseUri = new Uri(_config.Endpoint);
                if (EndpointTargetsResponses(_config.Endpoint))
                {
                    baseUri = new Uri(baseUri.GetLeftPart(UriPartial.Authority));
                }
                _endPoint = new Uri(baseUri, path).AbsoluteUri;
            }
            if (!_config.HasTokenProvider)
            {
                _client.DefaultRequestHeaders.Add("api-key", _config.ApiKey);
            }
        }
        else
        {
            bool endpointTargetsResponses = EndpointTargetsResponses(_config.Endpoint);
            bool wantResponses = _config.UseResponsesApi ?? endpointTargetsResponses;
            if (!wantResponses && endpointTargetsResponses)
            {
                _endPoint = BuildApiEndpoint(_config.Endpoint, "/responses", "/chat/completions");
            }
            else
            {
                _endPoint = wantResponses ? BuildResponsesEndpoint(_config.Endpoint) : _config.Endpoint;
            }
            _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _config.ApiKey);
            if (!string.IsNullOrEmpty(_config.Organization))
            {
                _client.DefaultRequestHeaders.Add("OpenAI-Organization", _config.Organization);
            }
        }
        _useResponsesApi = _config.UseResponsesApi ?? EndpointTargetsResponses(_endPoint);
        if (_config.TimeoutMs > 0)
        {
            _client.Timeout = TimeSpan.FromMilliseconds(_config.TimeoutMs);
        }
    }

    /// <summary>
    /// Build an Azure OpenAI Responses API endpoint from any Azure endpoint. The Responses route is
    /// resource scoped (not deployment scoped). Preserve v1 endpoints; older endpoints use
    /// "/openai/responses?api-version=...". The model/deployment is carried in the request body.
    /// </summary>
    private static string BuildAzureResponsesEndpoint(string endpoint, string apiVersion)
    {
        if (EndpointTargetsResponses(endpoint))
        {
            return endpoint;
        }
        if (EndpointUsesAzureV1(endpoint))
        {
            return BuildResponsesEndpoint(endpoint);
        }
        Uri authority = new Uri(new Uri(endpoint).GetLeftPart(UriPartial.Authority));
        string path = string.IsNullOrEmpty(apiVersion) ? "openai/responses" : $"openai/responses?api-version={apiVersion}";
        return new Uri(authority, path).AbsoluteUri;
    }

    /// <summary>
    /// Build an OpenAI (non-Azure) Responses API endpoint. If the endpoint targets chat/completions,
    /// it is rewritten to the sibling "responses" route; otherwise "responses" is appended.
    /// </summary>
    private static string BuildResponsesEndpoint(string endpoint)
    {
        if (EndpointTargetsResponses(endpoint))
        {
            return endpoint;
        }
        return BuildApiEndpoint(endpoint, "/chat/completions", "/responses");
    }

    private static string BuildApiEndpoint(string endpoint, string oldPath, string newPath)
    {
        int suffixIndex = endpoint.IndexOfAny(new[] { '?', '#' });
        string path = (suffixIndex >= 0 ? endpoint.Substring(0, suffixIndex) : endpoint).TrimEnd('/');
        if (path.EndsWith(oldPath, StringComparison.OrdinalIgnoreCase))
        {
            path = path.Substring(0, path.Length - oldPath.Length);
        }
        return path + newPath + (suffixIndex >= 0 ? endpoint.Substring(suffixIndex) : string.Empty);
    }

    private static bool EndpointUsesAzureV1(string endpoint)
    {
        return Uri.TryCreate(endpoint, UriKind.Absolute, out Uri uri) &&
            (uri.AbsolutePath.TrimEnd('/').Equals("/openai/v1", StringComparison.OrdinalIgnoreCase) ||
             uri.AbsolutePath.StartsWith("/openai/v1/", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Returns true when the given endpoint targets the OpenAI Responses API (path ends with
    /// "/responses", ignoring any query string).
    /// </summary>
    internal static bool EndpointTargetsResponses(string endpoint)
    {
        if (string.IsNullOrEmpty(endpoint))
        {
            return false;
        }
        string path = endpoint;
        if (Uri.TryCreate(endpoint, UriKind.Absolute, out Uri uri))
        {
            path = uri.AbsolutePath;
        }
        else
        {
            int query = path.IndexOf('?');
            if (query >= 0)
            {
                path = path.Substring(0, query);
            }
        }
        path = path.TrimEnd('/');
        return path.EndsWith("/responses", StringComparison.OrdinalIgnoreCase);
    }

    private struct Request
    {
        public string? model { get; set; }
        public Message[] messages { get; set; }
        public double? temperature { get; set; }
        public int? max_tokens { get; set; }

        public static Request Create(Prompt prompt, TranslationSettings settings)
        {
            return new Request
            {
                messages = Message.Create(prompt),
                max_tokens = (settings.MaxTokens > 0) ? settings.MaxTokens : null
            };
        }
    }

    // A request message. 'content' is either a string (text only) or an array of
    // ContentPart (multimodal). System.Text.Json serializes the object by its runtime type.
    private struct Message
    {
        public string role { get; set; }
        public object content { get; set; }

        public static Message[] Create(Prompt prompt, bool responses = false)
        {
            Message[] messages = new Message[prompt.Count];
            for (int i = 0; i < prompt.Count; ++i)
            {
                IPromptSection section = prompt[i];
                string? source = section.Source;
                messages[i] = new Message
                {
                    role = string.IsNullOrEmpty(source) ? PromptSection.Sources.User : source,
                    content = CreateContent(section, responses)
                };
            }
            return messages;
        }

        private static object CreateContent(IPromptSection section, bool responses)
        {
            if (section is IMultimodalPromptSection multimodal && HasImages(multimodal))
            {
                IReadOnlyList<PromptContentPart> parts = multimodal.ContentParts;
                if (responses)
                {
                    return parts.Select(ResponsesContentPart.Create).ToArray();
                }
                return parts.Select(ContentPart.Create).ToArray();
            }
            return section.GetText();
        }

        private static bool HasImages(IMultimodalPromptSection section)
        {
            IReadOnlyList<PromptContentPart> parts = section.ContentParts;
            for (int i = 0; i < parts.Count; ++i)
            {
                if (parts[i].IsImage)
                {
                    return true;
                }
            }
            return false;
        }
    }

    // A single content part for a Chat Completions multimodal message.
    private struct ContentPart
    {
        public string type { get; set; }
        public string? text { get; set; }
        public ImageUrl? image_url { get; set; }

        public static ContentPart Create(PromptContentPart part)
        {
            if (part.IsImage)
            {
                PromptImage image = part.Image!;
                return new ContentPart
                {
                    type = "image_url",
                    image_url = new ImageUrl
                    {
                        url = image.Url,
                        detail = DetailToString(image.Detail)
                    }
                };
            }
            return new ContentPart { type = "text", text = part.Text ?? string.Empty };
        }

        // Auto is the service default, so it is omitted from the wire format.
        public static string? DetailToString(ImageDetail detail)
        {
            switch (detail)
            {
                case ImageDetail.Low:
                    return "low";
                case ImageDetail.High:
                    return "high";
                default:
                    return null;
            }
        }
    }

    private struct ImageUrl
    {
        public string url { get; set; }
        public string? detail { get; set; }
    }

    private struct ResponsesContentPart
    {
        public string type { get; set; }
        public string? text { get; set; }
        public string? image_url { get; set; }
        public string? detail { get; set; }

        public static ResponsesContentPart Create(PromptContentPart part)
        {
            if (part.IsImage)
            {
                PromptImage image = part.Image!;
                return new ResponsesContentPart
                {
                    type = "input_image", image_url = image.Url, detail = ContentPart.DetailToString(image.Detail) ?? "auto"
                };
            }
            return new ResponsesContentPart { type = "input_text", text = part.Text ?? string.Empty };
        }
    }

    // Request for the OpenAI Responses API. Uses 'input' (array of messages) instead of 'messages',
    // and 'max_output_tokens' instead of 'max_tokens'.
    private struct ResponsesRequest
    {
        public string? model { get; set; }
        public Message[] input { get; set; }
        public double? temperature { get; set; }
        public int? max_output_tokens { get; set; }

        public static ResponsesRequest Create(string? model, Prompt prompt, TranslationSettings settings)
        {
            return new ResponsesRequest
            {
                model = model,
                input = Message.Create(prompt, responses: true),
                max_output_tokens = (settings.MaxTokens > 0) ? settings.MaxTokens : null
            };
        }
    }

    // Inspect the envelope before converting individual fields. A malformed field must
    // not discard the raw reply or unrelated diagnostics that were successfully read.
    private static JsonElement Field(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) ? value : default;

    private static bool HasValue(JsonElement value) =>
        value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);

    private static bool TryReadString(JsonElement value, out string? text)
    {
        text = null;
        if (value.ValueKind != JsonValueKind.String)
        {
            return false;
        }
        try
        {
            text = value.GetString();
            return true;
        }
        catch (InvalidOperationException)
        {
            // JsonElement defers decoding escaped surrogate pairs until GetString.
            return false;
        }
    }

    private static (CompletionInfo Info, bool Malformed) ReadCompletionInfo(JsonElement response, bool responsesApi)
    {
        var model = Field(response, "model");
        var usage = Field(response, "usage");
        bool malformed = !TryReadString(model, out var name) && HasValue(model);
        var info = new CompletionInfo { Raw = response, Model = name };
        if (usage.ValueKind != JsonValueKind.Object)
        {
            return (info, malformed || HasValue(usage));
        }

        int? Count(JsonElement source, string name)
        {
            if (HasValue(source) && source.ValueKind != JsonValueKind.Object)
            {
                malformed = true;
            }
            var value = Field(source, name);
            if (!HasValue(value))
            {
                return null;
            }
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int count))
            {
                return count;
            }
            malformed = true;
            return null;
        }

        info.Usage = new TokenUsage(
            Count(usage, responsesApi ? "input_tokens" : "prompt_tokens") ?? 0,
            Count(usage, responsesApi ? "output_tokens" : "completion_tokens") ?? 0,
            Count(usage, "total_tokens") ?? 0,
            Count(Field(usage, responsesApi ? "input_tokens_details" : "prompt_tokens_details"), "cached_tokens"),
            Count(Field(usage, responsesApi ? "output_tokens_details" : "completion_tokens_details"), "reasoning_tokens"));
        return (info, malformed);
    }

    private static LanguageModelResponse ReadChatCompletion(JsonElement response)
    {
        var (info, malformed) = ReadCompletionInfo(response, responsesApi: false);
        var choices = Field(response, "choices");
        if (choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0 ||
            choices[0].ValueKind != JsonValueKind.Object)
        {
            throw CompletionError("Chat Completions returned no choices.", info);
        }
        JsonElement choice = choices[0];
        var reason = Field(choice, "finish_reason");
        if (TryReadString(reason, out var finishReason))
        {
            info.FinishReason = NormalizeChatFinishReason(finishReason);
        }
        else if (HasValue(reason))
        {
            malformed = true;
        }
        var message = Field(choice, "message");
        var role = Field(message, "role");
        bool hasContent = TryReadString(Field(message, "content"), out var content);
        if (HasValue(role) && !TryReadString(role, out _))
        {
            throw CompletionError("Chat Completions returned a malformed message role.", info, content);
        }
        if (!hasContent)
        {
            throw CompletionError("Chat Completions returned no message text.", info);
        }
        if (malformed)
        {
            throw CompletionError("Chat Completions returned malformed metadata.", info, content);
        }
        return new LanguageModelResponse(content, info);
    }

    private static LanguageModelResponse ReadResponsesCompletion(JsonElement response)
    {
        var (info, malformed) = ReadCompletionInfo(response, responsesApi: true);
        var status = Field(response, "status");
        var details = Field(response, "incomplete_details");
        // Compatible endpoints may omit status. An explicit failure takes precedence over usable text.
        bool incomplete = IsIncomplete(status) || HasValue(details) || HasValue(Field(response, "error"));
        StringBuilder? fragments = null;
        var output = Field(response, "output");
        if (output.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in output.EnumerateArray())
            {
                incomplete |= IsIncomplete(Field(item, "status"));
                if (OutputType(item, ref malformed) != "message")
                {
                    continue;
                }
                var role = Field(item, "role");
                malformed |= HasValue(role) && !TryReadString(role, out _);
                var content = Field(item, "content");
                if (content.ValueKind != JsonValueKind.Array || content.GetArrayLength() == 0)
                {
                    malformed = true;
                    continue;
                }
                foreach (var part in content.EnumerateArray())
                {
                    if (OutputType(part, ref malformed) != "output_text")
                    {
                        continue;
                    }
                    if (!TryReadString(Field(part, "text"), out var value))
                    {
                        malformed = true;
                        continue;
                    }
                    (fragments ??= new StringBuilder()).Append(value);
                }
            }
        }
        string? text = fragments?.ToString();
        info.FinishReason = incomplete ? IncompleteFinishReason(details) :
            HasValue(status) ? CompletionFinishReason.Stop : null;
        if (incomplete)
        {
            throw CompletionError("Responses API did not complete the response.", info, text);
        }
        if (malformed || text is null)
        {
            throw CompletionError(malformed ? "Responses API returned a malformed response." :
                "Responses API returned no text.", info, text);
        }
        return new LanguageModelResponse(text, info);
    }

    private static string? OutputType(JsonElement item, ref bool malformed)
    {
        malformed |= !TryReadString(Field(item, "type"), out var type) || string.IsNullOrWhiteSpace(type);
        return type;
    }

    private static bool IsIncomplete(JsonElement status) =>
        HasValue(status) && (!TryReadString(status, out var value) || value != "completed");

    private static JsonException CompletionError(string message, CompletionInfo info, string? partialText = null)
    {
        var error = new JsonException(message);
        error.Data[CompletionInfo.ExceptionDataKey] = info;
        if (partialText is not null)
        {
            new FailureInfo { ResponseText = partialText }.AttachTo(error);
        }
        return error;
    }

    private static CompletionFinishReason? NormalizeChatFinishReason(string? reason)
    {
        return reason switch
        {
            "stop" => CompletionFinishReason.Stop,
            "length" => CompletionFinishReason.Length,
            "content_filter" => CompletionFinishReason.ContentFilter,
            "tool_calls" or "function_call" => CompletionFinishReason.ToolCalls,
            null => (CompletionFinishReason?)null,
            _ => CompletionFinishReason.Other,
        };
    }

    private static CompletionFinishReason IncompleteFinishReason(JsonElement details)
    {
        if (TryReadString(Field(details, "reason"), out var reason))
        {
            return reason switch
            {
                "max_output_tokens" => CompletionFinishReason.Length,
                "content_filter" => CompletionFinishReason.ContentFilter,
                _ => CompletionFinishReason.Other,
            };
        }
        return CompletionFinishReason.Other;
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _client?.Dispose();
            _client = null;
        }
    }

    public void Dispose()
    {
        // Do not change this code. Put cleanup code in 'Dispose(bool disposing)' method
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }
}
