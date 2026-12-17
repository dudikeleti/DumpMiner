// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Serialization;

namespace DumpMiner.Memory;

/// <summary>
/// Where the dumped process's memory goes, as <c>dumpminer memory --json</c> writes it: the committed memory the dump
/// describes, split into categories that each count a byte once and add up to the total.
/// Published as a JSON Schema (<c>schemas/{version}/memory-report.schema.json</c>); see <c>docs/memory.md</c>.
/// </summary>
public sealed record MemoryReport
{
    /// <summary>Schema version this library writes; the memory report shares the analysis report's.</summary>
    public const string CurrentSchemaVersion = AnalysisReport.CurrentSchemaVersion;

    /// <summary>Version of the format, "MAJOR.MINOR". Before 1.0 a minor version may make breaking changes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// <c>complete</c> when every category could be measured; <c>partial</c> when the dump lacks something, which
    /// <see cref="ReasonCode"/> names. A partial report has no total and leaves unknown categories null, so it never
    /// shows a composition that silently omits memory. Never <c>failed</c>: a dump that cannot be read gives an
    /// error report instead.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>
    /// What the dump lacks, or null when the report is complete: <c>memory-map-not-in-dump</c> (no description of the
    /// address space), <c>memory-not-in-dump</c> (the private memory was left out) or <c>no-runtime</c>.
    /// </summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>What is missing and how to capture a dump that has it, or null when the report is complete.</summary>
    public required string? Note { get; init; }

    /// <summary>Which part of the dump describes the address space.</summary>
    public required MemoryMapKind Source { get; init; }

    /// <summary>Totals over the memory the dump describes.</summary>
    public required MemoryTotals Totals { get; init; }

    /// <summary>The process's own memory counters as recorded in the dump, or null when the dump has none (only Windows dumps do).</summary>
    public required ProcessMemoryCounters? ProcessCounters { get; init; }

    /// <summary>
    /// The committed memory by category, largest first. The top-level categories add up to
    /// <see cref="MemoryTotals.CommittedBytes"/>, and every category's children add up to it, when the report is complete.
    /// </summary>
    public required IReadOnlyList<MemoryCategoryNode> Categories { get; init; }

    /// <summary>
    /// The native memory that nothing accounts for as a share of the process's private memory, as DM0200 measures both
    /// and its finding gives it; null when the report is partial. It differs from the share <c>native-unclaimed</c>
    /// takes of <see cref="MemoryTotals.CommittedBytes"/>.
    /// </summary>
    public required NativeShare? NativeShare { get; init; }

    /// <summary>How long the measurement took. Not deterministic: ignore it when comparing reports.</summary>
    public required MemoryTiming Timing { get; init; }
}

/// <summary>Totals over the memory a dump describes.</summary>
public sealed record MemoryTotals
{
    /// <summary>
    /// Committed memory: every byte the process could read, private or mapped from a file, that the dump describes.
    /// Null when the dump does not describe all of it. On Linux and macOS a writable private mapping counts in full,
    /// even where pages were never written; a macOS core leaves out the regions the process never wrote a page of,
    /// and counts the dyld shared cache only where it holds a page of it.
    /// </summary>
    public required ulong? CommittedBytes { get; init; }

    /// <summary>The part of <see cref="CommittedBytes"/> that belongs to this process alone, not to a mapped image or file; null with it.</summary>
    public required ulong? PrivateBytes { get; init; }

    /// <summary>Address space reserved but not committed, or null when the dump does not record reservations (only Windows dumps do).</summary>
    public required ulong? ReservedBytes { get; init; }

    /// <summary>
    /// Memory resident in RAM (the working set), or null when the dump does not record it. No dump format records
    /// which pages were resident, so resident memory has no categories.
    /// </summary>
    public required ulong? ResidentBytes { get; init; }
}

/// <summary>The native memory that nothing accounts for as a share of the process's private memory, as DM0200 measures it.</summary>
public sealed record NativeShare
{
    /// <summary>
    /// The native memory counted: on Windows the bytes of <c>native-unclaimed</c>, which the system charges whether or
    /// not they were written; on Linux and macOS its <c>writtenBytes</c>, because those systems back a page with memory
    /// only once it is written.
    /// </summary>
    public required ulong NativeBytes { get; init; }

    /// <summary>
    /// The private memory it is a share of: <see cref="MemoryTotals.PrivateBytes"/>, less on Linux and macOS the pages
    /// of <c>native-unclaimed</c> that hold no data or that the dump lacks.
    /// </summary>
    public required ulong PrivateBytes { get; init; }

    /// <summary><see cref="NativeBytes"/> as a whole percent of <see cref="PrivateBytes"/>, rounded down.</summary>
    public required int Percent { get; init; }
}

/// <summary>The process's memory counters as the operating system reported them when the dump was written.</summary>
/// <param name="PrivateBytes">Committed private memory (Windows PrivateUsage), or null.</param>
/// <param name="WorkingSetBytes">Resident memory, or null.</param>
/// <param name="VirtualBytes">Reserved and committed address space, or null.</param>
public sealed record ProcessMemoryCounters(ulong? PrivateBytes, ulong? WorkingSetBytes, ulong? VirtualBytes);

/// <summary>A category of committed memory and how it divides.</summary>
public sealed record MemoryCategoryNode
{
    /// <summary>The category.</summary>
    public required MemoryCategory Category { get; init; }

    /// <summary>Committed bytes in the category, or null when this dump cannot tell.</summary>
    public required ulong? Bytes { get; init; }

    /// <summary>
    /// How many items the category counts, or null when it counts none: threads for <c>stacks</c>, modules for
    /// <c>managed-images</c> and <c>native-images</c>.
    /// </summary>
    public required int? Count { get; init; }

    /// <summary>
    /// For the managed heap and its object spaces: bytes of free space between objects (fragmentation), included in
    /// <see cref="Bytes"/>. Null for other categories, and when the heap was not walked: the dump lacks the heap, or
    /// the caller skipped the walk.
    /// </summary>
    public required ulong? FreeBytes { get; init; }

    /// <summary>
    /// For <c>native-unclaimed</c>: bytes in pages that hold data (a non-zero byte), included in <see cref="Bytes"/>.
    /// Linux and macOS back a page with memory only once the process writes it, so there this is the part that costs
    /// memory; a page the process wrote only zeros to counts as unwritten. Pages the dump lacks are not counted, so
    /// with <see cref="MissingBytes"/> above zero it is a lower bound. Null for other categories, and when the
    /// category's bytes are unknown.
    /// </summary>
    public required ulong? WrittenBytes { get; init; }

    /// <summary>
    /// For <c>native-unclaimed</c>: bytes in pages the dump lacks, included in <see cref="Bytes"/>; whether they hold
    /// data is unknown. A dump can leave out committed pages, such as those the process cannot read or, in a dump of
    /// only the read-write memory, read-only ones. Null for other categories, and when the category's bytes are unknown.
    /// </summary>
    public required ulong? MissingBytes { get; init; }

    /// <summary>The parts of the category, largest first; their bytes add up to this category's when known. Empty when it has no parts.</summary>
    public required IReadOnlyList<MemoryCategoryNode> Children { get; init; }
}

/// <summary>How long a memory measurement took.</summary>
public sealed record MemoryTiming
{
    /// <summary>Total milliseconds.</summary>
    public required long TotalMs { get; init; }

    /// <summary>Milliseconds spent walking the managed heap for free space; 0 when it was not walked.</summary>
    public required long HeapWalkMs { get; init; }
}

/// <summary>What describes the dumped process's address space. New values may be added in minor versions.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MemoryMapKind>))]
public enum MemoryMapKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>A Windows minidump's memory information list: every region, committed or reserved, with its type.</summary>
    MinidumpMemoryInfo,

    /// <summary>A Windows minidump without the memory information list: only the memory it saved, which is not the address space.</summary>
    MinidumpSavedMemory,

    /// <summary>An ELF core's loaded segments and mapped files.</summary>
    ElfCore,

    /// <summary>A Mach-O core's segments and the loaded images.</summary>
    MachOCore,

    /// <summary>No description could be read from the dump file.</summary>
    None,
}

/// <summary>A category of committed memory. New values may be added in minor versions.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MemoryCategory>))]
public enum MemoryCategory
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Memory of the .NET garbage collector: the object heaps and the GC's own structures.</summary>
    ManagedHeap,

    /// <summary>Generation 0 objects and free space between them.</summary>
    Gen0,

    /// <summary>Generation 1 objects and free space between them.</summary>
    Gen1,

    /// <summary>Generation 2 objects and free space between them.</summary>
    Gen2,

    /// <summary>The large object heap (objects of 85,000 bytes and more).</summary>
    LargeObjectHeap,

    /// <summary>The pinned object heap.</summary>
    PinnedObjectHeap,

    /// <summary>Objects the runtime allocated outside the GC heap and never frees, such as string literals.</summary>
    FrozenObjects,

    /// <summary>Memory the GC committed for its segments or regions past their last object, ready for new allocations.</summary>
    CommittedUnused,

    /// <summary>Regions the GC keeps committed but holds no objects in.</summary>
    FreeRegions,

    /// <summary>The GC's own structures, such as the card table and the mark array.</summary>
    Bookkeeping,

    /// <summary>The GC handle table.</summary>
    Handles,

    /// <summary>Native memory the .NET runtime itself accounts for: loader heaps, JIT-compiled code and stubs.</summary>
    Runtime,

    /// <summary>Loader heaps: type and method data.</summary>
    LoaderHeaps,

    /// <summary>JIT-compiled code.</summary>
    Code,

    /// <summary>Stubs, precodes and other generated helper code.</summary>
    Stubs,

    /// <summary>Runtime heaps of a kind the runtime does not name.</summary>
    OtherRuntimeHeaps,

    /// <summary>Thread stacks.</summary>
    Stacks,

    /// <summary>Mapped executable images.</summary>
    Images,

    /// <summary>Images of .NET assemblies the runtime loaded.</summary>
    ManagedImages,

    /// <summary>Images of native modules: the runtime, the operating system and native libraries.</summary>
    NativeImages,

    /// <summary>Mapped files and shared memory sections that are not executable images.</summary>
    MappedFiles,

    /// <summary>
    /// Private memory that nothing in the dump accounts for: native allocators (malloc, HeapAlloc,
    /// NativeMemory.Alloc), the runtime's own native allocations, and native libraries.
    /// </summary>
    NativeUnclaimed,
}
