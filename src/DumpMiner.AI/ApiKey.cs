// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.AI;

/// <summary>An API key, and how messages name it, so that a refusal says which key to replace and how.</summary>
public sealed record ApiKey
{
    /// <summary>The key. <see cref="ToString"/> returns <see cref="Source"/>, so a key that is logged stays hidden.</summary>
    public required string Value { get; init; }

    /// <summary>Where the key is, as a message names it, such as "the API key in OPENAI_API_KEY".</summary>
    public required string Source { get; init; }

    /// <summary>What to do when the provider refuses the key.</summary>
    public required string ReplaceHint { get; init; }

    /// <summary>The key in the environment variable <paramref name="variable"/>.</summary>
    public static ApiKey FromEnvironment(string variable, string value) => new()
    {
        Value = value,
        Source = $"the API key in {variable}",
        ReplaceHint = $"Check the key, set {variable} to a valid one, then start DumpMiner again.",
    };

    /// <inheritdoc/>
    public override string ToString() => Source;
}
