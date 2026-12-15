// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Answers "if these references were gone, what would the GC free, and who would keep the rest alive?" by computing
/// the live heap and its dominators again without them. Several cuts are removed together, which answers what a
/// single dominator tree cannot: memory that two holders share is freed only when both let go.
/// </summary>
public static class WhatIfAnalysis
{
    /// <summary>The hint for a cut that matches no reference.</summary>
    public const string CutHint = "Take root names, fields and owner signatures from a retained report of this dump (dumpminer retained, or get_retained over MCP); a field cut names a field that holds a reference.";

    private const int CancellationInterval = 1 << 16;

    /// <summary>
    /// The what-if report of the first runtime in <paramref name="session"/> that opened. A dump whose heap a walk cannot
    /// see whole gives a failed report without a heap.
    /// </summary>
    /// <exception cref="UnmatchedCutException">A cut matches no reference in the dump.</exception>
    public static WhatIfReport Measure(DumpSession session, IReadOnlyList<HeapCut> cuts, RetainedOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        Validate(cuts, options);
        long start = Stopwatch.GetTimestamp();
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return new WhatIfReport
            {
                SchemaVersion = AnalysisReport.CurrentSchemaVersion,
                Tool = ToolInfo.Current,
                Dump = dump,
                Status = AnalysisStatus.Failed,
                ReasonCode = shortfall,
                Thresholds = new RetainedThresholds(options.Top, options.MinBytes),
                Cuts = [.. cuts.Select(cut => new WhatIfCut(cut.ToString(), null))],
                Before = null,
                After = null,
                Freed = null,
                Owners = null,
                Timing = new WhatIfTiming(RetainedAnalysis.Elapsed(start), null, null),
            };
        }

        return Measure(dump, new HeapGraph(session.Runtime!, cancellationToken), cuts, options, start, cancellationToken);
    }

    /// <summary>The what-if report of a heap whose marking is complete; the time since <paramref name="start"/> counts as graph time.</summary>
    internal static WhatIfReport Measure(DumpSummary dump, HeapGraph heap, IReadOnlyList<HeapCut> cuts, RetainedOptions options, long start, CancellationToken cancellationToken)
    {
        Validate(cuts, options);
        HeapDominators before = HeapDominators.Compute(heap, cancellationToken);
        return Measure(dump, before, ownsBefore: true, RetainedAnalysis.Elapsed(start), cuts, options, cancellationToken);
    }

    /// <summary>
    /// The what-if report of dominators computed earlier, in <paramref name="graphMs"/>, which count as graph time, such as
    /// those an engine keeps for an open dump; <paramref name="before"/> and its graph stay usable.
    /// </summary>
    internal static WhatIfReport Measure(DumpSummary dump, HeapDominators before, double graphMs, IReadOnlyList<HeapCut> cuts, RetainedOptions options, CancellationToken cancellationToken)
    {
        Validate(cuts, options);
        return Measure(dump, before, ownsBefore: false, graphMs, cuts, options, cancellationToken);
    }

    private static WhatIfReport Measure(DumpSummary dump, HeapDominators before, bool ownsBefore, double graphMs, IReadOnlyList<HeapCut> cuts, RetainedOptions options, CancellationToken cancellationToken)
    {
        long start = Stopwatch.GetTimestamp();
        Cutting cutting = Cut(before, ownsBefore, cuts, graphMs, cancellationToken);
        ReferenceGraph graph = cutting.Graph;
        using ReferenceGraph? owned = ownsBefore ? graph : null;
        if (cuts.Where((_, i) => cutting.Matched[i] == 0).ToList() is [_, ..] unmatched)
        {
            throw new UnmatchedCutException(unmatched);
        }

        // Declared after the graph, so disposed before it: it shares the graph's nodes.
        using HeapDominators after = HeapDominators.Compute(graph.Without(cutting.Removed, cancellationToken), cancellationToken);
        (HeapTotals afterTotals, FreedObjects freed) = Compare(cutting, after, options, cancellationToken);
        RetainedOwners owners = RetainedAnalysis.ListOwners(HeapOwners.Compute(after, cancellationToken), graph.Heap, options, cancellationToken);
        double totalMs = graphMs + RetainedAnalysis.Elapsed(start);

        return new WhatIfReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = dump,
            Status = RetainedAnalysis.StatusOf(dump, measured: true),
            ReasonCode = null,
            Thresholds = new RetainedThresholds(options.Top, options.MinBytes),
            Cuts = [.. cuts.Select((cut, i) => new WhatIfCut(cut.ToString(), cutting.Matched[i]))],
            Before = cutting.Before,
            After = afterTotals,
            Freed = freed,
            Owners = owners,
            Timing = new WhatIfTiming(totalMs, cutting.GraphMs, totalMs - cutting.GraphMs),
        };
    }

    internal static void Validate(IReadOnlyList<HeapCut> cuts, RetainedOptions options)
    {
        ArgumentNullException.ThrowIfNull(cuts);
        ArgumentOutOfRangeException.ThrowIfZero(cuts.Count, nameof(cuts));
        RetainedAnalysis.Validate(options);
    }

    // Keeps what the comparison needs from the dominators of the heap as it is, and finds the cut edges. Dominators the
    // what-if owns are dropped on return, before the heap without the cuts is computed; its graph goes on.
    private static Cutting Cut(HeapDominators before, bool ownsBefore, IReadOnlyList<HeapCut> cuts, double graphMs, CancellationToken cancellationToken)
    {
        try
        {
            ReferenceGraph graph = before.Graph;
            ulong[] live = new ulong[(graph.NodeCount + 63) >> 6];
            long liveObjects = 0;
            for (int node = graph.FirstObject; node < graph.NodeCount; node++)
            {
                if ((node & (CancellationInterval - 1)) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (before.Index.KeptNumber(node) >= 0 || before.Index.IsDeadEnd(node))
                {
                    Set(live, node);
                    liveObjects++;
                }
            }

            ulong[] removed = new ulong[(graph.Graph.EdgeCount + 63) >> 6];
            long[] matched = new long[cuts.Count];
            MatchFields(graph, cuts, removed, matched, cancellationToken);
            MatchRoots(graph, cuts, removed, matched);
            MatchOwners(before, cuts, removed, matched, cancellationToken);
            var cutting = new Cutting(graph, live, new HeapTotals(liveObjects, before.LiveBytes), removed, matched, graphMs);

            if (ownsBefore)
            {
                before.Index.Dispose();
            }

            return cutting;
        }
        catch when (ownsBefore)
        {
            before.Dispose();
            throw;
        }
    }

    // One edge for each reference read from a cut field, so that another field of the object that references the same
    // object keeps its own. Cuts that name the same field of an object remove one reference and each count it.
    private static void MatchFields(ReferenceGraph graph, IReadOnlyList<HeapCut> cuts, ulong[] removed, long[] matched, CancellationToken cancellationToken)
    {
        List<(int Cut, string Type, string Field)> fieldCuts = [.. cuts.Index()
            .Where(c => c.Item.Kind == HeapCutKind.Field)
            .Select(c => (c.Index, OwnerSignature.NormalizeType(c.Item.FieldParts.Type), c.Item.FieldParts.Field))];
        if (fieldCuts.Count == 0)
        {
            return;
        }

        var fields = new CutField[]?[graph.Types.Count];
        bool any = false;
        for (int number = 0; number < fields.Length; number++)
        {
            fields[number] = FieldsOf(graph.Types[number], fieldCuts);
            any |= fields[number] is not null;
        }

        if (!any)
        {
            return;
        }

        ReadOnlySpan<int> offsets = graph.Graph.Offsets;
        ReadOnlySpan<int> targets = graph.Graph.Targets;
        for (int node = graph.FirstObject; node < graph.NodeCount; node++)
        {
            if ((node & (CancellationInterval - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (graph.TypeNumber(node) is not (>= 0 and var number) || fields[number] is not { } cutFields)
            {
                continue;
            }

            ulong address = graph.Address(node);
            foreach (CutField cutField in cutFields)
            {
                if (cutField.Field.ReadObject(address, interior: false) is not { IsNull: false } value
                    || graph.NodeOf(value.Address) is not (>= 0 and var child))
                {
                    continue;
                }

                for (int edge = offsets[node]; edge < offsets[node + 1]; edge++)
                {
                    if (targets[edge] == child && !Get(removed, edge))
                    {
                        Set(removed, edge);
                        foreach (int cut in cutField.Cuts)
                        {
                            matched[cut]++;
                        }

                        break;
                    }
                }
            }
        }
    }

    // The reference fields of a type that cuts name: declared by it or by a base type of the name, or inherited by one.
    private static CutField[]? FieldsOf(ClrType type, List<(int Cut, string Type, string Field)> fieldCuts)
    {
        List<CutField>? found = null;
        for (ClrType? candidate = type; candidate is not null; candidate = candidate.BaseType)
        {
            string name = OwnerSignature.NormalizeType(candidate.Name ?? HeapGraph.UnknownType);
            foreach ((int cut, string cutType, string cutField) in fieldCuts)
            {
                if (cutType != name || candidate.Fields.LastOrDefault(f => f.IsObjectReference && (f.Name == cutField || HeapGraph.FieldName(f.Name) == cutField)) is not { } field)
                {
                    continue;
                }

                found ??= [];
                int index = found.FindIndex(f => f.Field.Offset == field.Offset);
                if (index < 0)
                {
                    found.Add(new CutField(field, [cut]));
                }
                else if (!found[index].Cuts.Contains(cut))
                {
                    found[index].Cuts.Add(cut);
                }
            }
        }

        return found?.ToArray();
    }

    // The edges from the virtual root to the roots of that name: one for each root.
    private static void MatchRoots(ReferenceGraph graph, IReadOnlyList<HeapCut> cuts, ulong[] removed, long[] matched)
    {
        ReadOnlySpan<int> offsets = graph.Graph.Offsets;
        ReadOnlySpan<int> targets = graph.Graph.Targets;
        foreach ((int index, HeapCut cut) in cuts.Index().Where(c => c.Item.Kind == HeapCutKind.Root))
        {
            for (int edge = offsets[ReferenceGraph.VirtualRoot]; edge < offsets[ReferenceGraph.VirtualRoot + 1]; edge++)
            {
                if (graph.Root(targets[edge]) is { } root && root.Name == cut.Target)
                {
                    Set(removed, edge);
                    matched[index]++;
                }
            }
        }
    }

    // Every edge into the owner, or into an owner below it, from a node outside them. The owners are computed once for
    // all owner cuts, and each node's owner kept for the passes over the edges.
    private static void MatchOwners(HeapDominators dominators, IReadOnlyList<HeapCut> cuts, ulong[] removed, long[] matched, CancellationToken cancellationToken)
    {
        List<(int Index, HeapCut Cut)> ownerCuts = [.. cuts.Index().Where(c => c.Item.Kind == HeapCutKind.Owner)];
        if (ownerCuts.Count == 0)
        {
            return;
        }

        ReferenceGraph graph = dominators.Graph;
        using LargeArray<int> ownerOf = LargeArray<int>.Create(graph.NodeCount);
        Span<int> nodeOwners = ownerOf.Span;
        HeapOwners owners = HeapOwners.Compute(dominators, cancellationToken, (node, owner) => ownerOf.Span[node] = owner + 1);
        string[] signatures = [.. owners.Owners.Select(owners.Signature)];
        ReadOnlySpan<int> offsets = graph.Graph.Offsets;
        ReadOnlySpan<int> targets = graph.Graph.Targets;
        foreach ((int index, HeapCut cut) in ownerCuts)
        {
            // Index 0 is no owner: the virtual root, the roots, and nothing else.
            bool[] inside = new bool[owners.Owners.Count + 1];
            bool any = false;
            foreach (HeapOwner owner in owners.Owners)
            {
                inside[owner.Number + 1] = (owner.Parent >= 0 && inside[owner.Parent + 1]) || signatures[owner.Number] == cut.Target;
                any |= inside[owner.Number + 1];
            }

            if (!any)
            {
                continue;
            }

            for (int node = 0; node < graph.NodeCount; node++)
            {
                if ((node & (CancellationInterval - 1)) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (inside[nodeOwners[node]])
                {
                    continue;
                }

                for (int edge = offsets[node]; edge < offsets[node + 1]; edge++)
                {
                    if (inside[nodeOwners[targets[edge]]])
                    {
                        Set(removed, edge);
                        matched[index]++;
                    }
                }
            }
        }
    }

    private static (HeapTotals After, FreedObjects Freed) Compare(Cutting cutting, HeapDominators after, RetainedOptions options, CancellationToken cancellationToken)
    {
        ReferenceGraph graph = after.Graph;
        RetainedIndex index = after.Index;
        long[] objects = new long[graph.Types.Count + 1];
        long[] bytes = new long[graph.Types.Count + 1];
        long freedObjects = 0;
        long freedBytes = 0;
        for (int node = graph.FirstObject; node < graph.NodeCount; node++)
        {
            if ((node & (CancellationInterval - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (!Get(cutting.Live, node) || index.KeptNumber(node) >= 0 || index.IsDeadEnd(node))
            {
                continue;
            }

            // The objects without a type the dump describes count last.
            int type = graph.TypeNumber(node) is >= 0 and var number ? number : graph.Types.Count;
            long size = graph.Size(node);
            objects[type]++;
            bytes[type] += size;
            freedObjects++;
            freedBytes += size;
        }

        List<FreedType> types = [.. Enumerable.Range(0, objects.Length)
            .Where(type => objects[type] > 0)
            .GroupBy(type => type < graph.Types.Count ? graph.Types[type].Name ?? HeapGraph.UnknownType : HeapGraph.UnknownType, StringComparer.Ordinal)
            .Select(group => new FreedType(group.Key, group.Sum(type => objects[type]), group.Sum(type => bytes[type])))
            .Where(type => type.Bytes >= options.MinBytes)
            .OrderByDescending(type => type.Bytes)
            .ThenBy(type => type.Type, StringComparer.Ordinal)];
        int total = types.Count;
        if (options.Top > 0 && types.Count > options.Top)
        {
            types.RemoveRange(options.Top, types.Count - options.Top);
        }

        return (
            new HeapTotals(cutting.Before.LiveObjects - freedObjects, after.LiveBytes),
            new FreedObjects(freedObjects, freedBytes, new FreedTypes(total, types.Count < total, types)));
    }

    private static bool Get(ulong[] bits, int index) => (bits[index >> 6] & (1UL << (index & 63))) != 0;

    private static void Set(ulong[] bits, int index) => bits[index >> 6] |= 1UL << (index & 63);

    /// <summary>The graph, the heap as the dump has it, and the edges the cuts remove (bit <c>i</c> for edge <c>i</c>).</summary>
    private sealed record Cutting(ReferenceGraph Graph, ulong[] Live, HeapTotals Before, ulong[] Removed, long[] Matched, double GraphMs);

    /// <summary>A field that cuts name, and the cuts.</summary>
    private sealed record CutField(ClrInstanceField Field, List<int> Cuts);
}
