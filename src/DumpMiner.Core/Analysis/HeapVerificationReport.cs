// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The managed heap checked for corruption, as <c>dumpminer verify-heap --json</c> writes it and SOS's <c>verifyheap</c>
/// checks it: every object, free space included, for a readable method table, a size that fits its segment, a valid
/// header and references to valid objects; and the sync block table against the headers of the objects it names.
/// </summary>
public sealed record HeapVerificationReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the heap was checked and every runtime in the dump was opened; partial when it was checked but
    /// another runtime could not be opened; failed when it was not checked, with <see cref="ReasonCode"/> saying why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>
    /// Why the heap was not checked: <c>no-runtime</c>, or <c>heap-not-in-dump</c> when the dump lacks the objects or
    /// was written during a garbage collection, when a walk of the heap can miss objects (the runtime's
    /// <c>managedHeapCoverage</c> and <c>managedHeapWalkable</c> tell the two apart); null when it was.
    /// </summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>Number of objects checked, free space between objects included, as SOS counts them in <c>objects verified</c>.</summary>
    public required long Objects { get; init; }

    /// <summary>Number of segments or regions walked.</summary>
    public required int Segments { get; init; }

    /// <summary>Number of entries of the sync block table checked: those that are not free.</summary>
    public required int SyncBlocks { get; init; }

    /// <summary>
    /// What the sync block table was read through, which the headers were checked against; null when the heap was not
    /// checked.
    /// </summary>
    public required SyncBlockSource? SyncBlockSource { get; init; }

    /// <summary>
    /// The corruptions found, in heap order and then by sync block index; null when the heap was not checked. A total
    /// of 0 is SOS's <c>No heap corruption detected.</c>
    /// </summary>
    public required HeapCorruptions? Corruptions { get; init; }

    /// <summary>Checks the heap of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="options">Which corruptions to list.</param>
    /// <param name="cancellationToken">Stops the check.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    public static HeapVerificationReport Read(DumpSession session, HeapVerificationOptions options, CancellationToken cancellationToken = default) =>
        HeapVerification.Take(session, SyncBlockTable.Read(session), cancellationToken).Report(options);
}

/// <summary>Corruptions found on the heap.</summary>
/// <param name="Total">Number of corruptions found; SOS's <c>errors</c>.</param>
/// <param name="Skip">Number of corruptions before <see cref="Items"/>; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether corruptions follow <see cref="Items"/>.</param>
/// <param name="Items">The corruptions.</param>
public sealed record HeapCorruptions(int Total, int Skip, bool Truncated, IReadOnlyList<HeapCorruption> Items);

/// <summary>One corruption: an object, or an entry of the sync block table, that is not as the runtime leaves it.</summary>
public sealed record HeapCorruption
{
    /// <summary>What is wrong.</summary>
    public required HeapCorruptionKind Kind { get; init; }

    /// <summary>The object's address.</summary>
    public required string Address { get; init; }

    /// <summary>The object's type; null when its method table cannot be read.</summary>
    public required string? Type { get; init; }

    /// <summary>
    /// Offset from the object's address of what is wrong, as SOS prints it after <c>at offset</c>: a field or element,
    /// -4 for the header, which is the 32 bits in front of the object, or 0 when the object as a whole is wrong.
    /// </summary>
    public required int Offset { get; init; }

    /// <summary>
    /// What is at <see cref="Offset"/>: the reference for a field or element, the 32-bit header for the header, the
    /// method table for the object as a whole; null when the dump lacks it.
    /// </summary>
    public required string? Value { get; init; }

    /// <summary>The part of the heap the object is in; null when no segment holds it or the segment does not say.</summary>
    public required ObjectGeneration? Generation { get; init; }

    /// <summary>
    /// Where the runtime keeps its description of the segment or region that holds the object, which names it as
    /// <c>segments</c> and SOS's <c>verifyheap</c> show it; null when none does.
    /// </summary>
    public required string? Segment { get; init; }

    /// <summary>The sync block index the object's header holds; null when the corruption is not about sync blocks or it holds none.</summary>
    public required int? HeaderIndex { get; init; }

    /// <summary>The index of the sync block table's entry for the object; null when the corruption is not about sync blocks or there is none.</summary>
    public required int? TableIndex { get; init; }
}

/// <summary>What is wrong with an object. New kinds may be added; treat an unknown kind as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<HeapCorruptionKind>))]
public enum HeapCorruptionKind
{
    /// <summary>A value this version does not know, read from a document of a later version or reported by a later ClrMD.</summary>
    Unknown = -1,

    /// <summary>No segment holds the object; SOS: "Tried to validate … but its address was not on any segment".</summary>
    ObjectNotOnTheHeap,

    /// <summary>The object's address is not pointer aligned.</summary>
    ObjectNotPointerAligned,

    /// <summary>The object's size runs past the end of its segment.</summary>
    ObjectTooLarge,

    /// <summary>The object's method table is no type's.</summary>
    InvalidMethodTable,

    /// <summary>The header holds a monitor without a sync block whose owner is no thread.</summary>
    InvalidThinLock,

    /// <summary>
    /// The header and the sync block table disagree: the table's entry for the object has another index than the header
    /// holds, or none (SOS: "had a SyncBlock index of … but the runtime has no matching SyncBlock"), or the header holds
    /// no index (SOS: "should have a SyncBlock index of … but instead had an index of …" or "… had no SyncBlock").
    /// </summary>
    SyncBlockMismatch,

    /// <summary>The header is marked as holding a sync block index, but the index is 0.</summary>
    SyncBlockZero,

    /// <summary>A field or element holds a reference that is not pointer aligned.</summary>
    ObjectReferenceNotPointerAligned,

    /// <summary>A field or element holds a reference to no valid object; SOS: "has a bad member".</summary>
    InvalidObjectReference,

    /// <summary>A field or element holds a reference to free space.</summary>
    FreeObjectReference,

    /// <summary>The dump lacks the object's method table.</summary>
    CouldNotReadMethodTable,

    /// <summary>The dump lacks the card table entry that covers the object.</summary>
    CouldNotReadCardTable,

    /// <summary>The dump lacks the object's memory.</summary>
    CouldNotReadObject,

    /// <summary>The dump lacks the description of where the object's references are.</summary>
    CouldNotReadGCDesc,
}

/// <summary>Which corruptions a <see cref="HeapVerificationReport"/> lists.</summary>
public sealed record HeapVerificationOptions
{
    /// <summary>Default <see cref="Top"/>.</summary>
    public const int DefaultTop = 100;

    /// <summary>Number of corruptions to leave out first.</summary>
    public int Skip { get; init; }

    /// <summary>Most corruptions listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    internal static void Validate(HeapVerificationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
    }
}

/// <summary>The result of one check of a dump's heap, which an engine keeps while its dump is open.</summary>
public sealed class HeapVerification
{
    // The header is the 32 bits just before the object, which ClrMD reports at this offset.
    private const int HeaderOffset = -sizeof(uint);

    private readonly HeapCorruption[] _corruptions;

    private HeapVerification(DumpSummary dump, OutcomeReason? reason, long objects, int segments, int syncBlocks, SyncBlockSource? source, HeapCorruption[] corruptions)
    {
        Dump = dump;
        Reason = reason;
        Objects = objects;
        Segments = segments;
        SyncBlocks = syncBlocks;
        Source = source;
        _corruptions = corruptions;
    }

    private DumpSummary Dump { get; }

    private OutcomeReason? Reason { get; }

    private long Objects { get; }

    private int Segments { get; }

    private int SyncBlocks { get; }

    private SyncBlockSource? Source { get; }

    /// <summary>Checks the heap of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="table">Its sync block table, which the headers are checked against.</param>
    /// <param name="cancellationToken">Stops the check.</param>
    public static HeapVerification Take(DumpSession session, SyncBlockTable table, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(table);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return new(dump, shortfall, 0, 0, 0, null, []);
        }

        ClrRuntime runtime = session.Runtime!;
        ClrHeap heap = runtime.Heap;
        long objects = 0;
        IEnumerable<ClrObject> Walk()
        {
            foreach (ClrSegment segment in heap.Segments)
            {
                foreach (ClrObject obj in segment.EnumerateObjects(carefully: true))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    objects++;
                    yield return obj;
                }
            }
        }

        List<HeapCorruption> found = [];
        foreach (ObjectCorruption corruption in heap.VerifyHeap(Walk()))
        {
            if (Corrected(corruption, table) is { } kept)
            {
                found.Add(Describe(runtime, kept.Corruption, kept.TableIndex));
            }
        }

        // The table's side: ClrMD checks a header against the table only when it can read the table, which it cannot on
        // Linux .NET 11 dumps, so each entry's object must also hold the entry's index; an object already reported is not
        // reported twice.
        HashSet<string> reported = [.. found.Where(static c => c.Kind is HeapCorruptionKind.SyncBlockMismatch or HeapCorruptionKind.SyncBlockZero).Select(static c => c.Address)];
        int syncBlocks = 0;
        ThinLockLayout layout = ObjectHeaders.ThinLockLayoutOf(runtime.ClrInfo);
        foreach ((int index, ulong address) in table.ObjectAt.OrderBy(static e => e.Key))
        {
            cancellationToken.ThrowIfCancellationRequested();
            syncBlocks++;
            if (!runtime.DataTarget.DataReader.Read(address - sizeof(uint), out uint header) || reported.Contains(Hex.Address(address)))
            {
                continue;
            }

            (HeaderContent content, uint payload) = ObjectHeaders.Decode(header, layout);
            if (content != HeaderContent.SyncBlock || payload != index)
            {
                HeapCorruptionKind kind = content == HeaderContent.SyncBlock && payload == 0 ? HeapCorruptionKind.SyncBlockZero : HeapCorruptionKind.SyncBlockMismatch;
                found.Add(Describe(runtime, heap.GetObject(address), kind, HeaderOffset, content == HeaderContent.SyncBlock && payload != 0 ? (int)payload : null, index));
            }
        }

        return new(dump, null, objects, heap.Segments.Length, syncBlocks, table.Source, [.. found]);
    }

    /// <summary>The report of this check with <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    public HeapVerificationReport Report(HeapVerificationOptions options)
    {
        HeapVerificationOptions.Validate(options);
        int skip = Math.Min(options.Skip, _corruptions.Length);
        int count = options.Top == 0 ? _corruptions.Length - skip : Math.Min(options.Top, _corruptions.Length - skip);
        return new HeapVerificationReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = Dump,
            Status = RetainedAnalysis.StatusOf(Dump, measured: Reason is null),
            ReasonCode = Reason,
            Objects = Objects,
            Segments = Segments,
            SyncBlocks = SyncBlocks,
            SyncBlockSource = Source,
            Corruptions = Reason is null ? new HeapCorruptions(_corruptions.Length, skip, skip + count < _corruptions.Length, _corruptions[skip..(skip + count)]) : null,
        };
    }

    /// <summary>
    /// A corruption ClrMD reports, kept unless it is about sync blocks and the table that was read from the runtime's
    /// own data, through its data access library or its data descriptor, says otherwise, or a damaged dump lost the entry: on
    /// .NET 11 dumps from Linux and macOS ClrMD reads no sync block, and in a damaged dump none behind a lost one, so every
    /// header that holds an index looks wrong to it.
    /// </summary>
    private static (ObjectCorruption Corruption, int? TableIndex)? Corrected(ObjectCorruption corruption, SyncBlockTable table)
    {
        if (corruption.Kind is not (ObjectCorruptionKind.SyncBlockMismatch or ObjectCorruptionKind.SyncBlockZero) ||
            table.Source is not (Analysis.SyncBlockSource.DataAccessLibrary or Analysis.SyncBlockSource.DataDescriptor))
        {
            return (corruption, corruption.ClrSyncBlockIndex > 0 ? corruption.ClrSyncBlockIndex : null);
        }

        int? tableIndex = table.IndexOf.TryGetValue(corruption.Object.Address, out int index) ? index : null;
        int? headerIndex = corruption.SyncBlockIndex > 0 ? corruption.SyncBlockIndex : null;
        return headerIndex == tableIndex || (headerIndex is { } lost && table.Lacks(lost)) ? null : (corruption, tableIndex);
    }

    private static HeapCorruption Describe(ClrRuntime runtime, ObjectCorruption corruption, int? tableIndex)
    {
        HeapCorruptionKind kind = corruption.Kind switch
        {
            ObjectCorruptionKind.ObjectNotOnTheHeap => HeapCorruptionKind.ObjectNotOnTheHeap,
            ObjectCorruptionKind.ObjectNotPointerAligned => HeapCorruptionKind.ObjectNotPointerAligned,
            ObjectCorruptionKind.ObjectTooLarge => HeapCorruptionKind.ObjectTooLarge,
            ObjectCorruptionKind.InvalidMethodTable => HeapCorruptionKind.InvalidMethodTable,
            ObjectCorruptionKind.InvalidThinlock => HeapCorruptionKind.InvalidThinLock,
            ObjectCorruptionKind.SyncBlockMismatch => HeapCorruptionKind.SyncBlockMismatch,
            ObjectCorruptionKind.SyncBlockZero => HeapCorruptionKind.SyncBlockZero,
            ObjectCorruptionKind.ObjectReferenceNotPointerAligned => HeapCorruptionKind.ObjectReferenceNotPointerAligned,
            ObjectCorruptionKind.InvalidObjectReference => HeapCorruptionKind.InvalidObjectReference,
            ObjectCorruptionKind.FreeObjectReference => HeapCorruptionKind.FreeObjectReference,
            ObjectCorruptionKind.CouldNotReadMethodTable => HeapCorruptionKind.CouldNotReadMethodTable,
            ObjectCorruptionKind.CouldNotReadCardTable => HeapCorruptionKind.CouldNotReadCardTable,
            ObjectCorruptionKind.CouldNotReadObject => HeapCorruptionKind.CouldNotReadObject,
            ObjectCorruptionKind.CouldNotReadGCDesc => HeapCorruptionKind.CouldNotReadGCDesc,
            _ => HeapCorruptionKind.Unknown,
        };
        bool syncBlock = kind is HeapCorruptionKind.SyncBlockMismatch or HeapCorruptionKind.SyncBlockZero;
        return Describe(runtime, corruption.Object, kind, corruption.Offset, syncBlock && corruption.SyncBlockIndex > 0 ? corruption.SyncBlockIndex : null, syncBlock ? tableIndex : null);
    }

    private static HeapCorruption Describe(ClrRuntime runtime, ClrObject obj, HeapCorruptionKind kind, int offset, int? headerIndex, int? tableIndex)
    {
        ClrSegment? segment = runtime.Heap.GetSegmentByAddress(obj.Address);
        return new HeapCorruption
        {
            Kind = kind,
            Address = Hex.Address(obj.Address),
            Type = runtime.Heap.GetObjectType(obj.Address)?.DisplayName,
            Offset = offset,
            Value = offset == HeaderOffset
                ? runtime.DataTarget.DataReader.Read(obj.Address - sizeof(uint), out uint header) ? string.Create(CultureInfo.InvariantCulture, $"0x{header:x8}") : null
                : runtime.DataTarget.DataReader.ReadPointer(obj.Address + (ulong)offset, out ulong value) ? Hex.Address(value) : null,
            Generation = segment is null ? null : ObjectReader.Generation(segment, obj.Address),
            Segment = segment is null ? null : Hex.Address(segment.Address),
            HeaderIndex = headerIndex,
            TableIndex = tableIndex,
        };
    }
}
