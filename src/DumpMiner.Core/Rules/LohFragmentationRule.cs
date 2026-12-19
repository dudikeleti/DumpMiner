// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0104: most of the large object heap is free space between live objects, which the process still holds.</summary>
internal sealed class LohFragmentationRule : IRule
{
    // More than half free: the LOH share past which a full collection under GCConserveMemory=5, the middle of its
    // 1-9 range, compacts the LOH (the GC's limit is 1 - setting / 10).
    private const int MinFreePercent = 50;

    // Objects of this size and more go to the large object heap (the 8,000-byte double arrays of 32-bit .NET
    // Framework aside), so a smaller free block holds none of them.
    private const long MinHoleBytes = 85_000;

    private const int CancellationInterval = 4096;
    private const string OutOfMemory = "System.OutOfMemoryException";

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0104",
        Title = "Fragmented large object heap",
        Problem = "loh-fragmentation",
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports a large object heap (LOH) that is more than half free space between live objects, when that free "
            + "space is at least 16 MiB and 10% of the managed heap. The GC does not compact the LOH unless asked to, so "
            + "the process keeps this memory, and only objects that fit in a hole can reuse it. The finding names the "
            + "type and the field of the most common objects between the holes. Severity is high when the free space "
            + "is at least half of the managed heap or a thread is throwing OutOfMemoryException.",
        MessageFormat = CompositeFormat.Parse("{0} of the large object heap is free space, {1} of it, in {2} holes between live objects; the largest hole is {3}, and the most common objects next to a hole are {4} held by {5}."),
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        LargeObjectHeap loh = Measure(context.Runtime.Heap, cancellationToken);
        if (loh.Bytes == 0)
        {
            return new RuledOut("The large object heap is empty.");
        }

        if (loh.FreeBytes * 100 <= loh.Bytes * MinFreePercent || loh.FreeBytes < SignificantBytes(loh.ManagedHeapBytes))
        {
            string Reason(Func<long, string> size) => string.Create(
                CultureInfo.InvariantCulture,
                $"The large object heap has {size(loh.FreeBytes)} free, {Percent(loh.FreeBytes, loh.Bytes)}% of its {size(loh.Bytes)}; a finding needs more than {MinFreePercent}% and {SignificantBytesReason(loh.ManagedHeapBytes, "managed heap", size)}.");
            return new RuledOut(Reason(Bytes)) { ExactReason = Reason(ExactBytes) };
        }

        List<ExceptionEvidence> outOfMemory = [.. context.Runtime.Threads
            .Where(static t => t.IsAlive)
            .Select(context.ExceptionOf)
            .OfType<ExceptionEvidence>()
            .Where(static e => e.Exception.Type == OutOfMemory)];

        SeparatorGroup? separators = Group(context.Heap, loh.Separators, cancellationToken);
        string freeId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{Bytes(loh.FreeBytes)} of the large object heap's {Bytes(loh.Bytes)} is free",
            ExactTitle = $"{ExactBytes(loh.FreeBytes)} of the large object heap's {ExactBytes(loh.Bytes)} is free",
            Name = "loh-free-bytes",
            Value = loh.FreeBytes,
            Unit = CounterUnit.Bytes,
        });
        string shareId = context.AddEvidence(new CounterEvidence
        {
            Title = $"The free space is {Percent(loh.FreeBytes, loh.Bytes)}% of the large object heap",
            Name = "loh-free-percent",
            Value = Percent(loh.FreeBytes, loh.Bytes),
            Unit = CounterUnit.Percent,
        });
        string heapShareId = context.AddEvidence(new CounterEvidence
        {
            Title = $"The free space is {Percent(loh.FreeBytes, loh.ManagedHeapBytes)}% of the managed heap's {Bytes(loh.ManagedHeapBytes)}",
            ExactTitle = $"The free space is {Percent(loh.FreeBytes, loh.ManagedHeapBytes)}% of the managed heap's {ExactBytes(loh.ManagedHeapBytes)}",
            Name = "share-of-managed-heap",
            Value = Percent(loh.FreeBytes, loh.ManagedHeapBytes),
            Unit = CounterUnit.Percent,
        });
        string holesId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{Count(loh.Holes)} free blocks of {Count(MinHoleBytes)} bytes or more between live objects",
            Name = "loh-holes",
            Value = loh.Holes,
            Unit = CounterUnit.Count,
        });
        string largestId = context.AddEvidence(new CounterEvidence
        {
            Title = $"The largest free block is {Bytes(loh.LargestHoleBytes)}; a larger object cannot use any of them",
            ExactTitle = $"The largest free block is {ExactBytes(loh.LargestHoleBytes)}; a larger object cannot use any of them",
            Name = "largest-loh-hole-bytes",
            Value = loh.LargestHoleBytes,
            Unit = CounterUnit.Bytes,
        });

        string? pathId = separators?.Path is { } path ? context.AddEvidence(path) : null;
        string? separatorsId = separators is null ? null : context.AddEvidence(new CounterEvidence
        {
            Title = $"{Count(separators.Count)} of the {Count(separators.Total)} live objects next to a hole are {separators.Type} held by {separators.Holder}",
            Name = "objects-between-holes",
            Value = separators.Count,
            Unit = CounterUnit.Count,
        });

        int pinned = PinnedCount(context.Runtime, loh.Separators);
        string? pinnedId = pinned == 0 ? null : context.AddEvidence(new CounterEvidence
        {
            Title = $"{Count(pinned)} of the live objects next to a hole are pinned by a GC handle, so not even a compacting collection can close those holes",
            Name = "pinned-objects-between-holes",
            Value = pinned,
            Unit = CounterUnit.Count,
        });

        List<string> exceptionIds = [.. outOfMemory.Select(context.AddEvidence)];
        Finding finding = context.CreateFinding(
            FindingRole.Cause,
            outOfMemory.Count > 0 ? Severity.High : SeverityOf(loh.FreeBytes, loh.ManagedHeapBytes),
            outOfMemory.Count > 0 ? Confidence.High : Confidence.Medium,
            arguments:
            [
                new MessageArgument { Text = Bytes(loh.FreeBytes), ExactText = ExactBytes(loh.FreeBytes), EvidenceId = freeId },
                new MessageArgument { Text = string.Create(CultureInfo.InvariantCulture, $"{Percent(loh.FreeBytes, loh.Bytes)}%"), EvidenceId = shareId },
                new MessageArgument { Text = Count(loh.Holes), EvidenceId = holesId },
                new MessageArgument { Text = Bytes(loh.LargestHoleBytes), ExactText = ExactBytes(loh.LargestHoleBytes), EvidenceId = largestId },
                new MessageArgument { Text = separators?.Type ?? "unknown objects", EvidenceId = separatorsId ?? holesId },
                new MessageArgument { Text = separators?.Holder ?? "an unknown root", EvidenceId = pathId ?? separatorsId ?? holesId },
            ],
            subjects: separators is null ? [] : [Subject.Type(separators.Type), .. FieldSubjects(separators.Field, separators.Root)],
            evidenceIds: [freeId, shareId, heapShareId, holesId, largestId, .. new[] { separatorsId, pathId, pinnedId }.OfType<string>(), .. exceptionIds],
            doubt: outOfMemory.Count > 0
                ? null
                : "No OutOfMemoryException shows that the holes make allocations fail: the next allocations of the same size may fill them.");

        return new Detected([finding])
        {
            Links = [.. context.PriorFindings
                .Where(static f => f.Subjects.Any(static s => s is { Kind: SubjectKind.Type, Id: OutOfMemory }))
                .Select(f => new CausalLink { From = finding.Id, To = f.Id, Relation = CausalRelation.ContributesTo })],
        };
    }

    // Free space counts every free object, as the GC's own fragmentation figure does; holes are only the free blocks
    // large enough for a large object, and the live objects next to them are what keeps them apart. Sizes come from
    // the dump, so a free block never counts past its segment, and an unreadable object separates nothing.
    private static LargeObjectHeap Measure(ClrHeap heap, CancellationToken cancellationToken)
    {
        long bytes = 0, managed = 0, free = 0, largest = 0;
        int holes = 0, steps = 0;
        HashSet<ulong> separators = [];
        foreach (ClrSegment segment in heap.Segments)
        {
            if (segment.Kind != GCSegmentKind.Frozen)
            {
                managed += (long)segment.ObjectRange.Length;
            }

            if (segment.Kind != GCSegmentKind.Large)
            {
                continue;
            }

            bytes += (long)segment.ObjectRange.Length;
            ulong previous = 0;
            bool afterHole = false;
            foreach (ClrObject obj in segment.EnumerateObjects(carefully: true))
            {
                if (++steps % CancellationInterval == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (!obj.IsValid)
                {
                    (previous, afterHole) = (0, false);
                    continue;
                }

                if (!obj.IsFree)
                {
                    if (afterHole)
                    {
                        separators.Add(obj.Address);
                    }

                    (previous, afterHole) = (obj.Address, false);
                    continue;
                }

                long size = (long)Math.Min(obj.Size, segment.ObjectRange.End - obj.Address);
                free += size;
                if (size >= MinHoleBytes)
                {
                    holes++;
                    largest = Math.Max(largest, size);
                    afterHole = true;
                    if (previous != 0)
                    {
                        separators.Add(previous);
                    }
                }
            }
        }

        return new LargeObjectHeap(bytes, managed, free, holes, largest, separators);
    }

    // The most common kind of live object next to a hole, by type and by the root that keeps it, with the path from
    // that root to one of them.
    private static SeparatorGroup? Group(HeapGraph heap, HashSet<ulong> separators, CancellationToken cancellationToken)
    {
        Dictionary<(string Type, HeapRoot Root), (int Count, ulong Example)> groups = [];
        int total = 0;
        foreach (ulong address in separators)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (heap.LargeObjectOwner(address) is not { } root)
            {
                continue;
            }

            total++;
            var key = (heap.GetObject(address).Type?.DisplayName ?? HeapGraph.UnknownType, root);
            groups[key] = groups.TryGetValue(key, out var group) ? (group.Count + 1, group.Example) : (1, address);
        }

        if (groups.Count == 0)
        {
            return null;
        }

        var ((type, owner), (count, example)) = groups.MaxBy(static g => g.Value.Count);
        IReadOnlyList<ulong>? path = heap.FindPath(owner.Object, example);
        string? field = path is null ? null : FieldAboveContainer(heap, path);
        return new SeparatorGroup(type, owner, field, count, total, path is null ? null : heap.DescribePath(owner, path, $"How {field ?? owner.Name} reaches a {ShortName(type)} next to a hole"));
    }

    private static int PinnedCount(ClrRuntime runtime, HashSet<ulong> separators) =>
        runtime.EnumerateHandles().Where(static h => h.IsPinned).Select(static h => h.Object.Address).Distinct().Count(separators.Contains);

    // The field that leads to the first collection, array or delegate on the path, where the objects are; null when
    // the root object is one itself.
    private static string? FieldAboveContainer(HeapGraph heap, IReadOnlyList<ulong> path)
    {
        string? field = null;
        for (int i = 1; i < path.Count; i++)
        {
            if (heap.GetObject(path[i - 1]).Type is not { } type || heap.IsContainer(type))
            {
                break;
            }

            field = heap.FieldId(path[i - 1], path[i]) ?? field;
        }

        return field;
    }

    private sealed record LargeObjectHeap(long Bytes, long ManagedHeapBytes, long FreeBytes, int Holes, long LargestHoleBytes, HashSet<ulong> Separators);

    private sealed record SeparatorGroup(string Type, HeapRoot Root, string? Field, int Count, int Total, ObjectPathEvidence? Path)
    {
        public string Holder => Field ?? Root.Name;
    }
}
