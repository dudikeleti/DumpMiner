// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0107: an IMemoryCache without a size limit keeps a large part of the heap alive.</summary>
internal sealed class MemoryCacheWithoutLimitRule : IRule
{
    // The value type is the most common type among this many entries.
    private const int ValueSample = 10_000;

    private static readonly CompositeFormat Unheld =
        CompositeFormat.Parse("A memory cache without a size limit holds {0} entries, most often {1}, that keep {2} alive.");

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0107",
        Title = "Memory cache without a size limit",
        Problem = MemoryGrowth,
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports a MemoryCache, the IMemoryCache that AddMemoryCache registers, whose options set no SizeLimit and "
            + "whose entries keep at least 16 MiB and 10% of the live heap alive. Without a size limit only expiration and "
            + "explicit removal take entries out, so a cache whose keys keep changing, such as a key built from a query "
            + "string or a user, grows with the traffic. The finding names the field that holds the cache, the number of "
            + "entries and the most common type of their values. Medium confidence: a cache whose keys are limited, such as "
            + "one entry per product, stops growing on its own, and a single dump cannot show how fast it grows. At most 5 "
            + "findings, largest first.",
        MessageFormat = CompositeFormat.Parse("{0} holds a memory cache without a size limit, whose {1} entries, most often {2}, keep {3} alive."),
        OtherMessageFormats = [Unheld],
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        HeapGraph heap = context.Heap;
        List<ClrObject> caches = [.. context.Instances.Of(InstanceKind.MemoryCache).Where(c => heap.IsLive(c.Address))];
        if (caches.Count == 0)
        {
            return new RuledOut("No MemoryCache is live on the heap.");
        }

        long threshold = SignificantBytes(heap.LiveBytes);
        HeapDominators dominators = context.Dominators;
        List<(ClrObject Cache, MemoryCacheState State, long Bytes)> large = [];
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
                large.Add((cache, state, bytes));
            }
        }

        if (large.Count == 0)
        {
            string unread = unreadable == 0 ? "" : string.Create(CultureInfo.InvariantCulture, $", {Count(unreadable)} unreadable");
            string Reason(Func<long, string> size) => string.Create(
                CultureInfo.InvariantCulture,
                $"No MemoryCache without a size limit keeps {size(threshold)} alive ({SignificantBytesReason(heap.LiveBytes, size: size)}). Live caches: {Count(caches.Count - limited - unreadable)} without a size limit, {Count(limited)} with one{unread}.");
            return new RuledOut(Reason(Bytes)) { ExactReason = Reason(ExactBytes) };
        }

        using var holders = new HeapHolders(heap, dominators, cancellationToken);
        return new Detected([.. large
            .OrderByDescending(static c => c.Bytes)
            .Take(MaxFindings)
            .Select(c => Report(context, heap, holders, c.Cache, c.State, c.Bytes))]);
    }

    private static Finding Report(RuleContext context, HeapGraph heap, HeapHolders holders, ClrObject cache, MemoryCacheState state, long bytes)
    {
        string entries = Count(state.Entries!.Value);
        string valueType = state.ValueType ?? HeapGraph.UnknownType;
        HeapHolder? holder = holders.Of(cache.Address) is [var first, ..] ? first : null;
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
            GivenStackGaps(Confidence.Medium, heap.UnscannedThreads.Count),
            arguments: arguments,
            subjects: [.. holder is { } field ? [Subject.Field(field.Field)] : Array.Empty<Subject>(), .. state.ValueType is { } type ? [Subject.Type(type)] : Array.Empty<Subject>()],
            evidenceIds: [.. pathId is null ? [countId, bytesId] : new[] { pathId, countId, bytesId }, .. StackGapEvidence(context, heap)],
            messageFormat: holder is null ? Unheld : null,
            doubt: DoubtGivenStackGaps(
                "One dump cannot show whether the keys are limited, such as one entry per product, which stops the cache growing on its own, or keep changing, as keys built from a query string or a user do.",
                heap.UnscannedThreads.Count));
    }
}
