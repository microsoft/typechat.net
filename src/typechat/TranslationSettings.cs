// Copyright (c) Microsoft. All rights reserved.

namespace Microsoft.TypeChat;

/// <summary>
/// Settings used by the language model during translation
/// </summary>
public class TranslationSettings
{
    /// <summary>
    /// Temperature to use. We recommend using 0
    /// </summary>
    public double Temperature { get; set; } = 0;

    /// <summary>
    /// Omit temperature from built-in REST Chat Completions and Responses requests.
    /// The default is false, so requests include the configured temperature (zero by default).
    /// </summary>
    public bool OmitTemperature { get; set; }

    /// <summary>
    /// Maximum number of tokens to emit. 
    /// </summary>
    public int MaxTokens { get; set; } = -1;
}
