// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>A stretch of a segment in which a walk of the heap found no object.</summary>
/// <param name="Start">Where the next object should have been.</param>
/// <param name="End">The next object found, or the end of the segment.</param>
/// <param name="Kind">The kind of the segment.</param>
internal readonly record struct UnreadStretch(ulong Start, ulong End, GCSegmentKind Kind);

/// <summary>
/// What is lost of a heap whose bytes the dump lists in full, or of the stacks that hold its objects, as in a file that was
/// copied in part and reads as zeros from there on. Such a dump opens, and a walk of its heap goes on past the lost part, so
/// without this the objects that only a lost object or stack holds look like garbage, and those that one shares look like a
/// leak.
/// </summary>
/// <param name="LostBytes">The bytes of the heap in which no object can be read although objects were there.</param>
/// <param name="LostStacks">The managed threads whose stacks are lost, or that the dump no longer lists.</param>
/// <param name="LostRecord">Which of the runtime's own records of its heap is lost, as a clause; null when none is.</param>
internal sealed record HeapDamage(long LostBytes, int LostStacks, string? LostRecord = null)
{
    /// <summary>
    /// A smaller stretch does not count: it is an object that was overwritten in the process, whose references are few, and not
    /// a part that the file lost, which is at least a page. It does where the file lost the object's type instead.
    /// </summary>
    private const long PageSize = 0x1000;

    // An object from this size on is on the large object heap, unless the program raised the limit.
    private const long LargeObjectBytes = 85_000;

    /// <summary>What a walk of the heap found lost; null when it found nothing lost.</summary>
    /// <param name="heap">The heap.</param>
    /// <param name="walk">The walk.</param>
    /// <param name="lostStacks">The managed threads whose stacks are lost, as <see cref="StacksLost"/> counts them.</param>
    /// <param name="graph">The live objects, asked for only where the walk alone cannot tell.</param>
    public static HeapDamage? Of(ClrHeap heap, HeapInstances walk, int lostStacks, Func<HeapGraph> graph)
    {
        MemoryRange[] contexts = walk.Unread.Count == 0 ? [] : [.. heap.EnumerateAllocationContexts().OrderBy(static c => c.Start)];
        ulong[]? handles = null;
        AddressRanges? types = null;
        long lost = walk.Unread.Sum(stretch => Lost(stretch, contexts, IsReferredTo) is > 0 and var bytes ? bytes : LacksItsType(stretch.Start) ? (long)(stretch.End - stretch.Start) : 0);
        string? record = LostRecordOf(heap, lostStacks);
        return lost == 0 && lostStacks == 0 && record is null ? null : new HeapDamage(lost, lostStacks, record);

        bool IsReferredTo(ulong start, ulong end)
        {
            try
            {
                handles ??= [.. heap.Runtime.EnumerateHandles().Select(static h => h.Object.Address)];
                return handles.Any(IsInside) || graph().BrokenReferences.Any(IsInside);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && OutOfResources.What(ex) is null)
            {
                // The live objects of a whole dump can be found.
                return true;
            }

            bool IsInside(ulong address) => address >= start && address < end;
        }

        // The first word of an object that was not overwritten leads to where the runtime keeps types. A garbage collection
        // sets the lowest bits.
        bool LacksItsType(ulong address)
        {
            try
            {
                types ??= AddressRanges.From(LoaderHeaps.Of(heap.Runtime).Select(static h => new AddressRange(h.MemoryRange.Start, h.MemoryRange.End)));
                return heap.Runtime.DataTarget.DataReader.ReadPointer(address, out ulong type) && types.Contains(type & ~7UL);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && OutOfResources.What(ex) is null)
            {
                // A whole dump tells where the runtime keeps types.
                return true;
            }
        }
    }

    // The runtime keeps lists that ClrMD ends, without a word, at the first part that the dump lacks.
    private static string? LostRecordOf(ClrHeap heap, int lostStacks) =>
        DacProcess.LacksSegments(heap) ? "it lacks the runtime's record of a part of its heap, so a heap walk misses the objects in it"
        : lostStacks > 0 && heap.Runtime.Threads.IsEmpty ? "it lacks the runtime's list of its managed threads, so an object that only their stacks hold looks like garbage"
        : DacProcess.LacksHandles(heap.Runtime) ? "it lacks some of the runtime's GC handles, so an object that only a handle holds looks like garbage"
        : FinalizationQueues.IsLost(heap) ? "it lacks a part of the runtime's finalization queue, so an object that waits there for its finalizer looks like garbage"
        : null;

    /// <summary>
    /// How many managed threads of <paramref name="runtime"/> a damaged dump lost the stacks of: it lacks the stack's memory
    /// (see <see cref="Dumps.LostStacks"/>), or no longer lists the thread, which <paramref name="dac"/> tells.
    /// </summary>
    public static int StacksLost(ClrRuntime runtime, DacProcess? dac) => runtime.Threads.Count(ThreadWalk.IsLost) + (dac?.LostThreads(runtime) ?? 0);

    /// <summary>Why a list of objects that <paramref name="walk"/> found is too short; null when nothing of the heap is lost.</summary>
    public static OutcomeReason? Shortfall(ClrHeap heap, HeapInstances walk, HeapGraph graph) =>
        Of(heap, walk, graph.LostStacks, () => graph) is null ? null : OutcomeReason.DumpDamaged;

    /// <summary>
    /// The lost bytes of a stretch. A dump of a running process can catch a thread between taking the memory of an object and
    /// writing its type, which is no damage: a small object is then right before the thread's allocation context, and a large
    /// one anywhere on its heap, for as long as clearing it takes. Nothing refers to either yet.
    /// </summary>
    /// <param name="stretch">The stretch.</param>
    /// <param name="contexts">The memory that threads took for objects they have not made yet, in the order of the addresses.</param>
    /// <param name="isReferredTo">Whether a handle or a live object refers to something from the first address up to the second.</param>
    internal static long Lost(UnreadStretch stretch, IReadOnlyList<MemoryRange> contexts, Func<ulong, ulong, bool> isReferredTo)
    {
        long lost = 0;
        ulong from = stretch.Start;
        foreach (MemoryRange context in contexts.Where(c => c.Start >= stretch.Start && c.End <= stretch.End))
        {
            long before = Page(context.Start - from);
            lost += before > LargeObjectBytes || (before > 0 && isReferredTo(from, context.Start)) ? before : 0;
            from = context.End;
        }

        lost += Page(stretch.End - from);
        return lost > 0 && stretch.Kind is GCSegmentKind.Large or GCSegmentKind.Pinned && !isReferredTo(stretch.Start, stretch.End) ? 0 : lost;

        static long Page(ulong bytes) => (long)bytes >= PageSize ? (long)bytes : 0;
    }

    /// <summary>What is lost, as a clause that fits after "because".</summary>
    public override string ToString() => LostRecord is { } record
        ? $"the dump is damaged: {record}"
        : LostBytes > 0
        ? $"the dump is damaged: in {HeapFindings.Bytes(LostBytes)} of its heap no object can be read, as when a file was copied in part, so a heap walk misses objects"
        : $"the dump is damaged: it lacks the stacks of {RuleSupport.Count(LostStacks, "thread", "threads")}, so an object that only they hold looks like garbage";
}
