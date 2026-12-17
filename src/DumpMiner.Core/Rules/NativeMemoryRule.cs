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
    // A healthy process keeps native memory that nothing claims, such as the C runtime's heaps and the runtime's own
    // allocations: a few MiB in a .NET app, and up to 74 MiB in a native host such as IIS Express. In a small process
    // that is most of the private memory, so only the floor keeps it out; DM0200.md gives the measurements.
    internal const ulong MinBytes = 128 * 1024 * 1024;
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
            + "when it is at least 128 MiB and a quarter of the process's private memory. On Windows it counts committed "
            + "memory, which the system charges whether or not it was written; on Linux and macOS it counts the pages "
            + "that hold data, because those systems back a page with memory only once it is written, and leaves the "
            + "native pages that hold none out of the private memory as well. Native code the "
            + "process calls allocated it: a C or C++ library, P/Invoke, NativeMemory.Alloc or Marshal.AllocHGlobal. "
            + "One dump cannot tell a leak from a large native cache, so compare it with a later dump. Severity is high "
            + "when it is at least half of the private memory.",
        MessageFormat = CompositeFormat.Parse("{0} of native memory, {1} of the process's private memory, belongs to no managed heap, runtime heap, thread stack, image or mapped file; the managed heap is {2}, and the largest block of the native memory is {3} at {4}."),
    };

    /// <summary>Whether <paramref name="native"/> bytes of native memory in <paramref name="privateBytes"/> of private memory make a finding.</summary>
    internal static bool Qualifies(ulong native, ulong privateBytes) => native >= Math.Max(MinBytes, privateBytes * MinPercent / 100);

    /// <summary>
    /// Whether native memory that nothing claims makes a finding: true or false, or null when that depends on whether
    /// the <paramref name="missing"/> bytes of it that the dump lacks hold data.
    /// </summary>
    internal static bool? Decide(ulong native, ulong missing, ulong privateBytes) =>
        Qualifies(native, privateBytes) ? true : Qualifies(native + missing, privateBytes + missing) ? null : false;

    /// <summary>
    /// Sums the native memory nothing claims and the private memory it is a share of. Windows charges every committed
    /// page against the commit limit, so there both are committed bytes. Linux and macOS back a page only once it is
    /// written, so there the native memory is its written pages, and the private memory leaves out the native pages
    /// that hold no data; pages the dump lacks count as unwritten, which <see cref="Decide"/> then allows for.
    /// </summary>
    internal static (ulong Native, ulong Missing, ulong PrivateBytes, AddressRange Largest, ulong LargestBytes) Measure(
        IReadOnlyList<NativeBlock> blocks, ulong reportedPrivate, bool chargedWhenCommitted)
    {
        ulong native = 0, missing = 0, unwritten = 0, largestBytes = 0;
        AddressRange largest = default;
        foreach (NativeBlock block in blocks)
        {
            ulong bytes = chargedWhenCommitted ? block.Range.Length : block.WrittenBytes;
            if (!chargedWhenCommitted)
            {
                missing += block.MissingBytes;
                unwritten += block.Range.Length - block.WrittenBytes - block.MissingBytes;
            }

            native += bytes;
            if (bytes > largestBytes)
            {
                (largest, largestBytes) = (block.Range, bytes);
            }
        }

        return (native, missing, Math.Max(native, reportedPrivate - Math.Min(reportedPrivate, unwritten + missing)), largest, largestBytes);
    }

    /// <summary>The native memory nothing claims as a share of the private memory, as the finding gives it.</summary>
    internal static NativeShare ShareOf(IReadOnlyList<NativeBlock> blocks, ulong reportedPrivate, MemoryMapKind source)
    {
        (ulong native, _, ulong privateBytes, _, _) = Measure(blocks, reportedPrivate, ChargedWhenCommitted(source));
        return new() { NativeBytes = native, PrivateBytes = privateBytes, Percent = (int)Percent((long)native, (long)privateBytes) };
    }

    /// <summary>Whether the dump comes from a system that charges a page when it is committed: only Windows dumps list their regions so.</summary>
    private static bool ChargedWhenCommitted(MemoryMapKind source) => source == MemoryMapKind.MinidumpMemoryInfo;

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.MemoryShortfall() is { } shortfall)
        {
            return shortfall;
        }

        (MemoryReport report, IReadOnlyList<NativeBlock>? blocks) = context.Memory;
        if (blocks is null || report.Totals.PrivateBytes is not { } reportedPrivate || report.NativeShare is not { } nativeShare)
        {
            throw new UnreachableException("A memory report with no shortfall measures native memory and private memory.");
        }

        bool chargedWhenCommitted = ChargedWhenCommitted(report.Source);
        (ulong native, ulong missing, ulong privateBytes, AddressRange largest, ulong largestBytes) = Measure(blocks, reportedPrivate, chargedWhenCommitted);
        string measure = chargedWhenCommitted ? "committed" : "written";
        string share = string.Create(CultureInfo.InvariantCulture, $"{nativeShare.Percent}%");
        switch (Decide(native, missing, privateBytes))
        {
            case null:
                string Lacks(Func<long, string> size) => string.Create(
                    CultureInfo.InvariantCulture,
                    $"Nothing else holds {size((long)native)} of {measure} native memory, {share} of the {size((long)privateBytes)} private memory, and the dump lacks {size((long)missing)} more of it; if enough of those pages hold data, they make a finding.");
                return new Inconclusive(OutcomeReason.MemoryNotInDump, Lacks(Bytes)) { ExactReason = Lacks(ExactBytes) };
            case false:
                string evenIf = missing > 0 ? ", even if those pages hold data" : "";
                string TooLittle(Func<long, string> size) => string.Create(
                    CultureInfo.InvariantCulture,
                    $"Nothing else holds {size((long)native)} of {measure} native memory, {share} of the {size((long)privateBytes)} private memory{(missing > 0 ? $", not counting {size((long)missing)} of it that the dump lacks" : "")}; a finding needs at least {size((long)MinBytes)} and {MinPercent}% of it{evenIf}.");
                return new RuledOut(TooLittle(Bytes)) { ExactReason = TooLittle(ExactBytes) };
        }

        string Lacking(Func<long, string> size) => missing > 0 ? $"; the dump lacks {size((long)missing)} more of it, which may hold data" : "";
        long managed = (long)(report.Categories.FirstOrDefault(static c => c.Category == MemoryCategory.ManagedHeap)?.Bytes ?? 0);
        string nativeId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{Bytes((long)native)} of {measure} native memory belongs to no managed heap, runtime heap, thread stack, image or mapped file{Lacking(Bytes)}",
            ExactTitle = $"{ExactBytes((long)native)} of {measure} native memory belongs to no managed heap, runtime heap, thread stack, image or mapped file{Lacking(ExactBytes)}",
            Name = "unclaimed-native-bytes",
            Value = (long)native,
            Unit = CounterUnit.Bytes,
        });
        string shareId = context.AddEvidence(new CounterEvidence
        {
            Title = $"It is {share} of the {Bytes((long)privateBytes)} private memory",
            ExactTitle = $"It is {share} of the {ExactBytes((long)privateBytes)} private memory",
            Name = "share-of-private-memory",
            Value = nativeShare.Percent,
            Unit = CounterUnit.Percent,
        });
        string managedId = context.AddEvidence(new CounterEvidence
        {
            Title = $"The managed heap is {Bytes(managed)}",
            ExactTitle = $"The managed heap is {ExactBytes(managed)}",
            Name = "managed-heap-bytes",
            Value = managed,
            Unit = CounterUnit.Bytes,
        });
        string largestId = context.AddEvidence(new CounterEvidence
        {
            Title = $"The contiguous block with the most of it holds {Bytes((long)largestBytes)}, at {Hex.Address(largest.Start)}",
            ExactTitle = $"The contiguous block with the most of it holds {ExactBytes((long)largestBytes)}, at {Hex.Address(largest.Start)}",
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
            evidenceIds: [nativeId, shareId, managedId, largestId],
            doubt: "One dump cannot tell a leak from a native cache that works as intended: compare it with a dump taken later under the same load.");
        return new Detected([finding]);
    }
}
