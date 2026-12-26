// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>
/// Many objects of one of the program's types that only GC handles keep alive: a handle that the program makes to give an
/// object to native code keeps the object until the program frees the handle.
/// </summary>
internal static class UnfreedHandles
{
    public static readonly CompositeFormat Message = CompositeFormat.Parse(
        "{0} {1} objects are kept alive only by GC handles, which nothing freed so far and which hold at least {2} through them.");

    private const int MinObjects = 100;

    // So many are a leak whatever they keep alive.
    private const int MinSmallObjects = 1_000;

    /// <summary>The findings on them, the type that keeps the most memory alive first.</summary>
    /// <param name="context">The dump.</param>
    /// <param name="threshold">The fewest bytes that make a finding of fewer than 1,000 objects.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public static IEnumerable<Finding> Find(RuleContext context, long threshold, CancellationToken cancellationToken)
    {
        HeapDominators dominators = context.Dominators;
        ReferenceGraph graph = dominators.Graph;
        Dictionary<int, List<(int Root, int Object)>> held = [];
        for (int root = ReferenceGraph.VirtualRoot + 1; root < graph.FirstObject; root++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (graph.Root(root) is { Kind: RootKind.Handle } && graph.Graph.Successors(root) is [var node] && graph.Type(node) is { DisplayName: { } name, IsArray: false } && ClrTasks.IsProgramMethod($"{name}.") &&
                (dominators.Index.IsDeadEnd(node) || dominators.Index.Dominator(node) == root))
            {
                (held.TryGetValue(graph.TypeNumber(node), out List<(int, int)>? of) ? of : held[graph.TypeNumber(node)] = []).Add((root, node));
            }
        }

        return held
            .Where(static h => h.Value.Count >= MinObjects)
            .Select(h => (Type: h.Key, Held: h.Value, Bytes: h.Value.Sum(o => dominators.Retained(o.Object))))
            .Where(h => h.Bytes >= threshold || h.Held.Count >= MinSmallObjects)
            .OrderByDescending(static h => h.Bytes)
            .Select(h => Report(context, graph.Types[h.Type], h.Held, h.Bytes));
    }

    private static Finding Report(RuleContext context, ClrType type, List<(int Root, int Object)> held, long bytes)
    {
        HeapGraph heap = context.Heap;
        ReferenceGraph graph = context.Dominators.Graph;
        string typeName = type.DisplayName!;
        (int firstRoot, int first) = held[0];
        GraphRoot handle = graph.Root(firstRoot)!;
        string pathId = context.AddEvidence(heap.DescribePath(new HeapRoot(handle.Kind, handle.Name, graph.Address(first)), [graph.Address(first)], $"What keeps one {ShortName(typeName)} alive"));
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{ShortName(typeName)} objects that a GC handle keeps alive and nothing else does",
            Name = "objects-kept-by-handles",
            Value = held.Count,
            Unit = CounterUnit.Count,
            Objects = FirstObjects(context.Runtime.Heap, held.Select(h => graph.Address(h.Object))),
        });
        string bytesId = context.AddEvidence(RetainedBytes(bytes, $"these {ShortName(typeName)} objects"));
        return context.CreateFinding(
            FindingRole.Cause,
            SeverityOf(bytes, heap.LiveBytes),
            GivenStackGaps(Confidence.Medium, heap.UnscannedStacks),
            arguments:
            [
                new MessageArgument { Text = Count(held.Count), EvidenceId = countId },
                new MessageArgument { Text = typeName, EvidenceId = countId },
                new MessageArgument { Text = Bytes(bytes), ExactText = ExactBytes(bytes), EvidenceId = bytesId },
            ],
            subjects: [Subject.Type(typeName)],
            evidenceIds: [countId, pathId, bytesId, .. StackGapEvidence(context, heap)],
            messageFormat: Message,
            doubt: DoubtGivenStackGaps("One dump cannot show whether native code still uses all of them.", heap.UnscannedStacks));
    }
}
