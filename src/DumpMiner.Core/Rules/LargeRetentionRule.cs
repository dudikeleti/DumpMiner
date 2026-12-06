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

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0102",
        Title = "Memory held by one root",
        Problem = "large-retention",
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports a static field or GC handle that by itself keeps at least 16 MiB and 10% of the live managed heap "
            + "alive, and the field inside it that holds most of that memory. Only what that root alone keeps alive is "
            + "counted, so the size is a lower bound, and memory that several roots share is not attributed to any of "
            + "them. A large cache can be intended, so the finding is information, not a diagnosis. Memory that a "
            + "memory-leak or memory-growth finding already names by the field that holds it is not reported again: the "
            + "rule cites that finding instead. At most 5 findings, largest first.",
        MessageFormat = CompositeFormat.Parse("{0} keeps at least {1} alive, {2} of the live heap, through {3}; the type with the most bytes is {4}."),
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
        foreach (Finding prior in context.PriorFindings.Where(static f => f.Problem is MemoryLeak or MemoryGrowth))
        {
            foreach (Subject field in prior.Subjects.Where(static s => s.Kind == SubjectKind.Field))
            {
                reportedBy.TryAdd(field.Id, prior.Id);
            }
        }

        List<(HeapRoot Root, long Bytes)> large = [];
        foreach (HeapRoot root in heap.Roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (root.Kind is RootKind.StaticField or RootKind.Handle
                && !heap.IsStaticStorage(root.Object)
                && heap.HasSingleReferrer(root.Object)
                && heap.RetainedBytes(root.Object) is var bytes && bytes >= threshold)
            {
                large.Add((root, bytes));
            }
        }

        List<Finding> findings = [];
        List<string> notes = [];
        List<string> cited = [];
        foreach ((HeapRoot root, long bytes) in large.OrderByDescending(static l => l.Bytes))
        {
            Holder holder = FindHolder(heap, root);
            if ((holder.Field ?? (holder.RootIsContainer ? root.Name : null)) is { } holdingField && reportedBy.TryGetValue(holdingField, out string? findingId))
            {
                notes.Add(string.Create(CultureInfo.InvariantCulture, $"{root.Name} keeps at least {Bytes(bytes)} alive by itself through {holdingField}, which {findingId} already reports."));
                if (!cited.Contains(findingId))
                {
                    cited.Add(findingId);
                }
            }
            else if (findings.Count < MaxFindings)
            {
                findings.Add(Report(context, heap, root, holder));
            }
        }

        return findings.Count > 0 || cited.Count > 0
            ? new Detected(findings) { ReportedBy = cited, Note = cited.Count > 0 ? string.Join(" ", notes) : null }
            : new RuledOut($"No static field or GC handle keeps {Bytes(threshold)} alive by itself ({SignificantBytesReason(heap.LiveBytes)}).");
    }

    // Follows the references that keep most of the root's memory alive, down to the first collection, array or
    // delegate, or to where the memory splits between several children.
    private static Holder FindHolder(HeapGraph heap, HeapRoot root)
    {
        long rootBytes = heap.RetainedBytes(root.Object);
        List<ulong> path = [root.Object];
        string? field = null;
        ulong current = root.Object;
        for (int depth = 0; depth < MaxDescent; depth++)
        {
            ClrObject obj = heap.GetObject(current);
            if (obj.Type is not { ContainsPointers: true } type || heap.IsContainer(type))
            {
                break;
            }

            (ulong Address, long Bytes) largest = default;
            foreach (ulong child in obj.EnumerateReferenceAddresses(carefully: true, considerDependantHandles: true))
            {
                if (child != current && heap.HasSingleReferrer(child) && heap.RetainedBytes(child) is var bytes && bytes > largest.Bytes)
                {
                    largest = (child, bytes);
                }
            }

            if (largest.Bytes * 100 < rootBytes * HolderPercent || heap.FieldId(current, largest.Address) is not { } childField)
            {
                break;
            }

            field = childField;
            current = largest.Address;
            path.Add(current);
        }

        return new Holder(field, path, heap.GetObject(root.Object).Type is { } rootType && heap.IsContainer(rootType));
    }

    private static Finding Report(RuleContext context, HeapGraph heap, HeapRoot root, Holder holder)
    {
        HeapRetention retention = heap.Retained(root.Object);
        string through = holder.Field ?? heap.GetObject(root.Object).Type?.Name ?? HeapGraph.UnknownType;
        string share = string.Create(CultureInfo.InvariantCulture, $"{Percent(retention.Bytes, heap.LiveBytes)}%");
        string? dominant = retention.DominantType?.Name;

        string pathId = context.AddEvidence(heap.DescribePath(root, holder.Path, $"Where {root.Name} keeps its memory"));
        string bytesId = context.AddEvidence(RetainedBytes(retention.Bytes, root.Name));
        string shareId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{share} of the {Bytes(heap.LiveBytes)} live managed heap",
            Name = "share-of-live-heap",
            Value = Percent(retention.Bytes, heap.LiveBytes),
            Unit = CounterUnit.Percent,
        });

        return context.CreateFinding(
            FindingRole.Info,
            Severity.Info,
            GivenStackGaps(Confidence.High, heap.UnscannedThreads.Count),
            arguments:
            [
                new MessageArgument { Text = root.Name, EvidenceId = pathId },
                new MessageArgument { Text = Bytes(retention.Bytes), EvidenceId = bytesId },
                new MessageArgument { Text = share, EvidenceId = shareId },
                new MessageArgument { Text = through, EvidenceId = pathId },
                new MessageArgument { Text = dominant ?? HeapGraph.UnknownType, EvidenceId = bytesId },
            ],
            subjects: [.. FieldSubjects(holder.Field, root), .. dominant is null ? [] : new[] { Subject.Type(dominant) }],
            evidenceIds: [pathId, bytesId, shareId, .. StackGapEvidence(context, heap)]);
    }

    /// <param name="Field">The field inside the root that holds most of its memory; null when the root object itself does.</param>
    /// <param name="Path">The objects from the root object to the holder.</param>
    /// <param name="RootIsContainer">The root object is itself a collection, array or delegate, which the root's field holds.</param>
    private readonly record struct Holder(string? Field, IReadOnlyList<ulong> Path, bool RootIsContainer);
}
