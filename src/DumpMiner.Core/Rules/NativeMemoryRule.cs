// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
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
    internal const ulong MinBytes = 64 * 1024 * 1024;
    internal const int MinPercent = 25;

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0200",
        Title = "Native memory outside the runtime",
        Problem = "native-memory",
        Cost = RuleCost.Stacks,

        // It reads no objects, but off Windows it reads the native memory itself, which only a dump that includes the
        // heap holds. A Windows dump without the heap still lists every committed region, so the rule can find native
        // memory there; the runner turns a ruled-out result on such a dump into an inconclusive one.
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports native memory that no managed heap, runtime heap, thread stack, loaded image or mapped file holds, "
            + "when it is at least 64 MiB and a quarter of the process's private memory. On Windows it counts committed "
            + "memory, which the system charges whether or not it was written; on Linux and macOS it counts the pages "
            + "that hold data, because those systems back a page with memory only once it is written. Native code the "
            + "process calls allocated it: a C or C++ library, P/Invoke, NativeMemory.Alloc or Marshal.AllocHGlobal. "
            + "One dump cannot tell a leak from a large native cache, so compare it with a later dump. Severity is high "
            + "when it is at least half of the private memory.",
        MessageFormat = CompositeFormat.Parse("{0} of native memory, {1} of the process's private memory, belongs to no managed heap, runtime heap, thread stack, image or mapped file; the managed heap is {2}, and the largest block of the native memory is {3} at {4}."),
    };

    /// <summary>Whether <paramref name="native"/> bytes of native memory in <paramref name="privateBytes"/> of private memory make a finding.</summary>
    internal static bool Qualifies(ulong native, ulong privateBytes) => native >= Math.Max(MinBytes, privateBytes * MinPercent / 100);

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.MemoryShortfall() is { } shortfall)
        {
            return shortfall;
        }

        (MemoryReport report, IReadOnlyList<NativeBlock>? blocks) = context.Memory;
        if (blocks is null || report.Totals.PrivateBytes is not { } privateBytes)
        {
            throw new UnreachableException("A memory report with no shortfall measures native memory and private memory.");
        }

        // Windows charges every committed page against the commit limit; Linux and macOS back a page only once it is written.
        bool chargedWhenCommitted = report.Source == MemoryMapKind.MinidumpMemoryInfo;
        ulong native = 0, largestBytes = 0;
        AddressRange largest = default;
        foreach (NativeBlock block in blocks)
        {
            if ((chargedWhenCommitted ? block.Range.Length : block.WrittenBytes) is not { } bytes)
            {
                return new Inconclusive(OutcomeReason.MemoryNotInDump, "The dump lacks some pages of the native memory, so it cannot tell which of them hold data.");
            }

            native += bytes;
            if (bytes > largestBytes)
            {
                (largest, largestBytes) = (block.Range, bytes);
            }
        }

        string measure = chargedWhenCommitted ? "committed" : "written";
        string share = string.Create(CultureInfo.InvariantCulture, $"{Percent((long)native, (long)privateBytes)}%");
        if (!Qualifies(native, privateBytes))
        {
            return new RuledOut(string.Create(
                CultureInfo.InvariantCulture,
                $"{Capitalized(measure)} native memory that nothing else holds is {Bytes((long)native)}, {share} of the {Bytes((long)privateBytes)} private memory; a finding needs at least {Bytes((long)MinBytes)} and {MinPercent}% of it."));
        }

        long managed = (long)(report.Categories.FirstOrDefault(static c => c.Category == MemoryCategory.ManagedHeap)?.Bytes ?? 0);
        string nativeId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{Bytes((long)native)} of {measure} native memory belongs to no managed heap, runtime heap, thread stack, image or mapped file",
            Name = "unclaimed-native-bytes",
            Value = (long)native,
            Unit = CounterUnit.Bytes,
        });
        string shareId = context.AddEvidence(new CounterEvidence
        {
            Title = $"It is {share} of the {Bytes((long)privateBytes)} private memory",
            Name = "share-of-private-memory",
            Value = Percent((long)native, (long)privateBytes),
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
            Title = $"The contiguous block with the most of it holds {Bytes((long)largestBytes)}, at {Hex.Address(largest.Start)}",
            Name = "largest-unclaimed-block-bytes",
            Value = (long)largestBytes,
            Unit = CounterUnit.Bytes,
        });

        Finding finding = context.CreateFinding(
            FindingRole.Cause,
            SeverityOf((long)native, (long)privateBytes),
            Confidence.Medium,
            arguments:
            [
                new MessageArgument { Text = Bytes((long)native), EvidenceId = nativeId },
                new MessageArgument { Text = share, EvidenceId = shareId },
                new MessageArgument { Text = Bytes(managed), EvidenceId = managedId },
                new MessageArgument { Text = Bytes((long)largestBytes), EvidenceId = largestId },
                new MessageArgument { Text = Hex.Address(largest.Start), EvidenceId = largestId },
            ],
            subjects: [],
            evidenceIds: [nativeId, shareId, managedId, largestId]);
        return new Detected([finding]);
    }

    private static string Capitalized(string word) => string.Concat(char.ToUpperInvariant(word[0]).ToString(), word.AsSpan(1));
}
