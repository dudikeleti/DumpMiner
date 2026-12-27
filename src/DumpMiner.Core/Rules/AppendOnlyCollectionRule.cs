// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0101: a large collection that nothing was ever removed from, the shape of a cache without eviction.</summary>
internal sealed class AppendOnlyCollectionRule : IRule
{
    // The item type is the most common type among this many items.
    private const int ItemSample = 10_000;

    // Fewer entries tell too little of whether their keys repeat.
    private const int MinKeys = 100;

    private const string ChangeTrackerNamespace = "Microsoft.EntityFrameworkCore.ChangeTracking.Internal.";

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0101",
        Title = "Collection that only grows",
        Problem = MemoryGrowth,
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Libraries = ["Microsoft.EntityFrameworkCore.dll"],
        Description =
            "Reports a List, Dictionary, HashSet, Queue, Stack, LinkedList, PriorityQueue or sorted collection that keeps a "
            + "large part of the live heap alive (at least 16 MiB and 10%) and that nothing was ever removed from: its "
            + "modification counter equals its count, so every change added one item. That is the shape of a cache without "
            + "eviction or a registry that is never cleaned. Also reports a Dictionary, ConcurrentDictionary or HashSet of "
            + "that size, whether or not anything was removed from it, whose entries no look-up finds again: most of its keys "
            + "have the same content as another one, so they are compared by reference, or a key equals only itself and "
            + "nothing but the table still references it. Three more structures of that size only grow: 10,000 or more objects that "
            + "each reference the one before them, a StringBuilder that is only appended to, and, whatever its size, a table with 1,000 or more "
            + "TaskCompletionSource objects that nobody completed and whose tasks nothing awaits. A collection that does not count its "
            + "changes, such as a ConcurrentDictionary, an immutable collection or a DataTable, is reported at that size when the program's IL has "
            + "code that adds to it from time to time and none that takes anything out of it, or none that anything calls. A collection in a field that a "
            + "method gives another one from time to time, as a cache of two generations does, starts again each time and is "
            + "only mentioned. When other collections hold the same items, as the index and the list of a "
            + "least-recently-used cache do, neither keeps them alive alone: the finding then names them and counts what "
            + "they keep alive together, leaving out references from threads' stacks, which hold an object only while a "
            + "method uses it. A collection that only a thread's stack holds is work in progress and is skipped, "
            + "and so are the maps of Entity Framework Core's change tracker: they grow as long as their context lives, "
            + "and DM0108 reports a context that lives too long. A collection that a memory-leak finding already names as "
            + "what its objects are subscribed to is not reported again: the check cites that finding instead. "
            + "Medium confidence: a collection whose keys are limited, such as one entry per customer, stops growing on "
            + "its own, and a single dump cannot show how fast it grows. At most 5 findings, largest first.",
        MessageFormat = CompositeFormat.Parse("Nothing was ever removed from {0}: it holds all {1} items added to it, most often {2}, and keeps at least {3} alive."),
        OtherMessageFormats = [WithCoHolder, WithCoHolders, WithEqualKeys, WithLostKeys, GrowingStructures.Chain, GrowingStructures.Chains, GrowingStructures.Text, GrowingStructures.Unanswered, NothingTakenOut.ByAnyCode, NothingTakenOut.ByUnusedCode],
    };

    /// <summary>For a collection whose items another collection also holds, so that neither keeps them alive alone.</summary>
    private static readonly CompositeFormat WithCoHolder = CompositeFormat.Parse(
        "Nothing was ever removed from {0}: it holds all {1} items added to it, most often {2}, and with {3}, which also holds them, keeps at least {4} alive.");

    /// <summary>For a collection whose items several other collections also hold.</summary>
    private static readonly CompositeFormat WithCoHolders = CompositeFormat.Parse(
        "Nothing was ever removed from {0}: it holds all {1} items added to it, most often {2}, and with {3} and {4} more collections that also hold them, keeps at least {5} alive.");

    private static readonly CompositeFormat WithEqualKeys = CompositeFormat.Parse(
        "{0} holds {1} entries, but their {2} keys have only {3} different contents: a new key never matches an earlier one, so entries pile up that no look-up finds again, and they keep at least {4} alive.");

    private static readonly CompositeFormat WithLostKeys = CompositeFormat.Parse(
        "{0} holds {1} entries that no look-up can find: a {2} key equals only itself, and nothing but the table references the keys. The entries keep at least {3} alive.");

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        HeapGraph heap = context.Heap;
        long threshold = SignificantBytes(heap.LiveBytes);
        List<HeapCollection> unchanged = [.. heap.Collections.Where(static c => c.History.NothingRemoved && !c.Root.IsPassing)];
        List<HeapCollection> nothingRemoved = [.. unchanged.Where(c => !IsReadOnly(heap, c, out _))];
        List<HeapCollection> appendOnly = [.. nothingRemoved.Where(c => !InChangeTracker(heap, c))];
        List<Finding> unmatched = WithoutMatches(context, heap, threshold, cancellationToken, out HashSet<ulong> named);
        unmatched.AddRange(GrowingStructures.Find(context, threshold, named, cancellationToken).Take(MaxFindings - unmatched.Count));
        List<Growth> growing = appendOnly.Count == 0 ? [] : [.. Growing(context, heap, appendOnly, threshold, cancellationToken).Where(g => !named.Contains(g.Collection.Address))];
        (List<Replaced> replaced, growing) = Replaced.Part(context, heap, growing);
        HashSet<ulong> known = [.. named, .. growing.Select(static g => g.Collection.Address), .. growing.SelectMany(static g => g.CoHolders).Select(static c => c.Address), .. replaced.Select(static r => r.Growth.Collection.Address)];
        (List<Finding> kept, string[] missingFiles, int notRead, NotGrowing? other) = NothingTakenOut.Find(context, threshold, known, MaxFindings - unmatched.Count, cancellationToken);
        unmatched.AddRange(kept);
        string? notTold = null;
        if (growing.Select(g => IsReadOnly(heap, g.Collection, out string? file) ? null : file).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray() is { Length: > 0 } files)
        {
            int all = growing.Count;
            growing = [.. growing.Where(g => !IsReadOnly(heap, g.Collection, out string? file) && file is null)];
            int left = all - growing.Count;
            notTold = $"Nothing was ever removed from {(left == 1 ? "a collection that keeps" : $"{Count(left)} collections that each keep")} at least {Bytes(threshold)} alive, but neither the dump nor this machine has the code of "
                + $"{RuleSupport.List(files)}, whose names would show whether anything can be added to {(left == 1 ? "it" : "them")}.";
        }

        if (notRead > 0)
        {
            notTold = (notTold is null ? "" : $"{notTold} ") + $"{(notRead == 1 ? "A collection that does not count its changes keeps" : $"{Count(notRead)} collections that do not count their changes each keep")} at least {Bytes(threshold)} alive, "
                + $"but neither the dump nor this machine has the code of {RuleSupport.List(missingFiles)}, which would show whether anything is taken out of {(notRead == 1 ? "it" : "them")}.";
        }

        if (growing.Count == 0 && unmatched.Count == 0)
        {
            if (notTold is not null)
            {
                return new Inconclusive(OutcomeReason.ImageNotFound, notTold);
            }

            if (replaced is [var again, ..])
            {
                string StartsAgain(Func<long, string> size) =>
                    $"{again.Name} holds {Count(again.Growth.Collection.History.Count)} items and keeps {size(again.Growth.Bytes)} alive, and nothing was removed from it, but {again.Method} puts another collection in its place, so it does not only grow.";
                return new RuledOut(StartsAgain(Bytes)) { ExactReason = StartsAgain(ExactBytes), Notable = StartsAgain(Bytes), Subjects = [Subject.Field(again.Name), Subject.Method(again.Method)] };
            }

            string NoneGrows(Func<long, string> size)
            {
                string counted = appendOnly.Count > 0
                    ? $"{Count(appendOnly.Count)} {(appendOnly.Count == 1 ? "collection" : "collections")} never had an item removed, but none keeps {size(threshold)} alive, alone or with the other collections that hold its items ({SignificantBytesReason(heap.LiveBytes, size: size)})."
                    : nothingRemoved.Count > 0
                    ? $"The only {(nothingRemoved.Count == 1 ? "collection" : $"{Count(nothingRemoved.Count)} collections")} that never had an item removed {(nothingRemoved.Count == 1 ? "is a map" : "are maps")} of Entity Framework Core's change tracker, which DM0108 checks through the context."
                    : $"Every collection with {Count(HeapGraph.MinContainerItems)} or more items that counts its changes has a modification counter different from its item count{(unchanged.Count > 0 ? " or is the read-only list of a collection expression" : null)}.";
                return other is null ? counted : $"{counted} {other.Name} keeps {size(other.Bytes)} alive, but {other.Reason}.";
            }

            return new RuledOut(NoneGrows(Bytes)) { ExactReason = NoneGrows(ExactBytes) };
        }

        // A collection that a larger finding names as holding the same items is not reported again, nor one that a leak
        // names as the list its objects are subscribed to.
        Dictionary<string, string> leaks = new(StringComparer.Ordinal);
        foreach (Finding leak in context.PriorFindings.Where(static f => f.Problem == MemoryLeak))
        {
            foreach (Subject field in leak.Subjects.Where(static s => s.Kind == SubjectKind.Field))
            {
                leaks.TryAdd(field.Id, leak.Id);
            }
        }

        List<Growth> reported = [];
        List<string> notes = notTold is null ? [] : [notTold];
        List<string> cited = [];
        foreach (Growth growth in growing.OrderByDescending(static g => g.Bytes))
        {
            string? field = Describe(heap, growth.Collection).Field ?? (growth.Collection.Root.IsField ? growth.Collection.Root.Name : null);
            if (field is not null && leaks.TryGetValue(field, out string? leak))
            {
                notes.Add($"Nothing was ever removed from {field}, which {leak} already reports.");
                cited.Add(leak);
                continue;
            }

            if (unmatched.Count + reported.Count >= MaxFindings || !named.Add(growth.Collection.Address))
            {
                continue;
            }

            named.UnionWith(growth.CoHolders.Select(static c => c.Address));
            reported.Add(growth);
        }

        return new Detected([.. unmatched, .. reported.Select(g => Report(context, heap, g))]) { ReportedBy = [.. cited.Distinct()], Note = notes.Count > 0 ? string.Join(" ", notes.Distinct()) : null };
    }

    // The tables in which most keys have the same content as another one, the one that keeps the most alive first.
    private static List<Finding> WithoutMatches(RuleContext context, HeapGraph heap, long threshold, CancellationToken cancellationToken, out HashSet<ulong> named)
    {
        HeapDominators dominators = context.Dominators;
        var collections = new CollectionReader(context.Runtime.Heap);
        IEnumerable<ClrObject> tables = heap.Collections
            .Where(static c => c is { Layout.Kind: CollectionKind.Dictionary or CollectionKind.HashSet, Root.IsPassing: false })
            .Select(c => heap.GetObject(c.Address))
            .Concat(context.Instances.Of(InstanceKind.ConcurrentDictionary));
        named = [];
        List<Finding> findings = [];
        HeapHolders? holders = null;
        try
        {
            foreach ((ClrObject table, long bytes) in tables
                .Select(t => (Table: t, Node: dominators.Graph.NodeOf(t.Address)))
                .Where(static t => t.Node >= 0)
                .Select(t => (t.Table, Bytes: dominators.Retained(t.Node)))
                .Where(t => t.Bytes >= threshold)
                .OrderByDescending(static t => t.Bytes))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (findings.Count < MaxFindings && collections.Read(table.Address, table.Type!, ComputedValue.Count) is { Form: ValueForm.Integer } count && (long)count.Bits >= MinKeys &&
                    KeyContents.Read(heap, dominators, table) is { } keys && (keys.Contents * 2 <= keys.Keys || (keys.ByReference && HasValues(table.Type!))) &&
                    (holders ??= new HeapHolders(heap, dominators, cancellationToken)).ChainTo(table.Address) is { Root.IsPassing: false } chain)
                {
                    named.Add(table.Address);
                    findings.Add(ReportLostKeys(context, heap, table, (long)count.Bits, bytes, keys, chain));
                }
            }
        }
        finally
        {
            holders?.Dispose();
        }

        return findings;
    }

    // A set of objects, also one made of a dictionary with values that say nothing, is there to go through.
    private static bool HasValues(ClrType table) =>
        table.DisplayName is { } name && !name.StartsWith("System.Collections.Generic.HashSet<", StringComparison.Ordinal) &&
        !name.EndsWith(", System.Byte>", StringComparison.Ordinal) && !name.EndsWith(", System.Boolean>", StringComparison.Ordinal) && !name.EndsWith(", System.Object>", StringComparison.Ordinal);

    private static Finding ReportLostKeys(RuleContext context, HeapGraph heap, ClrObject table, long count, long bytes, KeyContents keys, RootChain chain)
    {
        ProgramPlace? place = ProgramPlace.On(heap, chain);
        string typeName = table.Type!.DisplayName!;
        string name = ProgramPlace.NameOf(typeName, place, chain.Root);
        string pathId = context.AddEvidence(heap.DescribePath(chain.Root, chain.Path, $"How {chain.Root.Name} reaches the {ShortName(typeName)}"));
        string countId = context.AddEvidence(new CounterEvidence { Title = $"Entries of {name}", Name = "collection-items", Value = count, Unit = CounterUnit.Count });
        int? contents = keys.Contents * 2 <= keys.Keys ? keys.Contents : null;
        string read = keys.Keys < count ? $"the first {Count(keys.Keys)} keys that were read" : "its keys";
        string contentsId = context.AddEvidence(contents is { } different
            ? new CounterEvidence { Title = $"Different contents of {read}, each with all that it consists of", Name = "distinct-key-contents", Value = different, Unit = CounterUnit.Count }
            : new CounterEvidence { Title = $"Keys read, nearly all of which nothing but the table references; {ShortName(keys.Type)} has no Equals method of its own", Name = "keys-referenced-only-by-table", Value = keys.Keys, Unit = CounterUnit.Count });
        string bytesId = context.AddEvidence(RetainedBytes(bytes, name));
        return context.CreateFinding(
            FindingRole.Cause,
            SeverityOf(bytes, heap.LiveBytes),
            GivenStackGaps(Confidence.Medium, heap.UnscannedStacks),
            arguments:
            [
                new MessageArgument { Text = name, EvidenceId = pathId },
                new MessageArgument { Text = Count(count), EvidenceId = countId },
                new MessageArgument { Text = keys.Type, EvidenceId = contentsId },
                .. contents is null ? [] : new[] { new MessageArgument { Text = Count(contents.Value), EvidenceId = contentsId } },
                new MessageArgument { Text = Bytes(bytes), ExactText = ExactBytes(bytes), EvidenceId = bytesId },
            ],
            subjects: [.. place is null ? [] : new[] { place.Subject }, .. FieldSubjects(null, chain.Root).Where(s => s != place?.Subject), Subject.Type(keys.Type), .. ProgramPlace.TypeIn(typeName, place)],
            evidenceIds: [pathId, countId, contentsId, bytesId, .. StackGapEvidence(context, heap)],
            messageFormat: contents is null ? WithLostKeys : WithEqualKeys,
            doubt: DoubtGivenStackGaps("One dump cannot show whether the program looks its entries up by key, or only goes through all of them.", heap.UnscannedStacks));
    }

    // Entity Framework Core's change tracker keeps every entity a context tracks in maps that only grow while the context
    // lives: what grows is the context's life, which DM0108 reports, not a collection the program can bound.
    // The compiler wraps the list that it fills for a collection expression, such as [.. items] for an IReadOnlyList<T>, in a
    // class of its own, and nothing else ever gets that list.
    // Without its name, any class around nothing but a list can be that one: then the file with the name is given.
    private static bool IsReadOnly(HeapGraph heap, HeapCollection collection, out string? missing)
    {
        missing = null;
        if (collection.Referrer == 0 || heap.GetObject(collection.Referrer).Type is not { } around)
        {
            return false;
        }

        missing = around is { Fields.Length: 1 } && MetadataNames.MissingFileOf(around) is { } file && MetadataNames.Implements(around, "System.Collections.IList") ? file : null;
        return around.DisplayName?.StartsWith("<>z__ReadOnly", StringComparison.Ordinal) == true;
    }

    private static bool InChangeTracker(HeapGraph heap, HeapCollection collection) =>
        collection.Referrer != 0 && heap.GetObject(collection.Referrer).Type?.DisplayName?.StartsWith(ChangeTrackerNamespace, StringComparison.Ordinal) == true;

    // What each collection keeps alive by itself comes from the dominator tree, which DM0102 shares; for one that keeps
    // too little alive alone, what it keeps alive with the other collections that hold its items comes from a walk that
    // does not enter any collection a thread's stack does not hold, nor any thread's stack: a stack holds an object only
    // while a method uses it, and one node of a linked list there, or a value left from earlier work that points to
    // one, would reach every item of the list.
    private static IEnumerable<Growth> Growing(RuleContext context, HeapGraph heap, List<HeapCollection> candidates, long threshold, CancellationToken cancellationToken)
    {
        HeapDominators dominators = context.Dominators;
        ReferenceGraph graph = dominators.Graph;
        Dictionary<int, HeapCollection> holders = [];
        foreach (HeapCollection collection in heap.Collections)
        {
            if (!collection.Root.IsPassing && graph.NodeOf(collection.Address) is >= 0 and var node)
            {
                holders.TryAdd(node, collection);
            }
        }

        JointRetention? joint = null;
        foreach (HeapCollection candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (graph.NodeOf(candidate.Address) is not (>= 0 and var node))
            {
                continue;
            }

            if (dominators.Retained(node) is var alone && alone >= threshold)
            {
                yield return new Growth(candidate, alone, []);
            }
            else if ((joint ??= JointRetention.Compute(graph.Graph, dominators.Index, graph.Size, holders.Keys, StackRoots(graph), cancellationToken)).Measure(node, threshold, cancellationToken) is { } holding)
            {
                yield return new Growth(FromOutside(candidate, node), holding.Bytes, [.. holding.CoHolders
                    .OrderByDescending(dominators.Retained)
                    .ThenBy(static n => n)
                    .Select(n => FromOutside(holders[n], n))]);
            }
        }

        // The marking may first reach a collection through the items of another, such as a linked list through the
        // nodes an index references: it is named instead by the root or field that references it from outside every
        // collection, and the root that alone leads there, if any.
        HeapCollection FromOutside(HeapCollection collection, int node)
        {
            int referrer = joint!.Referrer(node);
            if (graph.Root(referrer) is { } root)
            {
                return collection with { Root = new HeapRoot(root.Kind, root.Name, collection.Address), Referrer = 0 };
            }

            if (!graph.IsObject(referrer))
            {
                return collection;
            }

            int dominator = referrer;
            while (graph.IsObject(dominator))
            {
                dominator = dominators.Index.Dominator(dominator);
            }

            return collection with
            {
                Root = graph.Root(dominator) is { Kind: not (RootKind.Stack or RootKind.FinalizerQueue) } holder ? new HeapRoot(holder.Kind, holder.Name, holder.Object) : collection.Root,
                Referrer = graph.Address(referrer),
            };
        }
    }

    private static IEnumerable<int> StackRoots(ReferenceGraph graph) =>
        Enumerable.Range(ReferenceGraph.VirtualRoot + 1, graph.Roots.Count).Where(node => graph.Root(node)!.Kind == RootKind.Stack);

    private static Finding Report(RuleContext context, HeapGraph heap, Growth growth)
    {
        HeapCollection collection = growth.Collection;
        Held holder = Describe(heap, collection);
        ClrObject obj = heap.GetObject(collection.Address);
        string? itemType = ClrCollections.MostCommonItemType(obj, collection.Layout, ItemSample);

        ObjectPathEvidence? path = PathFromRoot(heap, collection.Root, collection.Address, $"How {collection.Root.Name} reaches the {ShortName(holder.TypeName)}");
        string? pathId = path is null ? null : context.AddEvidence(path);
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = string.Create(CultureInfo.InvariantCulture, $"{holder.Name} holds {Count(collection.History.Count)} items and its modification counter is {Count(collection.History.Version)}: every change added an item"),
            Name = "collection-items",
            Value = collection.History.Count,
            Unit = CounterUnit.Count,
        });

        List<(Held Holder, string EvidenceId)> coHolders = [];
        foreach (HeapCollection other in growth.CoHolders)
        {
            Held coHolder = Describe(heap, other);
            ObjectPathEvidence? coPath = PathFromRoot(heap, other.Root, other.Address, $"How {other.Root.Name} reaches the {ShortName(coHolder.TypeName)}, which also holds the items of {holder.Name}");
            coHolders.Add((coHolder, coPath is null ? countId : context.AddEvidence(coPath)));
        }

        CounterEvidence retained = RetainedBytes(growth.Bytes, holder.Name);
        string bytesId = context.AddEvidence(coHolders switch
        {
            [] => retained,
            [var only] => retained with
            {
                Title = $"At least {Bytes(growth.Bytes)} kept alive by {holder.Name} and {only.Holder.Name} together",
                ExactTitle = $"At least {ExactBytes(growth.Bytes)} kept alive by {holder.Name} and {only.Holder.Name} together",
            },
            [var first, ..] => retained with
            {
                Title = string.Create(CultureInfo.InvariantCulture, $"At least {Bytes(growth.Bytes)} kept alive by {holder.Name}, {first.Holder.Name} and {Count(coHolders.Count - 1)} more collections together"),
                ExactTitle = string.Create(CultureInfo.InvariantCulture, $"At least {ExactBytes(growth.Bytes)} kept alive by {holder.Name}, {first.Holder.Name} and {Count(coHolders.Count - 1)} more collections together"),
            },
        });

        List<MessageArgument> arguments =
        [
            new MessageArgument { Text = holder.Name, EvidenceId = pathId ?? countId },
            new MessageArgument { Text = Count(collection.History.Count), EvidenceId = countId },
            new MessageArgument { Text = itemType ?? HeapGraph.UnknownType, EvidenceId = pathId ?? countId },
        ];
        CompositeFormat? format = null;
        string? othersId = null;
        if (coHolders is [var largest, ..])
        {
            arguments.Add(new MessageArgument { Text = largest.Holder.Name, EvidenceId = largest.EvidenceId });
            format = WithCoHolder;
            if (coHolders.Count > 1)
            {
                othersId = context.AddEvidence(new CounterEvidence
                {
                    Title = string.Create(CultureInfo.InvariantCulture, $"{Count(coHolders.Count - 1)} more collections also hold the items of {holder.Name}: {string.Join(", ", coHolders.Skip(1).Select(static c => c.Holder.Name))}"),
                    Name = "more-co-holders",
                    Value = coHolders.Count - 1,
                    Unit = CounterUnit.Count,
                });
                arguments.Add(new MessageArgument { Text = Count(coHolders.Count - 1), EvidenceId = othersId });
                format = WithCoHolders;
            }
        }

        arguments.Add(new MessageArgument { Text = Bytes(growth.Bytes), ExactText = ExactBytes(growth.Bytes), EvidenceId = bytesId });

        return context.CreateFinding(
            FindingRole.Cause,
            SeverityOf(growth.Bytes, heap.LiveBytes),
            GivenStackGaps(Confidence.Medium, heap.UnscannedStacks),
            arguments: arguments,
            subjects:
            [
                .. SubjectsOf(holder, collection)
                    .Concat(growth.CoHolders.Zip(coHolders).SelectMany(static c => SubjectsOf(c.Second.Holder, c.First)))
                    .Distinct(),
                .. itemType is null ? [] : new[] { Subject.Type(itemType) },
            ],
            evidenceIds:
            [
                .. pathId is null ? [countId] : new[] { pathId, countId },
                .. coHolders.Select(static c => c.EvidenceId).Where(id => id != countId),
                .. othersId is null ? [] : new[] { othersId },
                bytesId,
                .. StackGapEvidence(context, heap),
            ],
            messageFormat: format,
            doubt: DoubtGivenStackGaps(
                "One dump cannot show whether the collection is meant to keep everything, as a table filled once at startup is, or how fast it grows."
                    + (growth.Missing is { } file ? $" Neither the dump nor this machine has the code of {file}, which would show whether the program puts another collection in its place from time to time." : ""),
                heap.UnscannedStacks));
    }

    // How a finding names a collection: by the field that holds it, or, when that is one of a library's or none, by the
    // place in the program that leads to it. Only without such a place by the library's field, or its type and root.
    private static Held Describe(HeapGraph heap, HeapCollection collection)
    {
        string typeName = heap.GetObject(collection.Address).Type?.DisplayName ?? HeapGraph.UnknownType;
        string? field = HolderField(heap, collection.Root, collection.Address, collection.Referrer);
        return (field is null || !ProgramPlace.IsProgramField(field)) && heap.FindPath(collection.Root.Object, collection.Address) is { } path && ProgramPlace.On(heap, new RootChain(collection.Root, path)) is { } place
            ? new Held(ProgramPlace.NameOf(typeName, place, collection.Root), place.Subject.Kind == SubjectKind.Field ? place.Subject.Id : null, typeName, place)
            : new Held(field ?? $"{typeName} in {collection.Root.Place}", field, typeName, Place: null);
    }

    private static IEnumerable<Subject> SubjectsOf(Held holder, HeapCollection collection) =>
        [
            .. holder.Place is { Subject: { Kind: not SubjectKind.Field } subject } ? [subject, .. FieldSubjects(null, collection.Root)] : FieldSubjects(holder.Field, collection.Root),
            .. holder.Place is { IsAmongOthers: true } place ? ProgramPlace.TypeIn(holder.TypeName, place) : [],
        ];

    /// <param name="Collection">A collection nothing was ever removed from.</param>
    /// <param name="Bytes">What it keeps alive, alone or with <paramref name="CoHolders"/>.</param>
    /// <param name="CoHolders">The other collections that hold its items too, the one that keeps the most alive alone first; empty when it keeps them alive alone.</param>
    /// <param name="Missing">The file whose code would show whether the program puts another collection in its place, when neither the dump nor this machine has it.</param>
    private sealed record Growth(HeapCollection Collection, long Bytes, IReadOnlyList<HeapCollection> CoHolders, string? Missing = null);

    /// <summary>A large collection that nothing was removed from, in a field that gets another one from time to time.</summary>
    private sealed record Replaced(Growth Growth, string Name, string Method)
    {
        /// <summary>Parts such collections from the others, and notes on these the file whose code would tell, where it is missing.</summary>
        public static (List<Replaced> Replaced, List<Growth> Others) Part(RuleContext context, HeapGraph heap, List<Growth> growing)
        {
            if (growing.Count == 0 || context.Session is not { } session)
            {
                return ([], growing);
            }

            var fields = new ReplacedFields(session, context.Runtime);
            List<Replaced> replaced = [];
            List<Growth> others = [];
            foreach (Growth growth in growing)
            {
                HeapCollection collection = growth.Collection;
                (ClrType Type, ClrField Field)? held = collection.Referrer == 0
                    ? collection.Root.IsField ? heap.StaticFieldOf(collection.Root.Name) : null
                    : heap.FieldTo(collection.Referrer, collection.Address) is { ContainingType: { } type } field ? (type, field) : null;
                string? missing = held is { Field.Name: null } ? MetadataNames.MissingFileOf(held.Value.Type) : null;
                if (held is { Field.Name: { } name } && ProgramPlace.IsProgramField($"{held.Value.Type.DisplayName}.{name}") && fields.ReplacedBy(held.Value.Type, name, out missing) is { } method)
                {
                    replaced.Add(new Replaced(growth, Describe(heap, collection).Name, method));
                }
                else
                {
                    others.Add(growth with { Missing = missing });
                }
            }

            return (replaced, others);
        }
    }

    /// <param name="Name">What the finding calls the collection.</param>
    /// <param name="Field">The field that holds it.</param>
    /// <param name="TypeName">Its type.</param>
    /// <param name="Place">The place in the program that leads to it, when no field of the program holds it.</param>
    private readonly record struct Held(string Name, string? Field, string TypeName, ProgramPlace? Place);
}
