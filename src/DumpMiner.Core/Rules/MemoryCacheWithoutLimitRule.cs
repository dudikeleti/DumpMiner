// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0107: a memory cache that nothing limits, neither a size nor the entries' expiration, keeps a large part of the heap alive.</summary>
internal sealed class MemoryCacheWithoutLimitRule : IRule
{
    // The value type is the most common type among this many entries.
    private const int ValueSample = 10_000;

    // Whether entries expire is read from this many entries of a System.Runtime.Caching cache.
    private const int ExpirationSample = 100_000;
    private const int MinLastingPercent = 90;

    private static readonly CompositeFormat Unheld =
        CompositeFormat.Parse("A memory cache without a size limit holds {0} entries, most often {1}, that keep {2} alive.");

    private static readonly CompositeFormat Lasting =
        CompositeFormat.Parse("{0} holds a {1} whose {2} entries, most often {3}, keep {4} alive, {5} of them without an expiration.");

    private static readonly CompositeFormat UnheldLasting =
        CompositeFormat.Parse("A {0} holds {1} entries, most often {2}, that keep {3} alive, {4} of them without an expiration.");

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0107",
        Title = "Memory cache without a size limit",
        Problem = MemoryGrowth,
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Libraries = ["Microsoft.Extensions.Caching.Memory.dll", "System.Runtime.Caching.dll"],
        Description =
            "Reports a MemoryCache, the IMemoryCache that AddMemoryCache registers, whose options set no SizeLimit and "
            + "whose entries keep at least 16 MiB and 10% of the live heap alive. Without a size limit only expiration and "
            + "explicit removal take entries out, so a cache whose keys keep changing, such as a key built from a query "
            + "string or a user, grows with the traffic. A MemoryCache of System.Runtime.Caching, such as "
            + "MemoryCache.Default, has no limit on its entries, so it is reported when at least 90% of them have no "
            + "expiration; its memory limit counts on .NET Framework only, as it has no effect on .NET. The finding names the "
            + "field that holds the cache, the number of entries and the most common type of their values. Medium "
            + "confidence: a cache whose keys are limited, such as one entry per product, stops growing on its own, and a "
            + "single dump cannot show how fast it grows. At most 5 findings, largest first.",
        MessageFormat = CompositeFormat.Parse("{0} holds a memory cache without a size limit, whose {1} entries, most often {2}, keep {3} alive."),
        OtherMessageFormats = [Unheld, Lasting, UnheldLasting],
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        HeapGraph heap = context.Heap;
        List<ClrObject> caches = [.. context.Instances.Of(InstanceKind.MemoryCache).Where(c => heap.IsLive(c.Address))];
        List<RuntimeCache> runtimeCaches = ClrRuntimeCaches.Read(
            context.Instances.Of(InstanceKind.RuntimeCacheStore).Where(s => heap.IsLive(s.Address)), ExpirationSample, cancellationToken);
        if (caches.Count + runtimeCaches.Count == 0)
        {
            return new RuledOut("No MemoryCache is live on the heap.");
        }

        long threshold = SignificantBytes(heap.LiveBytes);
        HeapDominators dominators = context.Dominators;
        List<(Func<HeapHolders, Finding> Report, long Bytes)> large = [];
        int limited = 0;
        int unreadable = 0;
        foreach (ClrObject cache in caches)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ClrMemoryCaches.Read(cache, ValueSample) is not { Entries: not null } state)
            {
                unreadable++;
            }
            else if (state.SizeLimit is not null)
            {
                limited++;
            }
            else if (dominators.Retained(dominators.Graph.NodeOf(cache.Address)) is var bytes && bytes >= threshold)
            {
                large.Add((holders => Report(context, heap, holders, cache, state, bytes), bytes));
            }
        }

        int leaving = 0;
        foreach (RuntimeCache cache in runtimeCaches)
        {
            if (cache.Lasting * 100 < cache.EntriesRead * MinLastingPercent || (cache.KeepsMemoryLimit && cache.MemoryLimitMegabytes > 0))
            {
                leaving++;
            }
            else if (cache.Stores.Sum(s => dominators.Retained(dominators.Graph.NodeOf(s.Address))) is var bytes && bytes >= threshold)
            {
                large.Add((holders => Report(context, heap, holders, cache, bytes), bytes));
            }
        }

        if (large.Count == 0)
        {
            string unread = unreadable == 0 ? "" : string.Create(CultureInfo.InvariantCulture, $", {Count(unreadable)} unreadable");
            string ofRuntime = runtimeCaches.Count == 0
                ? ""
                : $" Caches of System.Runtime.Caching: {Count(runtimeCaches.Count - leaving)} with entries that never expire, {Count(leaving)} with an expiration or a limit.";
            string Reason(Func<long, string> size) => string.Create(
                CultureInfo.InvariantCulture,
                $"No MemoryCache without a size limit keeps {size(threshold)} alive ({SignificantBytesReason(heap.LiveBytes, size: size)}). Live caches: {Count(caches.Count - limited - unreadable)} without a size limit, {Count(limited)} with one{unread}.{ofRuntime}");
            return new RuledOut(Reason(Bytes)) { ExactReason = Reason(ExactBytes) };
        }

        using var holders = new HeapHolders(heap, dominators, cancellationToken);
        return new Detected([.. large
            .OrderByDescending(static c => c.Bytes)
            .Take(MaxFindings)
            .Select(c => c.Report(holders))]);
    }

    // A field of the program or a static one. Others that hold a cache, its own entries and the app's services, say nothing
    // of whose cache it is.
    private static HeapHolder? HolderOf(HeapHolders holders, ClrObject cache) =>
        holders.Of(cache.Address) is [var first, ..] && (first.Referrer == 0 || ClrTasks.IsProgramMethod(first.Field)) ? first : null;

    // A cache of System.Runtime.Caching. Its stores, which GC handles hold, keep the entries alive.
    private static Finding Report(RuleContext context, HeapGraph heap, HeapHolders holders, RuntimeCache cache, long bytes)
    {
        string entries = Count(cache.Entries);
        string valueType = cache.ValueType ?? HeapGraph.UnknownType;
        string cacheType = cache.Cache.Type?.DisplayName ?? ClrRuntimeCaches.CacheType;
        HeapHolder? holder = HolderOf(holders, cache.Cache);
        string? pathId = holders.PathTo(cache.Cache.Address, holder?.Referrer ?? 0, "What holds the memory cache") is { } path
            ? context.AddEvidence(path)
            : null;
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"The cache holds {entries} entries",
            Name = "cache-entries",
            Value = cache.Entries,
            Unit = CounterUnit.Count,
        });
        string lastingId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{Count(cache.Lasting)} of {(cache.EntriesRead < cache.Entries ? $"the {Count(cache.EntriesRead)} entries read" : "them")} have no expiration and depend on nothing whose change would remove them",
            Name = "entries-without-expiration",
            Value = cache.Lasting,
            Unit = CounterUnit.Count,
        });
        string bytesId = context.AddEvidence(RetainedBytes(bytes, "the memory cache", exact: true));
        string? limitId = cache.MemoryLimitMegabytes <= 0 ? null : context.AddEvidence(new CounterEvidence
        {
            Title = $"The cache's limit of {Count(cache.MemoryLimitMegabytes)} MB (cacheMemoryLimitMegabytes) has no effect on .NET, where the cache cannot measure its size",
            Name = "cache-memory-limit",
            Value = (long)cache.MemoryLimitMegabytes << 20,
            Unit = CounterUnit.Bytes,
        });

        List<MessageArgument> arguments =
        [
            new MessageArgument { Text = cacheType, EvidenceId = pathId ?? countId },
            new MessageArgument { Text = entries, EvidenceId = countId },
            new MessageArgument { Text = valueType, EvidenceId = countId },
            new MessageArgument { Text = Bytes(bytes), ExactText = ExactBytes(bytes), EvidenceId = bytesId },
            new MessageArgument { Text = cache.Lasting == cache.Entries ? "all" : cache.EntriesRead == cache.Entries ? Count(cache.Lasting) : "nearly all", EvidenceId = lastingId },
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
                Subject.Type(cacheType),
                .. cache.ValueType is { } type ? [Subject.Type(type)] : Array.Empty<Subject>(),
            ],
            evidenceIds:
            [
                .. pathId is null ? Array.Empty<string>() : [pathId],
                countId,
                lastingId,
                bytesId,
                .. limitId is null ? Array.Empty<string>() : [limitId],
                .. StackGapEvidence(context, heap),
            ],
            messageFormat: holder is null ? UnheldLasting : Lasting,
            doubt: DoubtGivenStackGaps(
                "One dump cannot show whether the keys are limited, such as one entry per product, which stops the cache growing on its own, or keep changing, as keys built from a version or a user do.",
                heap.UnscannedStacks));
    }

    private static Finding Report(RuleContext context, HeapGraph heap, HeapHolders holders, ClrObject cache, MemoryCacheState state, long bytes)
    {
        string entries = Count(state.Entries!.Value);
        string valueType = state.ValueType ?? HeapGraph.UnknownType;

        HeapHolder? holder = HolderOf(holders, cache);
        ObjectPathEvidence? path = holders.PathTo(cache.Address, holder?.Referrer ?? 0, "");
        string? pathId = path is null ? null : context.AddEvidence(path with
        {
            Title = holder is { } h ? $"How {path.Root.Name} reaches the memory cache through {h.Field}" : $"How {path.Root.Name} reaches the memory cache",
        });
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = string.Create(CultureInfo.InvariantCulture, $"The cache's options set no SizeLimit, and it holds {entries} entries"),
            Name = "cache-entries",
            Value = state.Entries.Value,
            Unit = CounterUnit.Count,
        });
        string bytesId = context.AddEvidence(RetainedBytes(bytes, "the memory cache", exact: true));

        List<MessageArgument> arguments =
        [
            new MessageArgument { Text = entries, EvidenceId = countId },
            new MessageArgument { Text = valueType, EvidenceId = pathId ?? countId },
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
            subjects: [.. holder is { } field ? [Subject.Field(field.Field)] : Array.Empty<Subject>(), .. state.ValueType is { } type ? [Subject.Type(type)] : Array.Empty<Subject>()],
            evidenceIds: [.. pathId is null ? [countId, bytesId] : new[] { pathId, countId, bytesId }, .. StackGapEvidence(context, heap)],
            messageFormat: holder is null ? Unheld : null,
            doubt: DoubtGivenStackGaps(
                "One dump cannot show whether the keys are limited, such as one entry per product, which stops the cache growing on its own, or keep changing, as keys built from a query string or a user do.",
                heap.UnscannedStacks));
    }
}
