// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Engine;

/// <summary>How a <see cref="DumpRegistry"/> runs the engines of the dumps it opens.</summary>
public sealed record DumpRegistrySettings
{
    /// <summary>How to start an engine process for each open dump.</summary>
    public required EngineLaunch Engine { get; init; }

    /// <summary>Receives diagnostics, including the engines' standard error.</summary>
    public required Action<string> Log { get; init; }

    /// <summary>Most dumps open at once; opening another closes the one used least recently.</summary>
    public required int MaxOpenDumps { get; init; }

    /// <summary>
    /// Longest a request may work on a dump. The DAC can loop on a damaged dump, so a request that runs longer is
    /// cancelled, and its engine ended if it does not stop.
    /// </summary>
    public required TimeSpan CallTimeLimit { get; init; }

    /// <summary>What runs the registry, as error messages name it: "server" in "The server is stopping."</summary>
    public required string Owner { get; init; }

    /// <summary>The hint of the error for a handle that is not open: how to get one.</summary>
    public required string UnknownHandleHint { get; init; }

    /// <summary>The hint of the error for a request cut at <see cref="CallTimeLimit"/>: how to change the limit.</summary>
    public required string TimeLimitHint { get; init; }
}
