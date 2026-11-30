// Copyright (c) Microsoft. All rights reserved.

using Microsoft.Extensions.AI;

namespace Microsoft.TypeChat;

/// <summary>
/// A LanguageModel that uses IChatClient
/// </summary>
public class ChatLanguageModel : ILanguageModelWithMetadata
{
    private readonly IChatClient _chatClient;
    private readonly ModelInfo _model;


    /// <summary>
    /// Create a new language model using the supplied IChatClient chatClient
    /// </summary>
    /// <param name="chatClient"></param>
    /// <param name="model"></param>
    public ChatLanguageModel(IChatClient chatClient, ModelInfo model)
    {
        ArgumentVerify.ThrowIfNull(chatClient, nameof(chatClient));
        _chatClient = chatClient;
        _model = model;
    }

    /// <summary>
    /// Information about the model
    /// </summary>
    public ModelInfo ModelInfo => _model;

    /// <summary>
    /// Return a completion for the prompt
    /// </summary>
    /// <param name="prompt"></param>
    /// <param name="settings"></param>
    /// <param name="cancelToken"></param>
    /// <returns></returns>
    public async Task<string> CompleteAsync(Prompt prompt, TranslationSettings? settings = null, CancellationToken cancelToken = default)
    {
        LanguageModelResponse response = await CompleteWithMetadataAsync(prompt, settings, cancelToken).ConfigureAwait(false);
        return response.Text;
    }

    /// <summary>
    /// Return a completion and metadata reported by the chat client.
    /// </summary>
    public async Task<LanguageModelResponse> CompleteWithMetadataAsync(Prompt prompt, TranslationSettings? settings = null, CancellationToken cancelToken = default)
    {
        List<ChatMessage> history = ToHistory(prompt);
        ChatOptions? options = ToRequestSettings(settings);
        var response = await _chatClient.GetResponseAsync(history, options: options, cancellationToken: cancelToken).ConfigureAwait(false);

        return new LanguageModelResponse(response.Text, BuildInfo(response));
    }

    private static CompletionInfo BuildInfo(ChatResponse response)
    {
        var info = new CompletionInfo
        {
            Model = response.ModelId,
            FinishReason = MapFinishReason(response.FinishReason)
        };
        UsageDetails? usage = response.Usage;
        if (usage is not null)
        {
            info.Usage = new TokenUsage(
                (int)(usage.InputTokenCount ?? 0),
                (int)(usage.OutputTokenCount ?? 0),
                (int)(usage.TotalTokenCount ?? 0));
        }
        return info;
    }

    private static CompletionFinishReason? MapFinishReason(ChatFinishReason? reason)
    {
        if (reason is null)
        {
            return null;
        }
        switch (reason.Value.Value?.ToLowerInvariant())
        {
            case "stop":
                return CompletionFinishReason.Stop;
            case "length":
                return CompletionFinishReason.Length;
            case "content_filter":
                return CompletionFinishReason.ContentFilter;
            case "tool_calls":
                return CompletionFinishReason.ToolCalls;
            default:
                return CompletionFinishReason.Other;
        }
    }

    private List<ChatMessage> ToHistory(Prompt prompt)
    {
        List<ChatMessage> history = [];
        history.Append(prompt);
        return history;
    }

    private ChatOptions? ToRequestSettings(TranslationSettings? settings)
    {
        if (settings is null)
        {
            return null;
        }

        var requestSettings = new ChatOptions();
        if (settings.Temperature >= 0)
        {
            requestSettings.Temperature = (float)settings.Temperature;
        }
        if (settings.MaxTokens > 0)
        {
            requestSettings.MaxOutputTokens = settings.MaxTokens;
        }
        return requestSettings;
    }
}

internal static class ModelEx
{
    public static ChatRole GetRole(this IPromptSection section)
    {
        string? source = section.Source;
        if (string.IsNullOrEmpty(source))
        {
            return ChatRole.User;
        }

        if (ChatRole.User.IsRole(source))
        {
            return ChatRole.User;
        }
        if (ChatRole.Assistant.IsRole(source))
        {
            return ChatRole.Assistant;
        }
        if (ChatRole.System.IsRole(source))
        {
            return ChatRole.System;
        }
        return new ChatRole(source);
    }

    public static void Append(this List<ChatMessage> history, IEnumerable<IPromptSection> sections)
    {
        ArgumentVerify.ThrowIfNull(sections, nameof(sections));

        foreach (var section in sections)
        {
            history.Append(section);
        }
    }

    public static void Append(this List<ChatMessage> history, IPromptSection message)
    {
        if (message is IMultimodalPromptSection multimodal && HasImages(multimodal))
        {
            history.Add(new ChatMessage(multimodal.GetRole(), ToContents(multimodal)));
            return;
        }
        history.Add(new ChatMessage(role: message.GetRole(), content: message.GetText()));
    }

    internal static bool HasImages(IMultimodalPromptSection section)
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

    internal static IList<AIContent> ToContents(IMultimodalPromptSection section)
    {
        IReadOnlyList<PromptContentPart> parts = section.ContentParts;
        List<AIContent> contents = new List<AIContent>(parts.Count);
        for (int i = 0; i < parts.Count; ++i)
        {
            PromptContentPart part = parts[i];
            if (part.IsImage)
            {
                contents.Add(ToContent(part.Image!));
            }
            else if (!string.IsNullOrEmpty(part.Text))
            {
                contents.Add(new TextContent(part.Text));
            }
        }
        return contents;
    }

    internal static AIContent ToContent(PromptImage image)
    {
        // A data uri (data:{mediaType};base64,{data}) carries its own media type and bytes.
        if (image.IsDataUri)
        {
            return new DataContent(image.Url);
        }
        return new UriContent(image.Url, PromptImage.GetMediaType(image.Url));
    }

    internal static bool IsRole(this ChatRole role, string label)
    {
        return role.Value.Equals(label, StringComparison.OrdinalIgnoreCase);
    }
}
