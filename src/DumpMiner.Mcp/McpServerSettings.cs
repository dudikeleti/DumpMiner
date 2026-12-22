// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Engine;

namespace DumpMiner.Mcp;

/// <summary>
/// How the MCP server runs. The user sets these when starting the server; an agent cannot change them, so they are
/// where privacy and network choices belong.
/// </summary>
public sealed record McpServerSettings
{
    /// <summary>How to start an engine process for each open dump.</summary>
    public required EngineLaunch Engine { get; init; }

    /// <summary>Receives diagnostics, including the engines' standard error. Never standard output, which carries the protocol.</summary>
    public required Action<string> Log { get; init; }

    /// <summary>Whether results keep file paths. By default paths are reduced to file names or <c>&lt;path&gt;</c>.</summary>
    public bool IncludePaths { get; init; }

    /// <summary>Whether results include exception messages, which are text from the process's memory.</summary>
    public bool IncludeExceptionMessages { get; init; }

    /// <summary>
    /// Whether <c>get_object</c> includes the text of strings and the elements of arrays of numbers, characters and
    /// Booleans, which can hold passwords, keys and personal data.
    /// </summary>
    public bool IncludeObjectContents { get; init; }

    /// <summary>
    /// Full path of the folder the tools that write files write into, such as <c>extract_modules</c>, each call into a
    /// new folder inside it; null leaves those tools out, so that an agent cannot write files.
    /// </summary>
    public string? WriteFilesTo { get; init; }

    /// <summary>
    /// How to start a sandboxed rerun of a frame of a dump's exception, for <c>reproduce_exception</c>, which runs the
    /// program's code from the dump; null leaves that tool out, so that an agent cannot run code from a dump.
    /// </summary>
    public EngineLaunch? Rerun { get; init; }

    /// <summary>Whether DAC signatures are checked on Windows.</summary>
    public bool VerifyDacSignature { get; init; } = true;

    /// <summary>Symbol servers for DACs and missing module images; null for the default.</summary>
    public IReadOnlyList<Uri>? SymbolServers { get; init; }

    /// <summary>Directory for downloaded symbol files; null for the default.</summary>
    public string? SymbolCache { get; init; }

    /// <summary>Whether to use only this machine and the symbol cache.</summary>
    public bool Offline { get; init; }

    /// <summary>Full path of the folder with the program's files, for a dump opened without one of its own; null for none.</summary>
    public string? ProgramFolder { get; init; }

    /// <summary>Default of <see cref="MaxOpenDumps"/>.</summary>
    public const int DefaultMaxOpenDumps = 4;

    /// <summary>Most dumps open at once; opening another closes the one used least recently.</summary>
    public int MaxOpenDumps { get; init; } = DefaultMaxOpenDumps;

    /// <summary>Default of <see cref="CallTimeLimit"/>, in seconds.</summary>
    public const int DefaultCallTimeLimitSeconds = 1800;

    /// <summary>
    /// Longest a tool call may work on a dump. The DAC can loop on a damaged dump, so a call that runs longer is
    /// cancelled, and its engine ended if it does not stop; an analysis cancelled this way returns the rules that finished.
    /// </summary>
    public TimeSpan CallTimeLimit { get; init; } = TimeSpan.FromSeconds(DefaultCallTimeLimitSeconds);

    internal DumpRegistrySettings ToRegistrySettings() => new()
    {
        Engine = Engine,
        Log = Log,
        MaxOpenDumps = MaxOpenDumps,
        CallTimeLimit = CallTimeLimit,
        Owner = "server",
        UnknownHandleHint = "Call open_dump to get a handle; handles end when the dump is closed, when too many dumps are open, or when the server restarts.",
        TimeLimitHint = "The runtime's DAC can loop on a damaged dump. The user can change the limit with --call-time-limit when starting the server.",
    };

    internal OpenRequest OpenRequest(string path, string? programFolder = null) => new()
    {
        Path = path,
        VerifyDacSignature = VerifyDacSignature,
        SymbolServers = SymbolServers,
        SymbolCache = SymbolCache,
        Offline = Offline,
        ProgramFolder = programFolder ?? ProgramFolder,
    };
}
