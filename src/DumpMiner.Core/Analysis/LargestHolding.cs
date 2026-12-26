// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// The objects that hold more than half of the live heap, whichever and however many roots reach them: found by going
/// down the heap's owners (<see cref="HeapOwners"/>) from the largest one for as long as one owner below holds most of it.
/// </summary>
/// <param name="Bytes">What the objects keep alive, their own sizes included.</param>
/// <param name="OwnBytes">Their own sizes.</param>
/// <param name="Objects">How many objects they are.</param>
/// <param name="Type">Their type.</param>
/// <param name="Field">The innermost field of a type of the program on the way to them; null when there is none.</param>
/// <param name="Container">
/// The innermost such field that one object alone holds, when <paramref name="Field"/> is a field of many objects: where
/// those objects are kept. Null when there is none.
/// </param>
/// <param name="Example">The address of one of them.</param>
/// <param name="Root">The kind of root that keeps them alive; <see cref="RootKind.Multiple"/> when several do together.</param>
internal sealed record LargestHolding(long Bytes, long OwnBytes, long Objects, string Type, string? Field, string? Container, ulong Example, RootKind Root)
{
    // An owner below that holds at least this share of the largest owner's memory, in percent, is where the memory is.
    private const int DescentPercent = 80;

    /// <summary>The largest holding; null when no owner holds more than half of the live heap and <paramref name="minBytes"/>.</summary>
    public static LargestHolding? Find(HeapGraph heap, HeapDominators dominators, long minBytes, CancellationToken cancellationToken)
    {
        long least = Math.Max(minBytes, (dominators.LiveBytes / 2) + 1);
        if (dominators.LiveBytes < least)
        {
            return null;
        }

        HeapOwners owners = HeapOwners.Compute(dominators, cancellationToken);
        ILookup<int, HeapOwner> children = owners.Owners.Where(o => o.RetainedBytes >= least).ToLookup(static o => o.Parent);

        // Owners that hold more than half of the heap lie on one chain.
        if (children[-1].SingleOrDefault() is not { } top)
        {
            return null;
        }

        HeapOwner holder = top;
        string? field = null;
        string? container = null;
        while (children[holder.Number].SingleOrDefault() is { } child && child.RetainedBytes >= top.RetainedBytes / 100 * DescentPercent)
        {
            bool oneHolds = holder.ObjectCount == 1;
            holder = child;
            if (ProgramField(heap, dominators.Graph, holder) is { } next)
            {
                field = next;
                container = oneHolds ? next : container;
            }
        }

        return new LargestHolding(holder.RetainedBytes, holder.ShallowBytes, holder.ObjectCount, owners.TypeName(holder), field, container == field ? null : container, dominators.Graph.Address(holder.FirstObject), owners.Root(holder).Kind);
    }

    // Types that the compiler makes, such as the state machine of an async method, have names no source shows.
    private static string? ProgramField(HeapGraph heap, ReferenceGraph graph, HeapOwner owner) =>
        heap.FieldId(graph.Address(owner.Dominator), graph.Address(owner.FirstObject)) is { } field && ClrTasks.IsProgramMethod(field) && !field.Contains("+<", StringComparison.Ordinal)
            ? field
            : null;
}
