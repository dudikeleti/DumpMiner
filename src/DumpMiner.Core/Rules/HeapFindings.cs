// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>Thresholds and wording shared by the rules that read the managed heap.</summary>
internal static class HeapFindings
{
    public const string MemoryLeak = "memory-leak";
    public const string MemoryGrowth = "memory-growth";

    /// <summary>Each rule reports at most this many findings, the largest first.</summary>
    public const int MaxFindings = 5;

    /// <summary>Retained memory below this is never reported, whatever its share of the heap.</summary>
    public const long MinSignificantBytes = 16 * 1024 * 1024;

    /// <summary>Retained memory below this share of the live heap, in percent, is not reported.</summary>
    public const int MinSignificantPercent = 10;

    /// <summary>The smallest size worth a finding on a heap of <paramref name="heapBytes"/>.</summary>
    public static long SignificantBytes(long heapBytes) => Math.Max(MinSignificantBytes, heapBytes * MinSignificantPercent / 100);

    /// <summary>How the significant size was chosen, for ruled-out messages, with sizes as <paramref name="size"/> writes them: <see cref="Bytes"/> unless given.</summary>
    public static string SignificantBytesReason(long heapBytes, string heap = "live heap", Func<long, string>? size = null)
    {
        size ??= Bytes;
        return string.Create(CultureInfo.InvariantCulture, $"the larger of {size(MinSignificantBytes)} and {MinSignificantPercent}% of the {heap}'s {size(heapBytes)}");
    }

    /// <summary>High when the memory is at least half of the heap it is measured against.</summary>
    public static Severity SeverityOf(long bytes, long heapBytes) => bytes * 2 >= heapBytes ? Severity.High : Severity.Medium;

    public static string Count(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>A size to the byte, as SOS prints sizes: the exact form of a text that gives sizes as <see cref="Bytes"/> rounds them.</summary>
    public static string ExactBytes(long value) => $"{Count(value)} {(value == 1 ? "byte" : "bytes")}";

    /// <summary>A size in the largest unit it fills, with one decimal. A size that rounds up to a unit is given in it: 1.0 MiB, not 1024.0 KiB.</summary>
    public static string Bytes(long value)
    {
        const double LastBelowUnit = 1023.95;
        return value switch
        {
            < 1024 => ExactBytes(value),
            <= (long)(LastBelowUnit * 1024) => string.Create(CultureInfo.InvariantCulture, $"{value / 1024.0:0.0} KiB"),
            <= (long)(LastBelowUnit * 1024 * 1024) => string.Create(CultureInfo.InvariantCulture, $"{value / (1024.0 * 1024):0.0} MiB"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{value / (1024.0 * 1024 * 1024):0.0} GiB"),
        };
    }

    /// <summary>A whole percentage, rounded down, so a part smaller than the whole never reads as 100%.</summary>
    public static double Percent(long part, long whole) => whole <= 0 ? 0 : Math.Floor(part * 100.0 / whole);

    /// <summary>A share, rounded down like <see cref="Percent"/>; one too small for a figure reads as less than the smallest, not as nothing.</summary>
    public static string Share(double part, double whole, int decimals = 0)
    {
        double steps = Math.Pow(10, decimals);
        double rounded = Math.Floor(part * (100 * steps) / whole);
        bool isLess = rounded == 0 && part > 0;
        return $"{(isLess ? "<" : "")}{((isLess ? 1 : rounded) / steps).ToString($"F{decimals}", CultureInfo.InvariantCulture)}%";
    }

    /// <summary>
    /// One step lower when the dump lacks some thread stacks: their references are not counted, so an object they
    /// share can look owned by a single referrer.
    /// </summary>
    public static Confidence GivenStackGaps(Confidence confidence, int unscannedStacks) =>
        unscannedStacks == 0 ? confidence : confidence == Confidence.High ? Confidence.Medium : Confidence.Low;

    /// <summary>
    /// The doubt of a finding whose confidence <see cref="GivenStackGaps"/> set: <paramref name="doubt"/>, the rule's
    /// own, and what the missing stacks hide. Null when there is neither.
    /// </summary>
    public static string? DoubtGivenStackGaps(string? doubt, int unscannedStacks) => unscannedStacks == 0
        ? doubt
        : $"{(doubt is null ? "" : doubt + " ")}The dump lacks the stacks of {RuleSupport.Count(unscannedStacks, "thread", "threads")}, so the references on them are not counted.";

    /// <summary>Evidence that some thread stacks were not scanned; empty when every stack was.</summary>
    public static string[] StackGapEvidence(RuleContext context, HeapGraph heap) => heap.UnscannedThreads.Count is var missing and > 0
        ?
        [
            context.AddEvidence(new CounterEvidence
            {
                Title = $"{Count(missing)} thread {(missing == 1 ? "stack is" : "stacks are")} not in the dump; the references on them were not counted",
                Name = "unscanned-thread-stacks",
                Value = missing,
                Unit = CounterUnit.Count,
            }),
        ]
        : [];

    /// <summary>The bytes <paramref name="owner"/> keeps alive by itself: a lower bound unless <paramref name="exact"/>.</summary>
    public static CounterEvidence RetainedBytes(long bytes, string owner, bool exact = false)
    {
        string Title(Func<long, string> size) => exact ? $"{size(bytes)} kept alive by {owner} alone" : $"At least {size(bytes)} kept alive by {owner}";
        return new()
        {
            Title = Title(Bytes),
            ExactTitle = Title(ExactBytes),
            Name = "retained-bytes",
            Value = bytes,
            Unit = CounterUnit.Bytes,
        };
    }

    /// <summary>
    /// The chain of references from a root to <paramref name="target"/>, as evidence; null when no chain is found
    /// within the search limit.
    /// </summary>
    public static ObjectPathEvidence? PathFromRoot(HeapGraph heap, HeapRoot root, ulong target, string title) =>
        heap.FindPath(root.Object, target) is { } path ? heap.DescribePath(root, path, title) : null;

    /// <summary>
    /// Where a recorded delegate or collection is stored: the field that references it, or the static or thread-static field when
    /// it is the root object itself; null when it is an array element or the field is unknown.
    /// </summary>
    public static string? HolderField(HeapGraph heap, HeapRoot root, ulong address, ulong referrer) => referrer == 0
        ? root.IsField ? root.Name : null
        : heap.FieldId(referrer, address);

    /// <summary>The field subjects of a holder and of the static or thread-static field above it, without duplicates.</summary>
    public static IEnumerable<Subject> FieldSubjects(string? holder, HeapRoot root)
    {
        if (holder is not null)
        {
            yield return Subject.Field(holder);
        }

        if (root.IsField && root.Name != holder)
        {
            yield return Subject.Field(root.Name);
        }
    }

    /// <summary>The objects at <paramref name="addresses"/> as a counter lists them: the first by address.</summary>
    public static IReadOnlyList<ObjectRef> FirstObjects(ClrHeap heap, IEnumerable<ulong> addresses) =>
        [.. addresses.Order().Take(CounterEvidence.MaxObjects).Select(a => new ObjectRef { Address = Hex.Address(a), Type = heap.GetObjectType(a)?.DisplayName ?? HeapGraph.UnknownType })];

    /// <summary>
    /// The lowest addresses of a set too large to keep, as <see cref="CounterEvidence.Objects"/> lists them: at most
    /// <see cref="CounterEvidence.MaxObjects"/> are kept, the highest dropped first.
    /// </summary>
    public sealed class FirstAddresses
    {
        private readonly PriorityQueue<ulong, ulong> _kept = new(CounterEvidence.MaxObjects + 1, Comparer<ulong>.Create(static (a, b) => b.CompareTo(a)));

        public void Add(ulong address)
        {
            if (_kept.Count < CounterEvidence.MaxObjects)
            {
                _kept.Enqueue(address, address);
            }
            else if (address < _kept.Peek())
            {
                _kept.DequeueEnqueue(address, address);
            }
        }

        public IReadOnlyList<ObjectRef> Objects(ClrHeap heap) => FirstObjects(heap, _kept.UnorderedItems.Select(static i => i.Element));
    }

    /// <summary>A type name without its namespace, for evidence titles.</summary>
    public static string ShortName(string typeName)
    {
        int generic = typeName.IndexOf('<', StringComparison.Ordinal);
        int dot = typeName.LastIndexOf('.', generic < 0 ? typeName.Length - 1 : generic);
        return typeName[(dot + 1)..];
    }
}
