// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>
/// DM0108: an Entity Framework Core context that lives as long as the app tracks entities that fill the heap, or one that a
/// scope or a thread uses still tracks entities that it is done with.
/// </summary>
internal sealed class LongLivedDbContextRule : IRule
{
    // The entity types are counted among this many tracked entities.
    private const int EntitySample = 200_000;

    // Entity types an evidence title names, most first.
    private const int TypesNamed = 3;

    // Of a context that a scope or a thread uses, this many entities, nearly all of them unchanged, are more than a unit of work.
    private const int MinUnchangedEntities = 5_000;
    private const int MinUnchangedPercent = 90;

    private static readonly CompositeFormat Unchanged = CompositeFormat.Parse(
        "{0}, a database context that a scope or a thread still uses, tracks {1} entities, most often {2}, which keep {3} alive, though {4} of them are unchanged, as far as it knows.");

    private static readonly CompositeFormat UnchangedInSeveral = CompositeFormat.Parse(
        "{0} live contexts of type {1}, which scopes or threads still use, track {2} entities, most often {3}, which keep {4} alive, though {5} of them are unchanged, as far as the contexts know.");

    private static readonly CompositeFormat ResolvedFromRoot =
        CompositeFormat.Parse("{0}, a database context, was resolved from the app's root service provider, so it lives as long as the app, and its change tracker holds {1} entities, most often {2}, which keep {3} alive.");

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0108",
        Title = "Database context that tracks entities it is done with",
        Problem = MemoryGrowth,
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Libraries = ["Microsoft.EntityFrameworkCore.dll", "Microsoft.Extensions.DependencyInjection.dll"],
        Description =
            "Reports an Entity Framework Core DbContext that lives as long as the app and whose change tracker keeps at "
            + "least 16 MiB and 10% of the live heap alive. A context lives as long as the app when the root scope of the "
            + "app's service provider made it, as it does when a singleton such as a hosted service takes a scoped context "
            + "in its constructor, or when a field of a singleton or a static field holds it. A context tracks every entity "
            + "it loads or is given until it is disposed or its change tracker cleared, so a context that is never "
            + "disposed grows with every query. A context that a scope or a thread uses, such as one per request or per "
            + "unit of work, is reported, with low confidence, only when it tracks at least 5,000 entities of which at least "
            + "90% are unchanged, as far as the context knows; such contexts of one type are added up. The finding names "
            + "the field that holds the context, the context's type, the number of tracked entities and their most common "
            + "type. Medium confidence for a context that lives as long as the app: code can clear the change tracker, and a "
            + "single dump cannot show that it grows. At most 5 findings, largest first.",
        MessageFormat = CompositeFormat.Parse("{0} keeps {1}, a database context that lives as long as the app, and its change tracker holds {2} entities, most often {3}, which keep {4} alive."),
        OtherMessageFormats = [ResolvedFromRoot, Unchanged, UnchangedInSeveral],
    };

    private enum Lifetime
    {
        // A field of a singleton of a root scope holds the context.
        Singleton,

        // A static field holds the context.
        Static,

        // A root scope made the context, and no field of a singleton or static field holds it.
        RootScope,
    }

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        HeapGraph heap = context.Heap;
        List<ChangeTracker> trackers = [];
        foreach (ClrObject stateManager in context.Instances.Of(InstanceKind.ChangeTracker))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (heap.IsLive(stateManager.Address) && ClrChangeTrackers.Read(stateManager, EntitySample) is { } tracker)
            {
                trackers.Add(tracker);
            }
        }

        if (trackers.Count == 0)
        {
            return new RuledOut("No Entity Framework Core context is live on the heap.");
        }

        long threshold = SignificantBytes(heap.LiveBytes);
        HeapDominators dominators = context.Dominators;
        List<(ChangeTracker Tracker, long Bytes)> sized = [.. trackers
            .Select(t => (Tracker: t, Bytes: dominators.Retained(dominators.Graph.NodeOf(t.StateManager.Address))))
            .OrderByDescending(static t => t.Bytes)];
        List<(ChangeTracker Tracker, long Bytes)> large = [.. sized.Where(t => t.Bytes >= threshold)];
        List<List<(ChangeTracker Tracker, long Bytes)>> unchanged = UnchangedByType(sized);
        string live = string.Create(CultureInfo.InvariantCulture, $"Live contexts: {Count(trackers.Count)}, tracking {Count(trackers.Sum(static t => t.Entities))} entities.");
        if (large.Count == 0 && unchanged.Count == 0)
        {
            string NoneLarge(Func<long, string> size) => string.Create(CultureInfo.InvariantCulture, $"No Entity Framework Core change tracker keeps {size(threshold)} alive ({SignificantBytesReason(heap.LiveBytes, size: size)}). {live}");
            return new RuledOut(NoneLarge(Bytes)) { ExactReason = NoneLarge(ExactBytes) };
        }

        HashSet<ulong> rootServices = ClrServiceScopes.RootServices(
            context.Instances.Of(InstanceKind.ServiceScope).Where(s => heap.IsLive(s.Address)),
            context.Instances.Of(InstanceKind.ServiceCallSite).Where(s => heap.IsLive(s.Address)));
        using var holders = new HeapHolders(heap, dominators, cancellationToken);
        List<Finding> findings = [];
        HashSet<ulong> longLived = [];
        int inUse = 0;
        foreach ((ChangeTracker tracker, long bytes) in large)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (LifetimeOf(tracker.Context, rootServices, holders) is not { } lifetime)
            {
                inUse++;
            }
            else if (longLived.Add(tracker.StateManager.Address) && findings.Count < MaxFindings)
            {
                findings.Add(Report(context, heap, holders, tracker, bytes, lifetime.Kind, lifetime.Holder));
            }
        }

        foreach (List<(ChangeTracker Tracker, long Bytes)> group in UnchangedByType(sized.Where(t => !longLived.Contains(t.Tracker.StateManager.Address))).Take(MaxFindings - findings.Count))
        {
            findings.Add(ReportUnchanged(context, heap, holders, group));
        }

        string InUse(Func<long, string> size) => string.Create(
            CultureInfo.InvariantCulture,
            $"{RuleSupport.Count(inUse, "change tracker keeps", "change trackers keep")} {size(threshold)} or more alive, but no root service scope, singleton or static field keeps its context: a scope or a thread uses it, and more than {100 - MinUnchangedPercent}% of what it tracks is new or changed, or it tracks fewer than {Count(MinUnchangedEntities)} entities. {live}");
        return findings.Count > 0
            ? new Detected(findings)
            : new RuledOut(InUse(Bytes)) { ExactReason = InUse(ExactBytes) };

        // The contexts of each type that track many entities and have hardly any changes to save, when together they keep
        // enough alive, the most first.
        List<List<(ChangeTracker Tracker, long Bytes)>> UnchangedByType(IEnumerable<(ChangeTracker Tracker, long Bytes)> of) =>
        [
            .. of.Where(static t => t.Tracker.Entities >= MinUnchangedEntities && t.Tracker.Unchanged * 100 >= t.Tracker.Entities * MinUnchangedPercent)
                .GroupBy(static t => t.Tracker.Context.Type?.DisplayName, StringComparer.Ordinal)
                .Select(static g => g.ToList())
                .Where(g => g.Sum(static t => t.Bytes) >= threshold)
                .OrderByDescending(static g => g.Sum(static t => t.Bytes)),
        ];
    }

    // How long the context lives: as long as the app when a singleton's field or a static field holds it, or a root scope
    // made it; null when only scopes, threads and the objects they use hold it.
    private static (Lifetime Kind, HeapHolder? Holder)? LifetimeOf(ClrObject dbContext, HashSet<ulong> rootServices, HeapHolders holders)
    {
        IReadOnlyList<HeapHolder> fields = holders.Of(dbContext.Address);
        foreach (HeapHolder holder in fields)
        {
            if (holder.Referrer == 0)
            {
                return (Lifetime.Static, holder);
            }

            if (rootServices.Contains(holder.Referrer))
            {
                return (Lifetime.Singleton, holder);
            }
        }

        return rootServices.Contains(dbContext.Address) ? (Lifetime.RootScope, null) : null;
    }

    private static Finding Report(RuleContext context, HeapGraph heap, HeapHolders holders, ChangeTracker tracker, long bytes, Lifetime lifetime, HeapHolder? holder)
    {
        string contextType = tracker.Context.Type?.DisplayName ?? HeapGraph.UnknownType;
        string shortName = ShortName(contextType);
        string? entityType = tracker.EntityTypes is [var (mostCommon, _), ..] ? mostCommon : null;
        ObjectPathEvidence? path = holders.PathTo(tracker.Context.Address, holder?.Referrer ?? 0, "");
        string? pathId = path is null ? null : context.AddEvidence(path with
        {
            Title = lifetime switch
            {
                Lifetime.Singleton => $"How {path.Root.Name} reaches the {shortName} that {holder!.Value.Field}, a field of a singleton of the app's root service scope, holds",
                Lifetime.Static => $"How the static field {holder!.Value.Field} holds the {shortName}",
                _ => $"How {path.Root.Name} reaches the {shortName} that the app's root service scope made and keeps",
            },
        });

        string countId = context.AddEvidence(TrackedEntities($"The {shortName}'s change tracker holds", [tracker]));
        string bytesId = context.AddEvidence(RetainedBytes(bytes, $"the {shortName}'s change tracker", exact: true));

        List<MessageArgument> arguments =
        [
            new MessageArgument { Text = contextType, EvidenceId = pathId ?? countId },
            new MessageArgument { Text = Count(tracker.Entities), EvidenceId = countId },
            new MessageArgument { Text = entityType ?? HeapGraph.UnknownType, EvidenceId = countId },
            new MessageArgument { Text = Bytes(bytes), ExactText = ExactBytes(bytes), EvidenceId = bytesId },
        ];
        if (holder is { } held)
        {
            arguments.Insert(0, new MessageArgument { Text = held.Field, EvidenceId = pathId ?? countId });
        }

        return context.CreateFinding(
            FindingRole.Cause,
            SeverityOf(bytes, heap.LiveBytes),
            GivenStackGaps(Confidence.Medium, heap.UnscannedStacks),
            arguments: arguments,
            subjects:
            [
                .. holder is { } field ? [Subject.Field(field.Field)] : Array.Empty<Subject>(),
                Subject.Type(contextType),
                .. entityType is null ? Array.Empty<Subject>() : [Subject.Type(entityType)],
            ],
            evidenceIds: [.. pathId is null ? [countId, bytesId] : new[] { pathId, countId, bytesId }, .. StackGapEvidence(context, heap)],
            messageFormat: holder is null ? ResolvedFromRoot : null,
            doubt: DoubtGivenStackGaps(
                "One dump cannot show whether the change tracker keeps growing: code may clear it, as ChangeTracker.Clear does, or detach the entities it no longer needs.",
                heap.UnscannedStacks));
    }

    // Contexts of one type, of which scopes or threads are the only holders, with little to save.
    private static Finding ReportUnchanged(RuleContext context, HeapGraph heap, HeapHolders holders, List<(ChangeTracker Tracker, long Bytes)> group)
    {
        ChangeTracker largest = group[0].Tracker;
        ChangeTracker[] trackers = [.. group.Select(static g => g.Tracker)];
        long bytes = group.Sum(static g => g.Bytes);
        long entities = trackers.Sum(static t => t.Entities);
        long unchanged = trackers.Sum(static t => t.Unchanged);
        string contextType = largest.Context.Type?.DisplayName ?? HeapGraph.UnknownType;
        string shortName = ShortName(contextType);
        string? entityType = EntityTypes(trackers) is [var (mostCommon, _), ..] ? mostCommon : null;
        HeapHolder holder = holders.Of(largest.Context.Address).FirstOrDefault(static h => ClrTasks.IsProgramMethod(h.Field));
        string? pathId = holders.PathTo(largest.Context.Address, holder.Referrer, trackers.Length == 1 ? $"What holds the {shortName}" : $"What holds the {shortName} that tracks the most") is { } path
            ? context.AddEvidence(path)
            : null;
        string countId = context.AddEvidence(TrackedEntities(trackers.Length == 1 ? $"The {shortName}'s change tracker holds" : $"The change trackers of {Count(trackers.Length)} {shortName} objects hold", trackers));
        string unchangedId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{Count(unchanged)} of them are unchanged, as far as the {(trackers.Length == 1 ? "context knows, which looks" : "contexts know, which look")} for changes when a save starts",
            Name = "unchanged-entities",
            Value = unchanged,
            Unit = CounterUnit.Count,
        });
        string bytesId = context.AddEvidence(RetainedBytes(bytes, trackers.Length == 1 ? $"the {shortName}'s change tracker" : "these change trackers", exact: true));
        List<MessageArgument> arguments =
        [
            new MessageArgument { Text = contextType, EvidenceId = pathId ?? countId },
            new MessageArgument { Text = Count(entities), EvidenceId = countId },
            new MessageArgument { Text = entityType ?? HeapGraph.UnknownType, EvidenceId = countId },
            new MessageArgument { Text = Bytes(bytes), ExactText = ExactBytes(bytes), EvidenceId = bytesId },
            new MessageArgument { Text = unchanged == entities ? "all" : Count(unchanged), EvidenceId = unchangedId },
        ];
        if (trackers.Length > 1)
        {
            arguments.Insert(0, new MessageArgument { Text = Count(trackers.Length), EvidenceId = countId });
        }

        return context.CreateFinding(
            FindingRole.Cause,
            SeverityOf(bytes, heap.LiveBytes),
            Confidence.Low,
            arguments: arguments,
            subjects:
            [
                .. holder.Field is null ? Array.Empty<Subject>() : [Subject.Field(holder.Field)],
                Subject.Type(contextType),
                .. entityType is null ? Array.Empty<Subject>() : [Subject.Type(entityType)],
            ],
            evidenceIds: [.. pathId is null ? Array.Empty<string>() : [pathId], countId, unchangedId, bytesId, .. StackGapEvidence(context, heap)],
            messageFormat: trackers.Length == 1 ? Unchanged : UnchangedInSeveral,
            doubt: "One dump cannot show whether the context goes on to track more with each batch, or ran one large query whose results the code still works with, and may have changed since.");
    }

    private static List<(string Type, long Count)> EntityTypes(ChangeTracker[] trackers) =>
    [
        .. trackers.SelectMany(static t => t.EntityTypes)
            .GroupBy(static t => t.Type, static t => t.Count, StringComparer.Ordinal)
            .Select(static g => (Type: g.Key, Count: g.Sum()))
            .OrderByDescending(static t => t.Count)
            .ThenBy(static t => t.Type, StringComparer.Ordinal),
    ];

    private static CounterEvidence TrackedEntities(string holds, ChangeTracker[] trackers)
    {
        long entities = trackers.Sum(static t => t.Entities);
        long read = trackers.Sum(static t => t.EntitiesRead);
        string types = string.Join(", ", EntityTypes(trackers).Take(TypesNamed).Select(static t => $"{Count(t.Count)} {t.Type}"));
        string among = read < entities ? $" among the first {Count(read)}" : "";
        return new CounterEvidence
        {
            Title = $"{holds} {Count(entities)} entities{(types.Length == 0 ? "" : $"{among}: {types}")}",
            Name = "tracked-entities",
            Value = entities,
            Unit = CounterUnit.Count,
        };
    }
}
