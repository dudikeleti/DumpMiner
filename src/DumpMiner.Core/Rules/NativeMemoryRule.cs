// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;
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

    // The most of the process's memory read for pointers into native allocations: about a second per few GiB.
    internal const ulong MaxScanBytes = 32UL << 30;

    // What the finding says about the allocations needs this share of the native memory, so that it names what matters.
    private const int MinShareOfNative = 10;

    private static readonly CompositeFormat Lost = CompositeFormat.Parse("{0} of native memory, {1} of the process's private memory, belongs to no managed heap, runtime heap, thread stack, image or mapped file; the managed heap is {2}, and the largest block of the native memory is {3} at {4}. Nothing points to the start of {5} of it, {6}: no word of the process's memory outside objects the GC can free, no live stack slot and no register holds the address the allocator handed out or one up to a page past it, so the program kept no pointer to free it with.");
    private static readonly CompositeFormat Held = CompositeFormat.Parse("{0} of native memory, {1} of the process's private memory, belongs to no managed heap, runtime heap, thread stack, image or mapped file; the managed heap is {2}, and the largest block of the native memory is {3} at {4}. Objects of type {5} hold pointers into {6} of it.");
    private static readonly CompositeFormat LostAndHeld = CompositeFormat.Parse("{0} of native memory, {1} of the process's private memory, belongs to no managed heap, runtime heap, thread stack, image or mapped file; the managed heap is {2}, and the largest block of the native memory is {3} at {4}. Nothing points to the start of {5} of it, {6}: no word of the process's memory outside objects the GC can free, no live stack slot and no register holds the address the allocator handed out or one up to a page past it, so the program kept no pointer to free it with. Objects of type {7} hold pointers into {8} of it.");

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
        OtherMessageFormats = [Lost, Held, LostAndHeld],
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
                    $"Nothing else holds {size((long)native)} of {measure} native memory, {share} of the {size((long)privateBytes)} of private memory, and the dump lacks {size((long)missing)} more of it; if enough of those pages hold data, they make a finding.");
                return new Inconclusive(OutcomeReason.MemoryNotInDump, Lacks(Bytes)) { ExactReason = Lacks(ExactBytes) };
            case false:
                string evenIf = missing > 0 ? ", even if those pages hold data" : "";
                string TooLittle(Func<long, string> size) => string.Create(
                    CultureInfo.InvariantCulture,
                    $"Nothing else holds {size((long)native)} of {measure} native memory, {share} of the {size((long)privateBytes)} of private memory{(missing > 0 ? $", not counting {size((long)missing)} of it that the dump lacks" : "")}; a finding needs at least {size((long)MinBytes)} and {MinPercent}% of it{evenIf}.");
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
            Title = $"It is {share} of the {Bytes((long)privateBytes)} of private memory",
            ExactTitle = $"It is {share} of the {ExactBytes((long)privateBytes)} of private memory",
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

        List<MessageArgument> arguments =
        [
            new MessageArgument { Text = Bytes((long)native), ExactText = ExactBytes((long)native), EvidenceId = nativeId },
            new MessageArgument { Text = share, EvidenceId = shareId },
            new MessageArgument { Text = Bytes(managed), ExactText = ExactBytes(managed), EvidenceId = managedId },
            new MessageArgument { Text = Bytes((long)largestBytes), ExactText = ExactBytes((long)largestBytes), EvidenceId = largestId },
            new MessageArgument { Text = Hex.Address(largest.Start), EvidenceId = largestId },
        ];
        List<string> evidenceIds = [nativeId, shareId, managedId, largestId];
        List<Subject> subjects = [];
        CompositeFormat? format = null;
        string doubt = "One dump cannot tell a leak from a native cache that works as intended: compare it with a dump taken later under the same load.";
        // An unreachable object frees nothing it points to unless its type has a finalizer, which runs before the GC frees
        // it; any other unreachable object is garbage, and its words count no more than free space does.
        Func<ClrObject, bool>? holds = context.MayMarkHeap ? o => context.Heap.IsLive(o.Address) || o.Type?.IsFinalizable == true : null;
        if (context.MemoryMap is { } map && Allocations(context.Runtime, map, blocks, holds, cancellationToken) is { } scan)
        {
            ulong floor = native * MinShareOfNative / 100;
            foreach ((ulong size, IReadOnlyList<NativeAllocation> group) in SizeGroups(scan.Allocations, floor))
            {
                int count = group.Count;
                evidenceIds.Add(context.AddEvidence(new CounterEvidence
                {
                    Title = $"{count} allocations of {Bytes((long)size)} each hold {Bytes((long)(size * (ulong)count))} of it",
                    ExactTitle = $"{count} allocations of {ExactBytes((long)size)} each hold {ExactBytes((long)(size * (ulong)count))} of it",
                    Name = "native-allocations-of-one-size",
                    Value = count,
                    Unit = CounterUnit.Count,
                    Allocations = Refs(group),
                }));
            }

            (IReadOnlyList<NativeAllocation> lost, ulong lostBytes, string lostText, string? lostExactText) = LostAllocations(scan);
            int lostCount = lost.Count;
            // Memory the scan did not reach can hold a pointer, so only a complete scan says that nothing does.
            if (scan.Complete && lostBytes > 0 && lostBytes >= floor)
            {
                string LostTitle(Func<long, string> size) => $"Nothing points to the start of {lostCount} of its allocations, {size((long)lostBytes)}: no word of the {size((long)scan.ScannedBytes)} of memory the dump holds outside objects the GC can free, no live stack slot and no register holds the address the allocator handed out or one up to a page past it";
                string lostId = context.AddEvidence(new CounterEvidence
                {
                    Title = LostTitle(Bytes),
                    ExactTitle = LostTitle(ExactBytes),
                    Name = "unreferenced-native-bytes",
                    Value = (long)lostBytes,
                    Unit = CounterUnit.Bytes,
                    Allocations = Refs(lost),
                });
                evidenceIds.Add(lostId);
                arguments.Add(new MessageArgument { Text = Bytes((long)lostBytes), ExactText = ExactBytes((long)lostBytes), EvidenceId = lostId });
                arguments.Add(new MessageArgument { Text = lostText, ExactText = lostExactText, EvidenceId = lostId });
                format = Lost;
                doubt = "Native code can keep a pointer in a form DumpMiner does not read, such as an offset or an encoded value, or in memory the dump lacks: compare with a dump taken later to see whether these allocations stay.";
            }

            List<(string Type, ulong Bytes, List<ClrObject> Objects)> holders = HolderTypes(scan, floor);
            foreach ((string type, ulong bytes, List<ClrObject> objects) in holders)
            {
                string HeldTitle(Func<long, string> size) => $"{objects.Count}{(objects.Count >= NativeAllocations.MaxHolders ? " or more" : string.Empty)} objects of type {type} hold pointers into {size((long)bytes)} of it";
                string heldId = context.AddEvidence(new CounterEvidence
                {
                    Title = HeldTitle(Bytes),
                    ExactTitle = HeldTitle(ExactBytes),
                    Name = "native-memory-held-by-type",
                    Value = objects.Count,
                    Unit = CounterUnit.Count,
                    Objects = [.. objects.OrderBy(static o => o.Address).Take(CounterEvidence.MaxObjects).Select(static o => new ObjectRef { Address = Hex.Address(o.Address), Type = o.Type?.DisplayName ?? HeapGraph.UnknownType })],
                });
                evidenceIds.Add(heldId);
                subjects.Add(Subject.Type(type));
                if (subjects.Count == 1)
                {
                    arguments.Add(new MessageArgument { Text = type, EvidenceId = heldId });
                    arguments.Add(new MessageArgument { Text = Bytes((long)bytes), ExactText = ExactBytes((long)bytes), EvidenceId = heldId });
                    format = format is null ? Held : LostAndHeld;
                }
            }
        }

        Finding finding = context.CreateFinding(
            FindingRole.Cause,
            SeverityOf((long)native, (long)privateBytes),
            Confidence.Medium,
            arguments: arguments,
            subjects: subjects,
            evidenceIds: evidenceIds,
            messageFormat: format,
            doubt: doubt);
        return new Detected([finding]);
    }

    /// <summary>
    /// The allocations of the native memory and what points into them, a word in a managed object counting only where
    /// <paramref name="holds"/> says the object holds it; null when the dump cannot tell them apart.
    /// </summary>
    internal static NativeAllocationScan? Allocations(ClrRuntime runtime, DumpMemoryMap map, IReadOnlyList<NativeBlock> blocks, Func<ClrObject, bool>? holds, CancellationToken cancellationToken)
    {
        DataTarget target = runtime.DataTarget;
        IDataReader reader = target.DataReader;
        if (reader.PointerSize != 8)
        {
            return null;
        }

        bool glibc = target.EnumerateModules().Any(static m => Path.GetFileName(m.FileName) == "libc.so.6");
        List<NativeAllocation> allocations = NativeAllocations.Split(blocks, map, reader.Read, glibc);
        var threads = new List<(AddressRange, ulong, ulong[])>();
        byte[] buffer = new byte[ThreadRegisters.ContextSize];
        foreach (uint id in reader is IThreadReader threadReader ? threadReader.EnumerateOSThreadIds() : [])
        {
            if (ThreadRegisters.Read(reader, id, buffer) is var (stackPointer, registers))
            {
                threads.Add((map.RegionAt(stackPointer)?.Range ?? default, stackPointer, registers));
            }
        }

        return NativeAllocations.Scan(allocations, map.Held, MemoryComposition.GcMemory(runtime), reader.Read, threads, runtime.Heap, holds, MaxScanBytes, cancellationToken);
    }

    /// <summary>
    /// Sizes that two or more allocations share and that hold at least <paramref name="floor"/> bytes, the most bytes
    /// first, each with its allocations.
    /// </summary>
    internal static IEnumerable<(ulong Size, IReadOnlyList<NativeAllocation> Allocations)> SizeGroups(IReadOnlyList<NativeAllocation> allocations, ulong floor) => allocations
        .Where(static a => a.Kind != NativeAllocationKind.Block)
        .GroupBy(static a => a.Range.Length)
        .Select(static g => (Size: g.Key, Allocations: (IReadOnlyList<NativeAllocation>)[.. g]))
        .Where(g => g.Allocations.Count >= 2 && g.Size * (ulong)g.Allocations.Count >= floor)
        .OrderByDescending(static g => g.Size * (ulong)g.Allocations.Count)
        .Take(3);

    /// <summary>The allocations as a counter lists them: the first by address, each where it starts and where the program's memory does.</summary>
    private static NativeAllocationRef[] Refs(IEnumerable<NativeAllocation> allocations) =>
        [.. allocations
            .OrderBy(static a => a.Range.Start)
            .Take(CounterEvidence.MaxAllocations)
            .Select(static a => new NativeAllocationRef { Start = Hex.Address(a.Range.Start), Address = Hex.Address(a.Range.Start + a.HeaderBytes), SizeBytes = (long)a.Range.Length })];

    /// <summary>
    /// The allocations nothing points to the start of, and how the finding names them, as "64 allocations of 4.0 MiB",
    /// and with the size to the byte (null when the name states no size).
    /// </summary>
    internal static (IReadOnlyList<NativeAllocation> Allocations, ulong Bytes, string Text, string? ExactText) LostAllocations(NativeAllocationScan scan)
    {
        // Only what an allocator handed out: a block that is not split holds allocations of its own, and other address
        // space can be the system's, which it reaches in ways the scan does not read.
        List<NativeAllocation> lost = [.. scan.Allocations.Where((a, i) => a.HandedOut && scan.References[i].Words == 0)];
        ulong bytes = lost.Aggregate(0UL, static (sum, a) => sum + a.Range.Length);
        bool oneSize = lost.Select(static a => a.Range.Length).Distinct().Count() == 1;
        string Text(Func<long, string> size) => oneSize
            ? $"{lost.Count} allocation{(lost.Count == 1 ? string.Empty : "s")} of {size((long)lost[0].Range.Length)}"
            : $"{lost.Count} allocations";
        return (lost, bytes, Text(Bytes), oneSize ? Text(ExactBytes) : null);
    }

    /// <summary>The types of the live objects that point into allocations holding at least <paramref name="floor"/> bytes, the most bytes first.</summary>
    internal static List<(string Type, ulong Bytes, List<ClrObject> Objects)> HolderTypes(NativeAllocationScan scan, ulong floor)
    {
        var types = new Dictionary<string, (ulong Bytes, List<ClrObject> Objects)>(StringComparer.Ordinal);
        for (int i = 0; i < scan.Allocations.Count; i++)
        {
            foreach (var group in scan.References[i].Holders.GroupBy(static o => o.Type?.DisplayName ?? HeapGraph.UnknownType))
            {
                (ulong bytes, List<ClrObject> objects) = types.GetValueOrDefault(group.Key, (0, []));
                objects.AddRange(group.Where(o => !objects.Contains(o)));
                types[group.Key] = (bytes + scan.Allocations[i].Range.Length, objects);
            }
        }

        return [.. types.Where(t => t.Value.Bytes >= floor).OrderByDescending(static t => t.Value.Bytes).Take(3).Select(static t => (t.Key, t.Value.Bytes, t.Value.Objects))];
    }
}
