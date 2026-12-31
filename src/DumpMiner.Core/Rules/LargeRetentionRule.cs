// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0102: one root keeps a large part of the live heap alive by itself.</summary>
internal sealed class LargeRetentionRule : IRule
{
    private const int MaxDescent = 8;

    // A child that keeps at least this share of the root's memory, in percent, is where the memory is.
    private const int HolderPercent = 80;

    private const string UnnamedField = "a static field that the dump does not name";

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0102",
        Title = "Memory held by one root",
        Problem = "large-retention",
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports a static field, thread-static field or GC handle that by itself keeps at least 16 MiB and 10% of the live managed heap "
            + "alive, and the field inside it that holds most of that memory. A thread-static field counts what its values on all "
            + "threads keep alive. The size is the root's retained size: "
            + "exactly the bytes that only this root keeps alive, from the heap's dominator tree. Memory that several "
            + "roots share is not attributed to any of them. A large cache can be intended, so the finding is "
            + "information, not a diagnosis. Memory that a memory-leak or memory-growth finding already names by the "
            + "field that holds it is not reported again: the check cites that finding instead. At most 5 findings, "
            + "largest first. When no such root holds that much, but more than half of the live heap is held from threads' "
            + "stacks or by several roots together, the check says what holds it, without a finding. Memory of that size that nothing "
            + "uses is a finding with medium confidence and names its cause: a collection that has room for at least 8 times what it "
            + "holds, a value of an AsyncLocal that work still carries which an earlier operation started, an exception kept in a "
            + "field, or one part of a document whose parent leads to the rest.",
        MessageFormat = CompositeFormat.Parse("{0} keeps {1} alive, {2} of the live heap, through {3}; the type with the most bytes is {4}."),
        OtherMessageFormats = NeedlessRetention.Formats,
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        HeapGraph heap = context.Heap;
        long threshold = SignificantBytes(heap.LiveBytes);
        Dictionary<string, string> reportedBy = new(StringComparer.Ordinal);
        Dictionary<ulong, string> reportedObjects = [];
        foreach (Finding prior in context.PriorFindings.Where(static f => f.Problem is MemoryLeak or MemoryGrowth))
        {
            foreach (Subject field in prior.Subjects.Where(static s => s.Kind == SubjectKind.Field))
            {
                reportedBy.TryAdd(field.Id, prior.Id);
            }

            foreach (ulong holder in HoldersOf(context, prior))
            {
                reportedObjects.TryAdd(holder, prior.Id);
            }
        }

        HashSet<string> named = context.PriorFindings.Where(static f => f.Problem is MemoryLeak or MemoryGrowth).SelectMany(static f => f.Subjects).Select(static s => s.Id).ToHashSet(StringComparer.Ordinal);
        HeapDominators dominators = context.Dominators;
        ReferenceGraph graph = dominators.Graph;
        List<RootRetention> large = [];
        Dictionary<string, RootRetention> threadStatics = new(StringComparer.Ordinal);
        long unnamed = 0;
        for (int node = ReferenceGraph.VirtualRoot + 1; node < graph.FirstObject; node++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (graph.Root(node) is not { Kind: RootKind.StaticField or RootKind.ThreadStatic or RootKind.Handle } root)
            {
                continue;
            }

            var retention = new RootRetention([node], new HeapRoot(root.Kind, root.Name, root.Object), root.Name, dominators.Retained(node));
            if (heap.IsStaticStorage(root))
            {
                large.AddRange(OfUnnamedFields(dominators, node, retention.Root, threshold));
            }
            else if (root.Kind == RootKind.ThreadStatic)
            {
                // A thread-static field holds a value on each thread: what the field keeps alive is the sum, and the
                // largest value stands for it.
                threadStatics[root.Name] = !threadStatics.TryGetValue(root.Name, out RootRetention? other) ? retention
                    : dominators.Retained(other.Nodes[0]) >= retention.Bytes ? other with { Nodes = [.. other.Nodes, node], Bytes = other.Bytes + retention.Bytes }
                    : retention with { Nodes = [node, .. other.Nodes], Bytes = other.Bytes + retention.Bytes };
            }
            else if (retention.Bytes >= threshold)
            {
                large.Add(retention);
            }
            else if (root.Kind == RootKind.Handle && heap.GetObject(root.Object).Type?.DisplayName == "System.Object[]")
            {
                unnamed += retention.Bytes;
            }
        }

        large.AddRange(threadStatics.Values.Where(r => r.Bytes >= threshold));
        List<(int Node, Finding Finding)> needless = NeedlessRetention.Find(context, threshold, named, cancellationToken);
        List<Finding> findings = [.. needless.Select(static n => n.Finding)];
        List<string> notes = [];
        List<string> exactNotes = [];
        List<string> cited = [];
        foreach (RootRetention retention in large.OrderByDescending(static l => l.Bytes))
        {
            (IReadOnlyList<int> nodes, _, string name, long bytes) = retention;
            int node = nodes[0];
            Holder holder = FindHolder(heap, dominators, node, name, dominators.Retained(node));
            string? holdingField = holder.Collection ?? holder.Field ?? (holder.RootIsContainer ? name : null);
            string? findingId = (holdingField is null ? null : reportedBy.GetValueOrDefault(holdingField))
                ?? holder.Path.Select(held => reportedObjects.GetValueOrDefault(held)).FirstOrDefault(static id => id is not null);
            if (findingId is not null)
            {
                string through = holdingField is null || holdingField == name ? "" : $" through {holdingField}";
                notes.Add(string.Create(CultureInfo.InvariantCulture, $"{AtStart(name)} keeps {Bytes(bytes)} alive by itself{through}, which {findingId} already reports."));
                exactNotes.Add(string.Create(CultureInfo.InvariantCulture, $"{AtStart(name)} keeps {ExactBytes(bytes)} alive by itself{through}, which {findingId} already reports."));
                if (!cited.Contains(findingId))
                {
                    cited.Add(findingId);
                }
            }
            else if (findings.Count < MaxFindings && !needless.Any(n => IsMostOf(dominators, n.Node, node)))
            {
                findings.Add(Report(context, heap, dominators, retention, holder));
            }
        }

        if (findings.Count > 0 || cited.Count > 0)
        {
            return new Detected(findings) { ReportedBy = cited, Note = cited.Count > 0 ? string.Join(" ", notes) : null, ExactNote = cited.Count > 0 ? string.Join(" ", exactNotes) : null };
        }

        // The values of one thread-static field, on all threads, may be among these.
        if (unnamed >= threshold && StaticStorage.Of(context.Runtime).FilesOfThreadStatics is { Count: > 0 } files)
        {
            string NotTold(Func<long, string> size) =>
                $"GC handles to arrays keep {size(unnamed)} alive together. A thread of this runtime keeps the values of its thread-static fields in such arrays, but neither the dump nor this machine has the code of "
                + $"{RuleSupport.List(files)}, which would show whether they are those of one field.";
            return new Inconclusive(OutcomeReason.ImageNotFound, NotTold(Bytes)) { ExactReason = NotTold(ExactBytes) };
        }

        string NoneLarge(Func<long, string> size) => $"No static field, thread-static field or GC handle keeps {size(threshold)} alive by itself ({SignificantBytesReason(heap.LiveBytes, size: size)}).";
        if (LargestHolding.Find(heap, dominators, threshold, cancellationToken) is not { } holding)
        {
            return new RuledOut(NoneLarge(Bytes)) { ExactReason = NoneLarge(ExactBytes) };
        }

        // What several roots reach has no owner whose field could name it, but the way from any of them does.
        ProgramPlace? place = null;
        if (holding.Field is null)
        {
            using var holders = new HeapHolders(heap, dominators, cancellationToken);
            place = (holders.ChainTo(holding.Example) is { } chain ? ProgramPlace.On(heap, chain) : null) ?? holders.PlaceNear(holding.Example, cancellationToken);
        }

        string Held(Func<long, string> size) => MostOfTheHeap(holding, place, heap.LiveBytes, size);
        return new RuledOut($"{NoneLarge(Bytes)} {Held(Bytes)}")
        {
            ExactReason = $"{NoneLarge(ExactBytes)} {Held(ExactBytes)}",
            Notable = Held(Bytes),
            Subjects =
            [
                .. new[] { holding.Container, holding.Field }.OfType<string>().Select(static f => Subject.Field(f)),
                .. place is null ? [] : new[] { place.Subject },
                Subject.Type(holding.Type),
            ],
        };
    }

    // Work in progress holds its memory from a thread's stack, and what several roots share no root holds alone. Neither
    // is a problem that one dump shows, but a reader who is told only that nothing was found would not look there.
    private static string MostOfTheHeap(LargestHolding holding, ProgramPlace? place, long liveBytes, Func<long, string> size)
    {
        string where = holding switch
        {
            { Field: { } field, Container: { } container } => $", which {container} holds through {field}",
            { Field: { } field } => $", held through {field}",
            _ when place is not null => $", held through {place.Name}",
            { Root: RootKind.Stack } => ", held by a thread's stack",
            { Root: RootKind.FinalizerQueue } => ", held by the finalization queue",
            _ => string.Empty,
        };
        bool one = holding.Objects == 1;
        string what = one ? $"one {holding.Type} object" : $"{Count(holding.Objects)} {holding.Type} objects";
        string below = holding.OwnBytes == holding.Bytes ? string.Empty : one ? " and what it alone keeps alive" : " and what they alone keep alive";
        string growth = holding.Field is null && place is null ? string.Empty : " Only a comparison with a later dump shows whether that grows.";
        return $"Most of the live heap, {size(holding.Bytes)} of {size(liveBytes)}, is {what}{below}{where}.{growth}";
    }

    // Where the runtime keeps static fields, the dump names most of the fields, and these are roots of their own. What its
    // other places hold hangs from the storage: each of those is a field of a generic class before .NET 9, or of a type
    // that the dump lacks. Too little for each may still be much together.
    private static IEnumerable<RootRetention> OfUnnamedFields(HeapDominators dominators, int storage, HeapRoot root, long threshold)
    {
        ReferenceGraph graph = dominators.Graph;
        int found = 0;
        foreach (int held in dominators.Index.DominatedSuccessors(graph.Graph.Successors(storage)[0]))
        {
            if (dominators.Retained(held) is var bytes && bytes >= threshold)
            {
                found++;

                // The runtime also keeps interned strings and the objects of reflection there.
                string? type = graph.Type(held)?.DisplayName;
                bool isField = type is not ("System.String" or "System.RuntimeType") && type?.StartsWith("System.Reflection.", StringComparison.Ordinal) != true;
                yield return new RootRetention([held], root, isField ? UnnamedField : root.Name, bytes);
            }
        }

        if (found == 0 && dominators.Retained(storage) is var all && all >= threshold)
        {
            yield return new RootRetention([storage], root, root.Name, all);
        }
    }

    // The objects that a finding on what grows or leaks is about, for a field that the dump does not name: the collection
    // that its path ends at, or the events and other delegates on the way to an object that leaks.
    private static IEnumerable<ulong> HoldersOf(RuleContext context, Finding finding) =>
        finding.EvidenceIds.Select(context.EvidenceOf).OfType<ObjectPathEvidence>()
            .SelectMany(path => finding.Problem == MemoryGrowth ? path.Steps.TakeLast(1) : path.Steps)
            .Select(static step => Hex.ParseAddress(step.Address))
            .Where(address => finding.Problem == MemoryGrowth || (context.Heap.GetObject(address).Type is { } type && ClrDelegates.IsDelegate(type)));

    private static string AtStart(string name) => name == UnnamedField ? string.Concat(char.ToUpperInvariant(name[0]).ToString(), name.AsSpan(1)) : name;

    // Whether a finding on one holder already says what most of a root's memory is.
    private static bool IsMostOf(HeapDominators dominators, int holder, int rootNode)
    {
        int node = holder;
        while (node != rootNode && dominators.Graph.IsObject(node))
        {
            node = dominators.Index.Dominator(node);
        }

        return node == rootNode && dominators.Retained(holder) * 100 >= dominators.Retained(rootNode) * HolderPercent;
    }

    // Descends the dominator tree from the root's object, through the field that holds most of the root's memory, down
    // to the first collection, array or delegate, or to where the memory splits between several children.
    private static Holder FindHolder(HeapGraph heap, HeapDominators dominators, int rootNode, string rootName, long rootBytes)
    {
        ReferenceGraph graph = dominators.Graph;
        int current = graph.IsObject(rootNode) ? rootNode : graph.Graph.Successors(rootNode)[0];
        List<ulong> path = [graph.Address(current)];
        string? field = null;
        bool rootIsContainer = graph.Type(current) is { } rootType && heap.IsContainer(rootType);
        string? collection = null;
        for (int depth = 0; depth < MaxDescent; depth++)
        {
            collection ??= NothingTakenOut.IsCollection(graph.Type(current)) ? field ?? rootName : null;

            // The parts of a StringBuilder are a chain of others, whose fields say nothing to a reader.
            if (graph.Type(current) is not { ContainsPointers: true } type || heap.IsContainer(type) || type.DisplayName == "System.Text.StringBuilder")
            {
                break;
            }

            (int Node, long Bytes) largest = default;
            foreach (int child in dominators.Index.DominatedSuccessors(current))
            {
                if (dominators.Retained(child) is var bytes && bytes > largest.Bytes)
                {
                    largest = (child, bytes);
                }
            }

            if (largest.Bytes * 100 < rootBytes * HolderPercent || heap.FieldId(graph.Address(current), graph.Address(largest.Node)) is not { } childField)
            {
                break;
            }

            field = childField;
            current = largest.Node;
            path.Add(graph.Address(current));
        }

        return new Holder(field, path, rootIsContainer, collection);
    }

    // The type with the most bytes among the objects the roots alone keep alive.
    internal static ClrType? DominantType(HeapDominators dominators, IReadOnlyList<int> rootNodes)
    {
        ReferenceGraph graph = dominators.Graph;
        long[] bytes = new long[graph.Types.Count];
        foreach (int rootNode in rootNodes)
        {
            dominators.Index.VisitDominated(rootNode, node =>
            {
                if (graph.TypeNumber(node) is >= 0 and var type)
                {
                    bytes[type] += graph.Size(node);
                }
            });
        }

        int dominant = -1;
        for (int type = 0; type < bytes.Length; type++)
        {
            if (bytes[type] > (dominant < 0 ? 0 : bytes[dominant]))
            {
                dominant = type;
            }
        }

        return dominant >= 0 ? graph.Types[dominant] : null;
    }

    private static Finding Report(RuleContext context, HeapGraph heap, HeapDominators dominators, RootRetention retention, Holder holder)
    {
        (IReadOnlyList<int> rootNodes, HeapRoot root, string name, long bytes) = retention;
        string through = holder.Field ?? heap.GetObject(holder.Path[0]).Type?.DisplayName ?? HeapGraph.UnknownType;
        string share = string.Create(CultureInfo.InvariantCulture, $"{Percent(bytes, heap.LiveBytes)}%");
        string? dominant = DominantType(dominators, rootNodes)?.DisplayName;
        string threads = rootNodes.Count > 1 ? string.Create(CultureInfo.InvariantCulture, $", on {rootNodes.Count} threads") : string.Empty;

        string pathId = context.AddEvidence(heap.DescribePath(root, holder.Path[0] == root.Object ? holder.Path : [root.Object, .. holder.Path], $"Where {name} keeps its memory{(rootNodes.Count > 1 ? " on the thread that holds the most" : "")}"));
        CounterEvidence retained = RetainedBytes(bytes, name == UnnamedField ? "one static field" : name, exact: true);
        string bytesId = context.AddEvidence(retained with { Title = retained.Title + threads, ExactTitle = retained.ExactTitle + threads });
        string shareId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{share} of the live managed heap's {Bytes(heap.LiveBytes)}",
            ExactTitle = $"{share} of the live managed heap's {ExactBytes(heap.LiveBytes)}",
            Name = "share-of-live-heap",
            Value = Percent(bytes, heap.LiveBytes),
            Unit = CounterUnit.Percent,
        });

        return context.CreateFinding(
            FindingRole.Info,
            Severity.Info,
            GivenStackGaps(Confidence.High, heap.UnscannedStacks),
            arguments:
            [
                new MessageArgument { Text = AtStart(name), EvidenceId = pathId },
                new MessageArgument { Text = Bytes(bytes), ExactText = ExactBytes(bytes), EvidenceId = bytesId },
                new MessageArgument { Text = share, EvidenceId = shareId },
                new MessageArgument { Text = through, EvidenceId = pathId },
                new MessageArgument { Text = dominant ?? HeapGraph.UnknownType, EvidenceId = bytesId },
            ],
            subjects: [.. FieldSubjects(holder.Field, root), .. new[] { holder.Field is null ? through : null, dominant }.OfType<string>().Where(static t => t != HeapGraph.UnknownType).Distinct().Select(Subject.Type)],
            evidenceIds: [pathId, bytesId, shareId, .. StackGapEvidence(context, heap)],
            doubt: DoubtGivenStackGaps(null, heap.UnscannedStacks));
    }

    /// <param name="Nodes">
    /// The root's graph nodes: one, or one per thread for a thread-static field, the largest first. The object itself where
    /// the dump does not name the static field that holds it.
    /// </param>
    /// <param name="Root">The root, or for a thread-static field the value that retains the most.</param>
    /// <param name="Name">What the finding calls the root.</param>
    /// <param name="Bytes">What the root alone keeps alive, summed over its nodes.</param>
    private sealed record RootRetention(IReadOnlyList<int> Nodes, HeapRoot Root, string Name, long Bytes);

    /// <param name="Field">The field inside the root that holds most of its memory; null when the root object itself does.</param>
    /// <param name="Path">The objects from the root object to the holder.</param>
    /// <param name="RootIsContainer">The root object is itself a collection, array or delegate, which the root's field holds.</param>
    /// <param name="Collection">The field that holds the first collection on the way, also one whose own parts have fields; null without one.</param>
    private readonly record struct Holder(string? Field, IReadOnlyList<ulong> Path, bool RootIsContainer, string? Collection);
}
