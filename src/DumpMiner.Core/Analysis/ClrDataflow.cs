// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Reads the blocks of <c>System.Threading.Tasks.Dataflow</c>. A block offers its first item to every block that it is
/// linked to. One that is full postpones it and asks for it later; one whose filter does not want it declines, and is not
/// asked again. The item then stays the first, and all that come after it wait.
/// </summary>
internal static class ClrDataflow
{
    public const string SourceCoreType = "System.Threading.Tasks.Dataflow.Internal.SourceCore<";

    private const string FilterType = "System.Threading.Tasks.Dataflow.DataflowBlock+FilteredLinkPropagator<";
    private const string SendType = "System.Threading.Tasks.Dataflow.DataflowBlock+SendAsyncSource<";

    // Links of one block, and blocks before and after one, that are followed.
    private const int MaxLinks = 1_000;

    /// <summary>
    /// The block that a <c>SourceCore</c> belongs to, when each block it is linked to has declined its first item: how many
    /// blocks, and how many items wait. Null when one may still take it.
    /// </summary>
    public static (ClrObject Block, int Links, int Items)? Stuck(ClrObject source)
    {
        if (!source.TryReadField("_enableOffering", out bool offers) || offers || !IsNull(source, "_nextMessageReservedFor") || !IsNull(source, "_taskForOutputProcessing") ||
            !Has(source, "_owningSource", out ClrObject block) || !Has(source, "_messages", out ClrObject messages) || Count(messages) is not (> 0 and var items) ||
            !Has(source, "_targetRegistry", out ClrObject registry))
        {
            return null;
        }

        int links = 0;
        foreach (ClrObject target in Targets(registry))
        {
            // Without a filter, a block declines only once it has been completed, and is then no longer linked.
            if (target.Type?.DisplayName?.StartsWith(FilterType, StringComparison.Ordinal) != true || !Has(target, "_target", out ClrObject wanted) || Postponed(wanted) is not { } postponed || postponed.Contains(target.Address))
            {
                return null;
            }

            links++;
        }

        return links is 0 or MaxLinks ? null : (block, links, items);
    }

    /// <summary>
    /// The tasks that end only once a block passes its items on: those of its end and of the blocks after it that end with
    /// it, of what sends to it while it is full, and of what fills up before it.
    /// </summary>
    public static IEnumerable<ClrObject> TasksWaitingFor(ClrObject block)
    {
        HashSet<ulong> seen = [block.Address];
        Queue<(ClrObject Block, bool Before)> pending = new([(block, true)]);
        while (pending.TryDequeue(out (ClrObject Block, bool Before) current) && seen.Count < MaxLinks)
        {
            foreach (ClrObject end in Ends(current.Block))
            {
                yield return end;
            }

            if (Has(current.Block, "_source", out ClrObject source) && Has(source, "_targetRegistry", out ClrObject registry))
            {
                foreach (ClrObject after in Targets(registry, onlyIfItEndsThem: true).Select(Unfiltered).Where(b => seen.Add(b.Address)))
                {
                    pending.Enqueue((after, false));
                }
            }

            foreach (ulong address in current.Before && Postponed(current.Block) is { } postponed ? postponed : [])
            {
                ClrObject sender = block.Type!.Heap.GetObject(address);
                if (sender.Type?.DisplayName?.StartsWith(SendType, StringComparison.Ordinal) == true)
                {
                    if (Has(sender, "_task", out ClrObject sent))
                    {
                        yield return sent;
                    }
                }
                else if (Has(sender, "_source", out ClrObject before) && (before.Type?.DisplayName?.StartsWith(SourceCoreType, StringComparison.Ordinal) == true ? sender : before) is var full && seen.Add(full.Address))
                {
                    pending.Enqueue((full, true));
                }
            }
        }
    }

    private static ClrObject Unfiltered(ClrObject target) =>
        target.Type?.DisplayName?.StartsWith(FilterType, StringComparison.Ordinal) == true && Has(target, "_target", out ClrObject wanted) ? wanted : target;

    // The tasks of a block's end: its own core has one, and a block that also passes items on has another there.
    private static IEnumerable<ClrObject> Ends(ClrObject block)
    {
        foreach ((string part, string end) in ((string, string)[])[("_source", "_completionTask"), ("_defaultTarget", "_completionSource"), ("_spscTarget", "_completionSource")])
        {
            if (Has(block, part, out ClrObject core) && Has(core, end, out ClrObject completion) && Has(completion, "_task", out ClrObject task))
            {
                yield return task;
            }
        }
    }

    private static IEnumerable<ClrObject> Targets(ClrObject registry, bool onlyIfItEndsThem = false)
    {
        int read = 0;
        for (bool more = Has(registry, "_firstTarget", out ClrObject link); more && read++ < MaxLinks; more = Has(link, "Next", out link))
        {
            if (Has(link, "Target", out ClrObject target) && (!onlyIfItEndsThem || (link.TryReadField("PropagateCompletion", out bool ends) && ends)))
            {
                yield return target;
            }
        }
    }

    // What a block will ask for an item once it has room; null when the block is of a kind that is not known.
    private static HashSet<ulong>? Postponed(ClrObject block)
    {
        ClrObject core = Has(block, "_target", out ClrObject target) || Has(block, "_defaultTarget", out target) ? target : block;
        if (core.Type?.GetFieldByName("_boundingState") is null)
        {
            return null;
        }

        // A block without a limit has room for everything.
        return !Has(core, "_boundingState", out ClrObject state) ? []
            : Has(state, "PostponedMessages", out ClrObject map) && Has(map, "_mapKeyToIndex", out ClrObject sources)
                ? !Has(sources, "_entries", out ClrObject entries) ? [] : [.. entries.EnumerateReferences(carefully: true).Select(static o => o.Address)]
                : null;
    }

    // A queue is a list of arrays, each used from _first to _last around its end. Both are read by their place, between
    // paddings that keep them apart: ClrMD puts the fields of this struct, which is nested in a generic class, elsewhere.
    private static int Count(ClrObject queue)
    {
        IDataReader memory = queue.Type!.Heap.Runtime.DataTarget.DataReader;
        int count = 0;
        int read = 0;
        for (bool more = Has(queue, "_head", out ClrObject segment); more && read++ < MaxLinks; more = Has(segment, "_next", out segment))
        {
            if (!Has(segment, "_array", out ClrObject array) || array.AsArray().Length is not (> 0 and var length) ||
                segment.Type?.GetFieldByName("_state") is not { } state || Padding(state) is not (> 0 and var padding) ||
                state.GetAddress(segment.Address) is var start && !memory.Read(start + padding, out int first) | !memory.Read(start + (2 * padding) + (3 * sizeof(int)), out int last) ||
                first < 0 || first >= length || last < 0 || last >= length)
            {
                return 0;
            }

            count += (last - first) & (length - 1);
        }

        return count;
    }

    private static ulong Padding(ClrInstanceField state) =>
        state.Type?.GetFieldByName("_pad0") is { } first && state.Type.GetFieldByName("_pad1") is { } second && second.Offset > first.Offset ? (ulong)(second.Offset - first.Offset) : 0;

    private static bool IsNull(ClrObject obj, string field) => obj.TryReadObjectField(field, out ClrObject value) && value.IsNull;

    private static bool Has(ClrObject obj, string field, [NotNullWhen(true)] out ClrObject value) => obj.TryReadObjectField(field, out value) && value.IsValid;
}
