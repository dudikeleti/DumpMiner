// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Memory;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0200: much of the process's private memory is native memory that no module, stack or runtime heap holds.</summary>
internal sealed class NativeMemoryRule : IRule
{
    // A .NET process keeps a few MiB of native memory that nothing claims, such as the C runtime's heaps and the
    // runtime's own allocations; the corpus measures it, and these bars stay well above it.
    private const long MinBytes = 64 * 1024 * 1024;
    private const int MinPercent = 25;

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0200",
        Title = "Native memory outside the runtime",
        Problem = "native-memory",
        Cost = RuleCost.Stacks,

        // It reads no objects, but it needs the process's private memory in the dump, which only a dump that includes
        // the heap holds.
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports native memory that no managed heap, runtime heap, thread stack, loaded image or mapped file holds, "
            + "when it is at least 64 MiB and a quarter of the process's private memory. Native code the process calls "
            + "allocated it: a C or C++ library, P/Invoke, NativeMemory.Alloc or Marshal.AllocHGlobal. One dump cannot "
            + "tell a leak from a large native cache, so compare it with a later dump. Severity is high when it is at "
            + "least half of the private memory.",
        MessageFormat = CompositeFormat.Parse("{0} of native memory, {1} of the process's private memory, belongs to no managed heap, runtime heap, thread stack or image; the managed heap is {2}, and the largest block of the native memory is {3} at {4}."),
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.MemoryShortfall() is { } shortfall)
        {
            return shortfall;
        }

        (MemoryReport report, AddressRanges? unclaimed) = context.Memory;
        if (unclaimed is null || report.Totals.PrivateBytes is not { } privateBytes)
        {
            return new RuledOut("The dump does not tell native memory apart from the runtime's.");
        }

        long native = (long)unclaimed.Length;
        long threshold = Math.Max(MinBytes, (long)privateBytes * MinPercent / 100);
        if (native < threshold)
        {
            return new RuledOut(string.Create(
                CultureInfo.InvariantCulture,
                $"Native memory that nothing else holds is {Bytes(native)}, {Percent(native, (long)privateBytes)}% of the {Bytes((long)privateBytes)} private memory; a finding needs the larger of {Bytes(MinBytes)} and {MinPercent}% of it."));
        }

        long managed = (long)(report.Categories.FirstOrDefault(static c => c.Category == MemoryCategory.ManagedHeap)?.Bytes ?? 0);
        AddressRange largest = unclaimed.Ranges.MaxBy(static r => r.Length);
        string nativeId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{Bytes(native)} of committed native memory belongs to no managed heap, runtime heap, thread stack, image or mapped file",
            Name = "unclaimed-native-bytes",
            Value = native,
            Unit = CounterUnit.Bytes,
        });
        string shareId = context.AddEvidence(new CounterEvidence
        {
            Title = $"It is {Percent(native, (long)privateBytes)}% of the {Bytes((long)privateBytes)} private memory",
            Name = "share-of-private-memory",
            Value = Percent(native, (long)privateBytes),
            Unit = CounterUnit.Percent,
        });
        string managedId = context.AddEvidence(new CounterEvidence
        {
            Title = $"The managed heap is {Bytes(managed)}",
            Name = "managed-heap-bytes",
            Value = managed,
            Unit = CounterUnit.Bytes,
        });
        string largestId = context.AddEvidence(new CounterEvidence
        {
            Title = $"The largest contiguous block of it is {Bytes((long)largest.Length)}, at {Hex.Address(largest.Start)}",
            Name = "largest-unclaimed-block-bytes",
            Value = (long)largest.Length,
            Unit = CounterUnit.Bytes,
        });

        Finding finding = context.CreateFinding(
            FindingRole.Cause,
            native * 2 >= (long)privateBytes ? Severity.High : Severity.Medium,
            Confidence.Medium,
            arguments:
            [
                new MessageArgument { Text = Bytes(native), EvidenceId = nativeId },
                new MessageArgument { Text = string.Create(CultureInfo.InvariantCulture, $"{Percent(native, (long)privateBytes)}%"), EvidenceId = shareId },
                new MessageArgument { Text = Bytes(managed), EvidenceId = managedId },
                new MessageArgument { Text = Bytes((long)largest.Length), EvidenceId = largestId },
                new MessageArgument { Text = Hex.Address(largest.Start), EvidenceId = largestId },
            ],
            subjects: [],
            evidenceIds: [nativeId, shareId, managedId, largestId]);
        return new Detected([finding]);
    }
}
