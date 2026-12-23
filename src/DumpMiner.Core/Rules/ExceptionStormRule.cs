// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0012: many exceptions of one type, thrown in one method, were dropped since the last garbage collection.</summary>
internal sealed class ExceptionStormRule : IRule
{
    /// <summary>
    /// Fewer dropped exceptions of one type thrown in one method are not reported. At about 4 microseconds and 0.6 KiB
    /// each, this many throws took at least 4 ms of CPU and left 0.6 MiB of garbage since the last collection.
    /// </summary>
    internal const int MinDropped = 1_000;

    /// <summary>
    /// The most the process can have allocated since the last collection for each dropped exception for a finding of
    /// medium confidence: about a hundred times what a thrown exception allocates itself.
    /// </summary>
    internal const long DenseBytes = 64 * 1024;

    // Dropped exceptions whose addresses the evidence names.
    private const int NamedAddresses = 3;

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0012",
        Title = "Exception storm",
        Problem = "exception-storm",
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports exceptions of one type, thrown in one method, that the process dropped since the last garbage "
            + $"collection: {Count(MinDropped)} or more of them, still on the heap as unreachable objects of generation 0. "
            + "Each throw costs microseconds of CPU to capture the stack and unwind it, so this many usually means "
            + "exceptions used for control flow, or a failing call retried in a tight loop. An exception that a thrown "
            + "one holds as its inner exception is counted with that one, and exceptions that were never thrown are not "
            + $"counted. One finding per type and method, at most {MaxFindings}, the most first. A dump has no clock, so "
            + "the exceptions are compared with what the process allocated since that collection: when it allocated "
            + $"more than {Bytes(DenseBytes)} for each of them, the finding has low confidence.",
        MessageFormat = CompositeFormat.Parse("{0} {1} objects were thrown in {2} and dropped since the last garbage collection, one for every {3} the process allocated since then."),
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        // Counts over part of the heap would understate a storm.
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        ClrHeap clrHeap = context.Runtime.Heap;
        HeapGraph heap = context.Heap;
        List<ClrException> live = [];
        List<ClrException> dead = [];
        DacProcess? dac = context.Session?.Dac;
        HashSet<ulong> inner = [];
        foreach (ClrObject obj in context.Instances.Of(InstanceKind.Exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (obj.AsException() is not { } exception)
            {
                continue;
            }

            (heap.IsLive(obj.Address) ? live : dead).Add(exception);

            // A thrown exception's inner exception is part of its failure; one that code only wraps, as a faulted task
            // does in its AggregateException, still counts by itself.
            if (exception.Inner is { } held && SiteOf(exception, dac) is not null)
            {
                inner.Add(held.Address);
            }
        }

        // Unreachable exceptions of older generations lived through a collection, so they were thrown before it, as a
        // log's evicted errors are.
        Dictionary<Site, List<ClrException>> dropped = [];
        int older = 0;
        foreach (ClrException exception in dead)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (inner.Contains(exception.Address) || SiteOf(exception, dac) is not { } site)
            {
                continue;
            }

            if (clrHeap.GetSegmentByAddress(exception.Address)?.GetGeneration(exception.Address) == Generation.Generation0)
            {
                (CollectionsMarshal.GetValueRefOrAddDefault(dropped, site, out _) ??= []).Add(exception);
            }
            else
            {
                older++;
            }
        }

        // Generation 0 holds what was allocated since the last collection.
        long allocated = clrHeap.Segments.Sum(static s => (long)s.Generation0.Length);
        List<KeyValuePair<Site, List<ClrException>>> largest = [.. dropped
            .OrderByDescending(static g => g.Value.Count)
            .ThenBy(static g => g.Key.Type, StringComparer.Ordinal)
            .ThenBy(static g => g.Key.Method, StringComparer.Ordinal)];
        if (largest is not [{ Value.Count: >= MinDropped }, ..])
        {
            return RuleOut(largest, older, allocated);
        }

        List<KeyValuePair<Site, List<ClrException>>> storms = [.. largest.TakeWhile(static g => g.Value.Count >= MinDropped).Take(MaxFindings)];

        // The exceptions of the same type and method that are still referenced, by the threads throwing them or by the program.
        HashSet<string> types = [.. storms.Select(static g => g.Key.Type)];
        Dictionary<Site, HashSet<string>> referenced = [];
        foreach (ClrException exception in live)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!inner.Contains(exception.Address) && types.Contains(exception.Type.DisplayName ?? HeapGraph.UnknownType) && SiteOf(exception, dac) is { } site)
            {
                (CollectionsMarshal.GetValueRefOrAddDefault(referenced, site, out _) ??= []).Add(Hex.Address(exception.Address));
            }
        }

        string allocatedId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{Bytes(allocated)} in generation 0: what the process allocated since the last garbage collection",
            ExactTitle = $"{ExactBytes(allocated)} in generation 0: what the process allocated since the last garbage collection",
            Name = "allocated-since-collection",
            Value = allocated,
            Unit = CounterUnit.Bytes,
        });
        return new Detected([.. storms.Select(g => Report(context, heap, g.Key, g.Value, referenced.GetValueOrDefault(g.Key) ?? [], allocated, allocatedId))]);
    }

    /// <summary>
    /// Medium when the process allocated at most <see cref="DenseBytes"/> since the last collection for each dropped
    /// exception; low when the exceptions are rarer than that among what it allocated.
    /// </summary>
    internal static Confidence ConfidenceOf(int dropped, long allocatedBytes) =>
        allocatedBytes / dropped <= DenseBytes ? Confidence.Medium : Confidence.Low;

    private static Finding Report(RuleContext context, HeapGraph heap, Site site, List<ClrException> dropped, HashSet<string> referenced, long allocated, string allocatedId)
    {
        string droppedId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{Count(dropped.Count)} {site.Type} objects thrown in {site.Method} and dropped since the last garbage collection, such as "
                + RuleSupport.List([.. dropped.Take(NamedAddresses).Select(static e => Hex.Address(e.Address))]),
            Name = "dropped-exceptions",
            Value = dropped.Count,
            Unit = CounterUnit.Count,
        });

        // The threads throwing one of them cite the evidence that DM0001 cites for them.
        List<(ClrThread Thread, ExceptionEvidence Exception)> throwing = [];
        foreach (ClrThread thread in context.Runtime.Threads)
        {
            if (thread.IsAlive && context.ExceptionOf(thread) is { } exception && referenced.Contains(exception.Exception.Address))
            {
                throwing.Add((thread, exception));
            }
        }

        string stillReferenced = $"{Count(referenced.Count)} {site.Type} {(referenced.Count == 1 ? "object" : "objects")} thrown in {site.Method} {(referenced.Count == 1 ? "is" : "are")} still referenced";
        string referencedId = context.AddEvidence(new CounterEvidence
        {
            Title = (referenced.Count, throwing.Count) switch
            {
                (0, _) => $"No {site.Type} thrown in {site.Method} is still referenced",
                (_, 0) => stillReferenced,
                (_, 1) => $"{stillReferenced}, 1 of them by thread {RuleSupport.Id(throwing[0].Thread)}, which is throwing it",
                _ => $"{stillReferenced}, {Count(throwing.Count)} of them by threads {RuleSupport.List([.. throwing.Select(static t => RuleSupport.Id(t.Thread))])}, which are throwing them",
            },
            Name = "live-exceptions",
            Value = referenced.Count,
            Unit = CounterUnit.Count,
        });
        string sampleId = context.AddEvidence(new ExceptionEvidence
        {
            Title = $"{site.Type} thrown in {site.Method} and dropped",
            Exception = ClrMapping.Exception(dropped[0], context.Session?.Dac),
        });

        int unscanned = heap.UnscannedThreads.Count;
        Confidence dense = ConfidenceOf(dropped.Count, allocated);
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            GivenStackGaps(dense, unscanned),
            arguments:
            [
                new MessageArgument { Text = Count(dropped.Count), EvidenceId = droppedId },
                new MessageArgument { Text = site.Type, EvidenceId = sampleId },
                new MessageArgument { Text = site.Method, EvidenceId = sampleId },
                new MessageArgument { Text = Bytes(allocated / dropped.Count), ExactText = ExactBytes(allocated / dropped.Count), EvidenceId = allocatedId },
            ],
            subjects: [Subject.Type(site.Type), Subject.Method(site.Method)],
            evidenceIds: [droppedId, referencedId, allocatedId, sampleId, .. throwing.Select(t => context.AddEvidence(t.Exception)), .. StackGapEvidence(context, heap)],
            doubt: DoubtGivenStackGaps(
                dense == Confidence.Medium
                    ? "A dump has no clock: a process that allocates little collects rarely, so even a slow trickle of exceptions adds up to this many between two collections."
                    : "Throwing them may have cost little next to the rest of what the process did since that collection, and a dump has no clock to tell how fast they came.",
                unscanned));
    }

    private static RuledOut RuleOut(List<KeyValuePair<Site, List<ClrException>>> largest, int older, long allocated)
    {
        string Since(Func<long, string> size) => $"The process allocated {size(allocated)} since the last garbage collection"
            + (older == 0 ? "." : $", and the {Count(older)} unreachable {(older == 1 ? "exception" : "exceptions")} of older generations {(older == 1 ? "was" : "were")} thrown before it.");
        if (largest is not [var most, ..])
        {
            const string None = "No exception that was thrown and dropped since the last garbage collection is on the heap.";
            return new RuledOut($"{None} {Since(Bytes)}") { ExactReason = $"{None} {Since(ExactBytes)}" };
        }

        string largestText = Largest(most.Value.Count, most.Key.Type, most.Key.Method);
        return new RuledOut($"{largestText} {Since(Bytes)}")
        {
            ExactReason = $"{largestText} {Since(ExactBytes)}",
            Subjects = [Subject.Type(most.Key.Type), Subject.Method(most.Key.Method)],
        };
    }

    /// <summary>What the largest group of dropped exceptions holds, when it is too small for a finding.</summary>
    internal static string Largest(int dropped, string type, string method) =>
        $"At most {Count(dropped)} {type} {(dropped == 1 ? "object was" : "objects were")} thrown in {method} and dropped since the last "
        + $"garbage collection; a finding needs {Count(MinDropped)} of one type thrown in one method.";

    /// <summary>The type of an exception and the method that threw it; null for one that was never thrown.</summary>
    private static Site? SiteOf(ClrException exception, DacProcess? dac) =>
        RuleSupport.ThrowingMethod(exception, dac) is { } method ? new Site(exception.Type.DisplayName ?? HeapGraph.UnknownType, method) : null;

    private readonly record struct Site(string Type, string Method);
}
