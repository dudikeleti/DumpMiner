// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The GC handles of a dump's runtime, as <c>dumpminer handles --json</c> writes it: the references the runtime keeps to
/// heap objects outside any object, such as the strong handles that keep statics alive, the pinned handles that stop
/// buffers from moving and the weak handles that let their objects go.
/// </summary>
public sealed record HandleReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the handles were read and every runtime in the dump was opened; partial when the handles were read
    /// but another runtime could not be opened, or a damaged dump lost some of them; failed when they were not read.
    /// <see cref="ReasonCode"/> says why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the handles were not read, or not all of them (<c>dump-damaged</c>); null when they were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>Number of handles of each kind the dump has, filters left out, most first; empty when they were not read.</summary>
    public required IReadOnlyList<HandleKindCount> Kinds { get; init; }

    /// <summary>The handles that pass the filters, in the runtime's order; null when they were not read.</summary>
    public required HandleList? Handles { get; init; }

    /// <summary>
    /// The handle table segments that hold the handles of <see cref="Handles"/>, in address order, with the type of each
    /// block as their headers store them; empty when the handles were not read or none was found in the table's memory.
    /// Null only in a document older than version 1.1, which lacks it.
    /// </summary>
    public IReadOnlyList<HandleTableSegment>? Segments { get; init; }

    /// <summary>Reads the GC handles of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="options">Which handles to list.</param>
    /// <param name="cancellationToken">Cancels reading the handles.</param>
    /// <exception cref="ArgumentException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static HandleReport Read(DumpSession session, HandleOptions options, CancellationToken cancellationToken = default) =>
        HandleTable.Take(session, cancellationToken).Report(options);
}

/// <summary>How many handles of one kind a dump has.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Count">Number of handles of the kind.</param>
public sealed record HandleKindCount(GCHandleKind Kind, int Count);

/// <summary>Handles, in the runtime's order.</summary>
/// <param name="Total">Number of handles that pass the filters.</param>
/// <param name="Skip">Number of handles before <see cref="Items"/>; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether handles follow <see cref="Items"/>.</param>
/// <param name="Items">The handles.</param>
public sealed record HandleList(int Total, int Skip, bool Truncated, IReadOnlyList<GCHandleEntry> Items);

/// <summary>A GC handle.</summary>
public sealed record GCHandleEntry
{
    /// <summary>Where the handle is: the address a <c>GCHandle</c> holds, which stays the same while the handle lives.</summary>
    public required string Address { get; init; }

    /// <summary>What the handle does to its object.</summary>
    public required GCHandleKind Kind { get; init; }

    /// <summary>The object the handle refers to; null when it refers to none, as a weak handle whose object was collected.</summary>
    public required ObjectRef? Target { get; init; }

    /// <summary>Size of <see cref="Target"/> in bytes, as SOS <c>gchandles</c> prints it; null when the handle refers to no object.</summary>
    public long? TargetSize { get; init; }

    /// <summary>
    /// For a dependent handle, the object it keeps alive for as long as <see cref="Target"/> is alive; null for other
    /// handles and when there is none.
    /// </summary>
    public required ObjectRef? Dependent { get; init; }

    /// <summary>
    /// For a reference-counted handle, which is strong while its count is above 0, the count; null for other handles.
    /// </summary>
    public required long? ReferenceCount { get; init; }

    /// <summary>
    /// Where the handle lies in the runtime's handle table, read from the table's memory; null when the dump lacks that
    /// memory or it does not agree with what the runtime reports of the handle.
    /// Null also in a document older than version 1.1, which lacks it.
    /// </summary>
    public HandleSlot? Slot { get; init; }
}

/// <summary>Kinds of GC handle. New kinds may be added; treat an unknown kind as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<GCHandleKind>))]
public enum GCHandleKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Keeps its object alive (<c>GCHandleType.Normal</c>).</summary>
    Strong,

    /// <summary>Keeps its object alive and stops the garbage collector from moving it (<c>GCHandleType.Pinned</c>).</summary>
    Pinned,

    /// <summary>A pinned handle the runtime keeps for an overlapped I/O operation until the operation completes.</summary>
    AsyncPinned,

    /// <summary>Does not keep its object alive, and lets go of it before its finalizer runs (<c>GCHandleType.Weak</c>).</summary>
    WeakShort,

    /// <summary>
    /// Does not keep its object alive, and follows it through its finalizer (<c>GCHandleType.WeakTrackResurrection</c>).
    /// </summary>
    WeakLong,

    /// <summary>Keeps its dependent object alive for as long as its object is alive (<c>DependentHandle</c>, <c>ConditionalWeakTable</c>).</summary>
    Dependent,

    /// <summary>Strong while its reference count is above 0, weak otherwise; used for COM interop.</summary>
    RefCounted,

    /// <summary>A strong handle that also measures the size of the objects it keeps alive (.NET Framework).</summary>
    SizedRef,

    /// <summary>A weak handle to a Windows Runtime object.</summary>
    WeakWinRT,

    /// <summary>
    /// Does not keep its object alive, and keeps a pointer to it up to date: its data slot holds the address of a pointer
    /// to the object, or into it, which the garbage collector updates when it moves the object. The runtime makes one
    /// for each object its own data of a collectible type points to, such as the type's RuntimeType and the arrays that
    /// hold its statics (.NET 9 and later).
    /// </summary>
    WeakInteriorPointer,

    /// <summary>Tracks an object that an object of the Java heap references, for Java interop on Android (.NET 10 and later).</summary>
    CrossReference,
}

/// <summary>Which handles a <see cref="HandleReport"/> lists.</summary>
public sealed record HandleOptions
{
    /// <summary>Default <see cref="Top"/>.</summary>
    public const int DefaultTop = 50;

    /// <summary>Only handles of these kinds; every kind when empty.</summary>
    public IReadOnlyList<GCHandleKind> Kinds { get; init; } = [];

    /// <summary>Only handles whose object's type has this full name; every type when null.</summary>
    public string? Type { get; init; }

    /// <summary>Number of handles to leave out first.</summary>
    public int Skip { get; init; }

    /// <summary>Most handles listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    internal static void Validate(HandleOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Kinds);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
        if (options.Kinds.Contains(GCHandleKind.Unknown))
        {
            throw new ArgumentException("The kind of a handle to list must be a known kind.", nameof(options));
        }
    }
}

/// <summary>
/// The GC handles of a dump, read once, from which reports with different filters and pages are listed: an engine keeps
/// it while its dump is open.
/// </summary>
public sealed class HandleTable
{
    private readonly DumpSummary _dump;
    private readonly OutcomeReason? _reason;
    private readonly List<GCHandleEntry> _handles;
    private readonly HandleTableMemory? _table;

    private HandleTable(DumpSummary dump, OutcomeReason? reason, List<GCHandleEntry> handles, HandleTableMemory? table) =>
        (_dump, _reason, _handles, _table) = (dump, reason, handles, table);

    /// <summary>Reads the GC handles of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="cancellationToken">Cancels reading the handles.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static HandleTable Take(DumpSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };

        // A handle names its object by address only; without the heap the type of that address cannot be read.
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return new HandleTable(dump, shortfall, [], null);
        }

        List<GCHandleEntry> handles = [];
        HandleTableMemory table = new(session.Runtime!.DataTarget.DataReader);
        foreach (ClrHandle handle in session.Runtime.EnumerateHandles())
        {
            cancellationToken.ThrowIfCancellationRequested();
            GCHandleKind kind = KindOf(handle.HandleKind);
            ObjectRef? target = ClrMapping.Reference(handle.Object);
            handles.Add(new GCHandleEntry
            {
                Address = Hex.Address(handle.Address),
                Kind = kind,
                Target = target,
                TargetSize = target is null ? null : (long)handle.Object.Size,
                Dependent = kind == GCHandleKind.Dependent ? ClrMapping.Reference(handle.Dependent) : null,
                ReferenceCount = kind == GCHandleKind.RefCounted ? handle.ReferenceCount : null,
                Slot = table.Slot(handle.Address, handle.HandleKind, handle.Object.Address, handle.Dependent.Address),
            });
        }

        return new HandleTable(dump, DacProcess.LacksHandles(session.Runtime) ? OutcomeReason.DumpDamaged : null, handles, table);
    }

    /// <summary>The report of these handles with <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentException">A limit in <paramref name="options"/> is negative, or it names an unknown kind.</exception>
    public HandleReport Report(HandleOptions options)
    {
        HandleOptions.Validate(options);
        bool read = RetainedAnalysis.IsMeasured(_reason);
        List<GCHandleEntry> kept = [.. _handles.Where(h =>
            (options.Kinds.Count == 0 || options.Kinds.Contains(h.Kind)) &&
            (options.Type is null || string.Equals(h.Target?.Type, options.Type, StringComparison.Ordinal)))];
        ListPage page = ListPage.Of(kept.Count, options.Skip, options.Top);
        List<GCHandleEntry> listed = kept.GetRange(page.Skip, page.Count);
        return new HandleReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = _dump,
            Status = RetainedAnalysis.StatusOf(_dump, _reason),
            ReasonCode = _reason,
            Kinds = [.. _handles.GroupBy(h => h.Kind).Select(g => new HandleKindCount(g.Key, g.Count())).OrderByDescending(k => k.Count).ThenBy(k => k.Kind)],
            Handles = read ? new HandleList(page.Total, page.Skip, page.Truncated, listed) : null,
            Segments = _table is null ? [] : [.. listed
                .Select(static h => h.Slot?.Segment).OfType<string>().Distinct(StringComparer.Ordinal)
                .Select(static s => Hex.ParseAddress(s)).Order()
                .Select(_table.Describe).OfType<HandleTableSegment>()],
        };
    }

    // The kinds gcinterface.h adds after HNDTYPE_WEAK_NATIVE_COM (9), which ClrMD 4.2 does not name.
    internal const ClrHandleKind WeakInteriorPointer = (ClrHandleKind)10;
    internal const ClrHandleKind CrossReference = (ClrHandleKind)11;

    /// <summary>
    /// Whether a handle keeps its object alive by itself. ClrMD takes each kind that it does not name for a strong one, so
    /// the handles the runtime has to the RuntimeType and the statics of each type that can be unloaded, which are weak,
    /// would look like what keeps an assembly from being unloaded.
    /// </summary>
    internal static bool IsRoot(ClrHandle handle) => handle.IsStrong && handle.HandleKind != WeakInteriorPointer;

    internal static GCHandleKind KindOf(ClrHandleKind kind) => kind switch
    {
        ClrHandleKind.Strong => GCHandleKind.Strong,
        ClrHandleKind.Pinned => GCHandleKind.Pinned,
        ClrHandleKind.AsyncPinned => GCHandleKind.AsyncPinned,
        ClrHandleKind.WeakShort => GCHandleKind.WeakShort,
        ClrHandleKind.WeakLong => GCHandleKind.WeakLong,
        ClrHandleKind.Dependent => GCHandleKind.Dependent,
        ClrHandleKind.RefCounted => GCHandleKind.RefCounted,
        ClrHandleKind.SizedRef => GCHandleKind.SizedRef,
        ClrHandleKind.WeakWinRT => GCHandleKind.WeakWinRT,
        WeakInteriorPointer => GCHandleKind.WeakInteriorPointer,
        CrossReference => GCHandleKind.CrossReference,
        _ => throw new InvalidDataException($"The runtime lists a GC handle of a kind DumpMiner does not know: {kind}."),
    };
}
