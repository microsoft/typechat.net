// Copyright (c) Microsoft. All rights reserved.

namespace Microsoft.TypeChat.Schema;

/// <summary>
/// Settings that impact how schema is exported to support Json polymorphism
/// See <a href="https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/polymorphism">Json Polymorphism</a> for more information
/// </summary>
public class JsonPolymorphismSettings
{
    /// <summary>
    /// Emit discriminated unions for bases with System.Text.Json subtype registrations.
    /// Unregistered subclasses use the legacy "$type" convention.
    /// </summary>
    public bool IncludeDiscriminator { get; set; } = true;

    /// <summary>
    /// Include a comment reminding the model to emit the discriminator first
    /// </summary>
    public bool IncludeComment { get; set; } = true;

    /// <summary>
    /// Customize the legacy discriminator literal for an unregistered subclass.
    /// Registered variants use the name and value from their declared JSON contract.
    /// </summary>
    public Func<Type, string> DiscriminatorGenerator { get; set; }
}
