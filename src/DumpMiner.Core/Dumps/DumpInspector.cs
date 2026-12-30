// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Symbols;

namespace DumpMiner.Dumps;

/// <summary>Options for opening a dump.</summary>
public sealed record DumpOpenOptions
{
    /// <summary>Gets the DAC to use instead of searching for one. It is used even if it cannot be verified.</summary>
    public string? DacPath { get; init; }

    /// <summary>
    /// Gets a value indicating whether DAC signatures are checked on Windows. Some genuine .NET Framework DACs
    /// fail ClrMD's check, so this can be turned off for dumps from a trusted source.
    /// </summary>
    public bool VerifyDacSignature { get; init; } = true;

    /// <summary>Gets the symbol servers, cache and offline mode used for DACs and for module images missing from the dump.</summary>
    public SymbolStoreOptions Symbols { get; init; } = new();

    /// <summary>
    /// Gets the folder with the dumped program's files, such as its publish folder, searched with its subfolders for what
    /// the dump lacks: a dump leaves code to the files, which a machine that did not write the dump does not have. Only
    /// files of the builds the dump records are used, and they are read, never loaded.
    /// </summary>
    public string? ProgramFolder { get; init; }

    /// <summary>
    /// Gets the DAC locator; defaults to <see cref="DacLocator.CreateDefault"/> over a store built from <see cref="Symbols"/>.
    /// A custom locator brings its own store, so give it the same symbol options: <see cref="Symbols"/> still serves
    /// the module images the runtime reader fetches.
    /// </summary>
    public DacLocator? DacLocator { get; init; }
}

/// <summary>Summary of a dump file.</summary>
/// <param name="Path">Full path of the dump.</param>
/// <param name="OS">Operating system the dump was taken on.</param>
/// <param name="Architecture">Processor architecture of the dumped process.</param>
/// <param name="Runtimes">CLR instances found in the dump; empty for a process without .NET.</param>
public sealed record DumpSummary(string Path, DumpOS OS, string Architecture, IReadOnlyList<RuntimeSummary> Runtimes)
{
    /// <summary>
    /// What was fetched or refused for module images the dump lacks, which the runtime reader looks up in the symbol
    /// cache and on symbol servers while the dump is opened.
    /// </summary>
    public IReadOnlyList<string> SymbolNotes { get; init; } = [];

    /// <summary>
    /// When the dump was written, in UTC, as a Windows minidump's header records it; null for Linux and macOS dumps,
    /// whose formats record no time. The dump file's modified time is not used, because a copied dump has the copy's.
    /// </summary>
    public DateTimeOffset? CapturedAt { get; init; }

    /// <summary>
    /// The app the process runs, by its file name without .dll or .exe, such as Shop.Api, also when the process is the
    /// dotnet host: the program the runtime was started with, as the managed heap records it, or, in a dump without the
    /// heap, the one .NET assembly in the process with a managed entry point. Null when the dump holds neither (a
    /// Windows dump written without the heap), when no assembly has a managed entry point (a native program that hosts
    /// .NET), or when assemblies of different names do.
    /// </summary>
    public string? EntryAssembly { get; init; }

    /// <summary>Whether the code of the program's assemblies can be read, and which of their files are missing; null when no runtime was opened.</summary>
    public ProgramFiles? ProgramFiles { get; init; }
}

/// <summary>Summary of one CLR instance in a dump.</summary>
/// <param name="Kind">Kind of runtime.</param>
/// <param name="Version">
/// The product version the release is known by, such as <c>10.0.15</c>, or <see langword="null"/> when DumpMiner cannot
/// tell it: for .NET it is read from the shared framework folder the runtime was loaded from, so it is unknown for a
/// self-contained app; it is always unknown for .NET Framework, whose product version does not follow from its files.
/// </param>
/// <param name="FileVersion">
/// The runtime library's file version, such as <c>10.0.1526.53008</c> or <c>4.8.9363.0</c>, or <see langword="null"/>
/// when the dump does not reveal it.
/// </param>
/// <param name="RuntimeModulePath">Path of the runtime library as recorded in the dump.</param>
/// <param name="Dac">The DAC used, or <see langword="null"/> when none could be loaded.</param>
/// <param name="DacNotes">How the DAC was searched for.</param>
/// <param name="Threads">
/// Number of live .NET threads, or <see langword="null"/> when the runtime could not be opened. Threads that have ended
/// or not started yet, which the runtime still lists, are not counted.
/// </param>
/// <param name="ManagedHeapBytes">Total size of the managed heap segments, or <see langword="null"/>.</param>
/// <param name="ManagedHeapCoverage">
/// Share of the heap's object bytes that the dump holds, from 0 to 1, or <see langword="null"/> when the runtime could
/// not be opened. It is 1 only when the dump holds them all; below that, a heap walk misses objects or contents.
/// </param>
/// <param name="ManagedHeapWalkable">
/// Whether a heap walk sees every object and every reference, or <see langword="null"/> when the runtime could not be
/// opened. It is true when the heap was not in the middle of a garbage collection and no reference is in the bytes the
/// dump lacks: each missing range is inside the contents of an object that holds no references, such as the
/// never-written part of a large byte array, or is memory the process never touched at the end of an object, such as
/// the unused end of a collection's array. macOS dumps leave such memory out, and it reads as zeros. A dump written
/// during a garbage collection is not walkable even at a coverage of 1.
/// </param>
/// <param name="IsServerGC">Whether the process used server GC, or <see langword="null"/>.</param>
/// <param name="Error">Why the runtime could not be opened, or <see langword="null"/> on success.</param>
/// <param name="ErrorCode">The kind of error, for programs; <see langword="null"/> on success.</param>
public sealed record RuntimeSummary(
    RuntimeKind Kind,
    string? Version,
    string? FileVersion,
    string RuntimeModulePath,
    DacCandidate? Dac,
    IReadOnlyList<string> DacNotes,
    int? Threads,
    ulong? ManagedHeapBytes,
    double? ManagedHeapCoverage,
    bool? ManagedHeapWalkable,
    bool? IsServerGC,
    string? Error,
    RuntimeOpenError? ErrorCode);

/// <summary>Opens dumps and reports what they contain.</summary>
public static class DumpInspector
{
    /// <summary>Reads the dump at <paramref name="dumpPath"/> and summarizes it.</summary>
    /// <exception cref="FileNotFoundException">The dump does not exist.</exception>
    /// <exception cref="InvalidDataException">The file is not a dump ClrMD can read, or it is damaged.</exception>
    /// <exception cref="ArgumentException"><see cref="DumpOpenOptions.Symbols"/> names a symbol server that cannot be used.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static DumpSummary Summarize(string dumpPath, DumpOpenOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var session = DumpSession.Open(dumpPath, options, cancellationToken);
        return session.Summary;
    }
}
