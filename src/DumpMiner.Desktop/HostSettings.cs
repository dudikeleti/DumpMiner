// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Engine;

namespace DumpMiner.Desktop;

/// <summary>How the desktop host runs, set by the shell when it starts the host.</summary>
public sealed record HostSettings
{
    /// <summary>How to start an engine process for each open dump.</summary>
    public required EngineLaunch Engine { get; init; }

    /// <summary>How to start a rerun process for <see cref="HostProtocol.Reproduce"/>: the command-line tool's <c>rerun</c> command; null where reruns are not offered.</summary>
    public EngineLaunch? Rerun { get; init; }

    /// <summary>Receives diagnostics, including the engines' standard error. Never standard output, which carries the protocol.</summary>
    public required Action<string> Log { get; init; }

    /// <summary>Whether DAC signatures are checked on Windows.</summary>
    public bool VerifyDacSignature { get; init; } = true;

    /// <summary>Symbol servers for DACs and missing module images; null for the default.</summary>
    public IReadOnlyList<Uri>? SymbolServers { get; init; }

    /// <summary>Directory for downloaded symbol files; null for the default.</summary>
    public string? SymbolCache { get; init; }

    /// <summary>Whether to use only this machine and the symbol cache.</summary>
    public bool Offline { get; init; }

    /// <summary>
    /// Reads the host's environment: the AI settings and API keys of <c>dumpminer explain</c>, which the page never
    /// sees.
    /// </summary>
    public Func<string, string?> Environment { get; init; } = System.Environment.GetEnvironmentVariable;

    /// <summary>
    /// The secret the app's shell gave the host when it started it; only <see cref="HostProtocol.ShellApiKey"/> messages
    /// that carry it count. Null when no shell started the host, so no message can set a key.
    /// </summary>
    public string? ShellToken { get; init; }

    /// <summary>
    /// The file in which the app's shell keeps what the host writes to standard error; null when no shell keeps one.
    /// Errors that a person should report name it.
    /// </summary>
    public string? LogFile { get; init; }

    /// <summary>Default of <see cref="MaxOpenDumps"/>.</summary>
    public const int DefaultMaxOpenDumps = 8;

    /// <summary>Most dumps open at once; opening another closes the one used least recently.</summary>
    public int MaxOpenDumps { get; init; } = DefaultMaxOpenDumps;

    /// <summary>Default of <see cref="CallTimeLimit"/>, in seconds: the command-line tool's default time limit.</summary>
    public const int DefaultCallTimeLimitSeconds = 1800;

    /// <summary>
    /// Longest a request may work on a dump. The DAC can loop on a damaged dump, so a request that runs longer is
    /// cancelled, and its engine ended if it does not stop; an analysis cut this way returns the rules that finished.
    /// </summary>
    public TimeSpan CallTimeLimit { get; init; } = TimeSpan.FromSeconds(DefaultCallTimeLimitSeconds);

    /// <summary>What to do about a handle that names no open dump.</summary>
    internal const string UnknownHandleHint = "Open the dump again: it was closed, or the app closed it to open another because too many were open.";

    internal DumpRegistrySettings ToRegistrySettings() => new()
    {
        Engine = Engine,
        Log = Log,
        MaxOpenDumps = MaxOpenDumps,
        CallTimeLimit = CallTimeLimit,
        Owner = "app",
        UnknownHandleHint = HostSettings.UnknownHandleHint,
        TimeLimitHint = "The runtime's DAC can loop on a damaged dump. The checks that finished before the limit still hold.",
    };
}
