// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>
/// HttpClient handlers that a table keeps to be used again, but whose keys never match: a key that holds an array or an
/// object without an Equals method of its own differs from the last one with the same content, so each look-up makes a client.
/// </summary>
internal static class LostClients
{
    public static readonly CompositeFormat Message = CompositeFormat.Parse(
        "{0} HttpClient handlers, each with its own connection pool to {1}, are kept in {2}, but its {3} keys have only {4} different contents: a new key never matches an earlier one, so no look-up finds the client made before.");

    // The objects between a table and a handler's last stage, such as an entry, a client and the handlers it goes through.
    private const int MaxSteps = 64;

    /// <summary>The findings on them, the table with the most handlers first.</summary>
    /// <param name="context">The dump.</param>
    /// <param name="inUse">The last stages of the handlers in use, with the origin that each has a pool to.</param>
    /// <param name="minHandlers">The fewest handlers to one origin that make a finding.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public static IEnumerable<Finding> Find(RuleContext context, IReadOnlyList<(string Origin, ulong Stage)> inUse, int minHandlers, CancellationToken cancellationToken)
    {
        if (inUse.Count < minHandlers)
        {
            return [];
        }

        HeapGraph heap = context.Heap;
        ReferenceGraph graph = context.Dominators.Graph;
        RetainedIndex dominators = context.Dominators.Index;
        Dictionary<int, ClrObject> tables = heap.Collections
            .Where(static c => c is { Layout.Kind: CollectionKind.Dictionary, Root.IsPassing: false })
            .Select(c => heap.GetObject(c.Address))
            .Concat(context.Instances.Of(InstanceKind.ConcurrentDictionary))
            .Select(t => (Node: graph.NodeOf(t.Address), Table: t)).Where(static t => t.Node >= 0)
            .DistinctBy(static t => t.Node).ToDictionary(static t => t.Node, static t => t.Table);
        Dictionary<(int Table, string Origin), HashSet<ulong>> kept = [];
        foreach ((string origin, ulong stage) in inUse)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int node = graph.NodeOf(stage);
            for (int i = 0; i < MaxSteps && node > ReferenceGraph.VirtualRoot && dominators.KeptNumber(node) >= 0; i++)
            {
                if (tables.ContainsKey(node))
                {
                    (CollectionsMarshal.GetValueRefOrAddDefault(kept, (node, origin), out _) ??= []).Add(stage);
                    break;
                }

                node = dominators.Dominator(node);
            }
        }

        List<Finding> findings = [];
        HeapHolders? holders = null;
        try
        {
            foreach (((int table, string origin), HashSet<ulong> stages) in kept.Where(k => k.Value.Count >= minHandlers).OrderByDescending(static k => k.Value.Count).ThenBy(static k => k.Key.Origin, StringComparer.Ordinal))
            {
                if (findings.Count < MaxFindings && KeyContents.Read(heap, context.Dominators, tables[table]) is { Contents: { } contents } keys && contents * 2 <= keys.Keys &&
                    (holders ??= new HeapHolders(heap, context.Dominators, cancellationToken)).ChainTo(tables[table].Address) is { } chain)
                {
                    findings.Add(Report(context, tables[table], origin, stages, keys, contents, chain));
                }
            }
        }
        finally
        {
            holders?.Dispose();
        }

        return findings;
    }

    private static Finding Report(RuleContext context, ClrObject table, string origin, HashSet<ulong> stages, KeyContents keys, int contents, RootChain chain)
    {
        HeapGraph heap = context.Heap;
        ProgramPlace? place = ProgramPlace.On(heap, chain);
        string typeName = table.Type!.DisplayName!;
        string name = ProgramPlace.NameOf(typeName, place, chain.Root);
        string count = Count(stages.Count);
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{count} HttpClient handlers with a connection pool to {origin} that {name} keeps",
            Name = "handlers-in-table",
            Value = stages.Count,
            Unit = CounterUnit.Count,
            Objects = FirstObjects(context.Runtime.Heap, stages),
        });
        string contentsId = context.AddEvidence(new CounterEvidence
        {
            Title = $"Different contents of the {Count(keys.Keys)} keys that were read, each with all that it consists of",
            Name = "distinct-key-contents",
            Value = contents,
            Unit = CounterUnit.Count,
        });
        string pathId = context.AddEvidence(heap.DescribePath(chain.Root, chain.Path, $"How {chain.Root.Name} reaches the {ShortName(typeName)}"));
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            GivenStackGaps(Confidence.High, heap.UnscannedThreads.Count),
            arguments:
            [
                new MessageArgument { Text = count, EvidenceId = countId },
                new MessageArgument { Text = origin, EvidenceId = countId },
                new MessageArgument { Text = name, EvidenceId = pathId },
                new MessageArgument { Text = Count(keys.Keys), EvidenceId = contentsId },
                new MessageArgument { Text = Count(contents), EvidenceId = contentsId },
            ],
            subjects: [.. place is null ? [] : new[] { place.Subject }, .. FieldSubjects(null, chain.Root).Where(s => s != place?.Subject), .. ProgramPlace.TypeIn(typeName, place), Subject.Type(keys.Type)],
            evidenceIds: [countId, contentsId, pathId, .. StackGapEvidence(context, heap)],
            messageFormat: Message,
            doubt: DoubtGivenStackGaps(null, heap.UnscannedThreads.Count));
    }
}
