// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>A large collection, and why it is not one that only grows.</summary>
/// <param name="Name">The place that holds it.</param>
/// <param name="Bytes">The bytes that it keeps alive.</param>
/// <param name="Reason">Why, as the end of a sentence on the collection.</param>
internal sealed record NotGrowing(string Name, long Bytes, string Reason);

/// <summary>
/// Large collections from which no code of the program takes anything out, whether or not they count their changes: a
/// concurrent dictionary or an immutable list doesn't, so its items say nothing on the ones that left.
/// </summary>
internal static class NothingTakenOut
{
    public static readonly CompositeFormat ByAnyCode = CompositeFormat.Parse(
        "No code of the program takes anything out of {0}, to which {1} adds: it keeps at least {2} alive.");

    public static readonly CompositeFormat ByUnusedCode = CompositeFormat.Parse(
        "Only {3} takes anything out of {0}, and no code calls it, while {1} adds to it: it keeps at least {2} alive.");

    // One collection inside another can make a long chain of large ones; the code of a few fields is read.
    private const int MaxCandidates = 24;

    private const int CancellationInterval = 1 << 16;

    private static readonly string[] Kinds = ["System.Collections.", "System.Data.DataTable", "System.ComponentModel.BindingList<", "System.IO.MemoryStream"];

    /// <summary>
    /// The findings on them, the ones that keep the most memory alive first, and the files whose code would tell of others,
    /// where neither the dump nor this machine has it, with the number of those. Last the largest one that does not only grow.
    /// </summary>
    /// <param name="context">The dump.</param>
    /// <param name="threshold">The fewest bytes that a collection keeps alive.</param>
    /// <param name="named">The collections that a finding names already, or that are known to start again.</param>
    /// <param name="maxFindings">The most findings to return.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public static (List<Finding> Findings, string[] MissingFiles, int NotTold, NotGrowing? Largest) Find(RuleContext context, long threshold, HashSet<ulong> named, int maxFindings, CancellationToken cancellationToken)
    {
        if (context.Session is not { } session || maxFindings <= 0)
        {
            return ([], [], 0, null);
        }

        HeapGraph heap = context.Heap;
        HeapDominators dominators = context.Dominators;
        ReferenceGraph graph = dominators.Graph;
        bool[] isCollection = [.. graph.Types.Select(IsCollection)];
        List<(int Node, long Bytes)> large = [];
        for (int node = graph.FirstObject; node < graph.NodeCount; node++)
        {
            if (node % CancellationInterval == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (graph.TypeNumber(node) is >= 0 and var type && isCollection[type] && dominators.Retained(node) is var bytes && bytes >= threshold && !named.Contains(graph.Address(node)))
            {
                large.Add((node, bytes));
            }
        }

        if (large.Count == 0)
        {
            return ([], [], 0, null);
        }

        using var holders = new HeapHolders(heap, dominators, cancellationToken);
        var code = new ItemCode(session, context.Runtime);
        HashSet<ulong> counted = [.. heap.Collections.Select(static c => c.Address)];
        List<Finding> findings = [];
        List<string> missing = [];
        int notTold = 0;
        NotGrowing? largest = null;
        foreach ((int node, long bytes) in large.OrderByDescending(static l => l.Bytes).Take(MaxCandidates))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ulong address = graph.Address(node);
            HeapHolder[] held = [.. holders.Of(address).Where(static h => ProgramPlace.IsProgramField(h.Field))];
            if (findings.Count == maxFindings || held.Length == 0 || holders.KeptPlace(address) is not (var chain, { Subject.Kind: SubjectKind.Field } place) || IsInProgress(heap, chain))
            {
                continue;
            }

            ClrType[] types = [.. held.Select(h => TypeWith(heap, h, address)).OfType<ClrType>().DistinctBy(static t => t.Module.Address)];
            try
            {
                string[] files = [.. types.SelectMany(code.MissingFiles)];
                if (files.Length > 0)
                {
                    AddNotTold(address, files);
                }
                else if (code.Of(held.Select(static h => h.Field).Distinct(StringComparer.Ordinal), out string? reason) is { } use && (use.AddsWithin || IsLargeByItems(context, address)) && EndedBy(heap, chain, code, heap.TypeOf(address)) is null)
                {
                    findings.Add(Report(context, heap, address, bytes, place, chain, use));
                }
                else if (!counted.Contains(address))
                {
                    largest ??= new NotGrowing(place.Name, bytes, reason ?? (EndedBy(heap, chain, code, heap.TypeOf(address)) is { } ending ? $"it goes with the object that has it when {ending} runs" : "it holds only a few items, which are large"));
                }
            }
            catch (Exception ex) when (DumpOrigin.IsDamage(ex))
            {
                // The code cannot be read where the metadata that the dump has of it is damaged.
                AddNotTold(address, types.Select(static t => CodeTarget.FileName(t.Module)));
            }
        }

        return (findings, [.. missing.Distinct(StringComparer.OrdinalIgnoreCase)], notTold, largest);

        // The number of changes of a collection that counts them shows already that items left it.
        void AddNotTold(ulong address, IEnumerable<string> files)
        {
            if (!counted.Contains(address) && IsLargeByItems(context, address))
            {
                missing.AddRange(files);
                notTold++;
            }
        }
    }

    /// <summary>Whether objects of a type are collections of .NET that keep what is added to them, not a part of one.</summary>
    public static bool IsCollection(ClrType? type) => type is { IsArray: false, DisplayName: { } name } && !name.Contains('+') && Array.Exists(Kinds, k => name.StartsWith(k, StringComparison.Ordinal));

    private static ClrType? TypeWith(HeapGraph heap, HeapHolder holder, ulong address) =>
        holder.Referrer == 0 ? heap.StaticFieldOf(holder.Field)?.Type : heap.FieldTo(holder.Referrer, address)?.ContainingType;

    // A table of a few large items has a key that is limited, such as a supplier: its items are what is large.
    private static bool IsLargeByItems(RuleContext context, ulong address) => CountOf(context, address) is not < HeapGraph.MinContainerItems;

    // What a variable of an async method that has not returned holds goes when it does; Main's lives as long as the program.
    private static bool IsInProgress(HeapGraph heap, RootChain chain) =>
        Enumerable.Range(1, chain.Path.Count - 1).Any(i => ProgramPlace.Of(heap, chain.Path[i - 1], chain.Path[i]) is { Subject: { Kind: SubjectKind.Method, Id: var method } } && !ThreadTable.IsEntryPointName(method[(method.LastIndexOf('.') + 1)..]));

    // A collection goes with the object that has it, when code puts another one in that one's place, or takes that one out
    // of a collection: the method that does. A state that is made anew for each change keeps the immutable collections of
    // the one before.
    private static string? EndedBy(HeapGraph heap, RootChain chain, ItemCode code, string type)
    {
        if (type.StartsWith("System.Collections.Immutable.", StringComparison.Ordinal))
        {
            return null;
        }

        IEnumerable<string> around = Enumerable.Range(1, chain.Path.Count - 1).SkipLast(1).Select(i => heap.FieldId(chain.Path[i - 1], chain.Path[i])).OfType<string>()
            .Concat(chain.Path.Count > 1 && chain.Root.IsField ? [chain.Root.Name] : []);
        return around.Where(ProgramPlace.IsProgramField).Distinct(StringComparer.Ordinal).Select(code.RenewedBy).FirstOrDefault(static m => m is not null);
    }

    private static long? CountOf(RuleContext context, ulong address) =>
        new CollectionReader(context.Runtime.Heap).Read(address, context.Heap.GetObject(address).Type!, ComputedValue.Count) is { Form: ValueForm.Integer, Bits: var count } ? (long)count : null;

    private static Finding Report(RuleContext context, HeapGraph heap, ulong address, long bytes, ProgramPlace place, RootChain chain, ItemUse use)
    {
        string typeName = heap.TypeOf(address);
        string pathId = context.AddEvidence(heap.DescribePath(chain.Root, chain.Path, $"How {chain.Root.Name} reaches the {ShortName(typeName)}"));
        string? countId = CountOf(context, address) is { } count
            ? context.AddEvidence(new CounterEvidence { Title = $"Items of {place.Name}", Name = "collection-items", Value = count, Unit = CounterUnit.Count })
            : null;
        string bytesId = context.AddEvidence(RetainedBytes(bytes, place.Name));
        return context.CreateFinding(
            FindingRole.Cause,
            SeverityOf(bytes, heap.LiveBytes),
            GivenStackGaps(Confidence.Medium, heap.UnscannedStacks),
            arguments:
            [
                new MessageArgument { Text = place.Name, EvidenceId = pathId },
                new MessageArgument { Text = use.AddedBy[0], EvidenceId = countId ?? pathId },
                new MessageArgument { Text = Bytes(bytes), ExactText = ExactBytes(bytes), EvidenceId = bytesId },
                .. use.Unused.IsEmpty ? [] : new[] { new MessageArgument { Text = use.Unused[0], EvidenceId = pathId } },
            ],
            subjects: [place.Subject, .. FieldSubjects(null, chain.Root).Where(s => s != place.Subject), Subject.Method(use.AddedBy[0]), .. use.Unused.Take(1).Select(Subject.Method), .. ProgramPlace.TypeIn(typeName, place)],
            evidenceIds: [pathId, .. countId is null ? [] : new[] { countId }, bytesId, .. StackGapEvidence(context, heap)],
            messageFormat: use.Unused.IsEmpty ? ByAnyCode : ByUnusedCode,
            doubt: DoubtGivenStackGaps("One dump cannot show how fast the collection grows, or whether its keys have a limit, such as one for each customer.", heap.UnscannedStacks));
    }
}
