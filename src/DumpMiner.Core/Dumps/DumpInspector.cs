// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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

    /// <summary>Gets the DAC locator; defaults to <see cref="DacLocator.CreateDefault"/>.</summary>
    public DacLocator? DacLocator { get; init; }
}

/// <summary>Summary of a dump file.</summary>
/// <param name="Path">Full path of the dump.</param>
/// <param name="OS">Operating system the dump was taken on.</param>
/// <param name="Architecture">Processor architecture of the dumped process.</param>
/// <param name="Runtimes">CLR instances found in the dump; empty for a process without .NET.</param>
public sealed record DumpSummary(string Path, DumpOS OS, string Architecture, IReadOnlyList<RuntimeSummary> Runtimes);

/// <summary>Summary of one CLR instance in a dump.</summary>
/// <param name="Kind">Kind of runtime.</param>
/// <param name="Version">Runtime version, or <see langword="null"/> when the dump does not reveal it.</param>
/// <param name="RuntimeModulePath">Path of the runtime library as recorded in the dump.</param>
/// <param name="Dac">The DAC used, or <see langword="null"/> when none could be loaded.</param>
/// <param name="DacNotes">How the DAC was searched for.</param>
/// <param name="Threads">Number of threads known to the runtime, or <see langword="null"/> when the runtime could not be opened.</param>
/// <param name="ManagedHeapBytes">Total size of the managed heap segments, or <see langword="null"/>.</param>
/// <param name="IsServerGC">Whether the process used server GC, or <see langword="null"/>.</param>
/// <param name="Error">Why the runtime could not be opened, or <see langword="null"/> on success.</param>
public sealed record RuntimeSummary(
    RuntimeKind Kind,
    string? Version,
    string RuntimeModulePath,
    DacCandidate? Dac,
    IReadOnlyList<string> DacNotes,
    int? Threads,
    ulong? ManagedHeapBytes,
    bool? IsServerGC,
    string? Error);

/// <summary>Opens dumps and reports what they contain.</summary>
public static class DumpInspector
{
    /// <summary>Reads the dump at <paramref name="dumpPath"/> and summarizes it.</summary>
    /// <exception cref="FileNotFoundException">The dump does not exist.</exception>
    /// <exception cref="InvalidDataException">The file is not a dump ClrMD can read, or it is damaged.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static DumpSummary Summarize(string dumpPath, DumpOpenOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var session = DumpSession.Open(dumpPath, options, cancellationToken);
        return session.Summary;
    }
}
