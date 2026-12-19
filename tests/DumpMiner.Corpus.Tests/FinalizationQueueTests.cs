// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The finalization queue of every corpus dump, read part by part from its fill pointers (CFinalize in gcpriv.h) and
/// checked against what the runtime and ClrMD say of the same objects.
/// </summary>
public sealed class FinalizationQueueTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_object_is_in_the_part_of_the_queue_its_state_says(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        IDataReader memory = runtime.DataTarget.DataReader;
        ulong pointerSize = (ulong)memory.PointerSize;
        FinalizerQueueReport report = FinalizationQueues.Take(session, TestContext.Current.CancellationToken).Report(new FinalizerQueueOptions { Top = 0 });
        FinalizableObject[] objects = [.. report.Objects!.Items];
        Assert.NotEmpty(objects);

        // Each heap's parts follow one another, a slot for each object.
        Assert.Equal(runtime.Heap.SubHeaps.Select(h => h.Index), report.Queues!.Select(q => q.Heap));
        foreach (FinalizationQueueLayout queue in report.Queues!)
        {
            Assert.Equal(
                [FinalizationQueuePart.Generation2, FinalizationQueuePart.Generation1, FinalizationQueuePart.Generation0, FinalizationQueuePart.ReadyCritical, FinalizationQueuePart.Ready],
                queue.Parts.Select(p => p.Part).Where(p => p != FinalizationQueuePart.LargeObjectHeap));
            foreach ((FinalizationQueueRange before, FinalizationQueueRange part) in queue.Parts.Zip(queue.Parts.Skip(1)))
            {
                Assert.Equal(before.End, part.Start);
            }

            Assert.All(queue.Parts, p => Assert.Equal((long)((Parse(p.End) - Parse(p.Start)) / pointerSize), p.Count));
        }

        // The ready objects are the ones ClrMD gives as the queue's roots: the critical part holds those whose type
        // derives from CriticalFinalizerObject, which run after the others.
        Assert.Equal(
            runtime.Heap.EnumerateFinalizerRoots().Select(r => r.Object.Address).Where(a => a != 0).Distinct().Order(),
            objects.Where(o => o.Ready).Select(o => Parse(o.Address)).Order());
        foreach (FinalizableObject obj in objects)
        {
            FinalizationQueueRange part = Assert.Single(report.Queues!.Single(q => q.Heap == obj.Heap).Parts, p => Parse(p.Start) <= Parse(obj.Slot!) && Parse(obj.Slot!) < Parse(p.End) && p.Count > 0);
            Assert.True(obj.Part == part.Part, $"{obj.Type} at {obj.Address}: slot {obj.Slot} is in the {part.Part} part, not {obj.Part}.");
            Assert.Equal(Parse(obj.Address), memory.ReadPointer(Parse(obj.Slot!)));
            Assert.Equal(obj.Part is FinalizationQueuePart.Ready or FinalizationQueuePart.ReadyCritical, obj.Ready);
            ClrType type = runtime.Heap.GetObject(Parse(obj.Address)).Type!;
            if (obj.Ready)
            {
                Assert.True(IsCritical(type) == (obj.Part == FinalizationQueuePart.ReadyCritical), $"{obj.Type} is in the {obj.Part} part.");
            }

            Assert.True(memory.Read(Parse(obj.Address) - 4, out uint header));
            Assert.Equal((header & 0x40000000) != 0, obj.FinalizerSuppressed);
        }

        // The finalizer thread takes them one after another: each ready object has its own place.
        Assert.Equal(Enumerable.Range(1, (int)report.Ready).Select(i => (long?)i), objects.Where(o => o.Ready).Select(o => o.Order).Order());
        Assert.All(objects.Where(o => !o.Ready), o => Assert.Null(o.Order));
    }

    // A collection moves a registered object's slot to the part of the generation it promotes the object to
    // (CFinalize::UpdatePromotedGenerations), so no object is younger than its part. One can be older: GC.ReRegisterForFinalize
    // registers it in generation 0's part whatever its generation, as System.Gen2GcCallback does from its finalizer, until
    // the next collection moves it.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_registered_object_is_no_younger_than_its_part(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        FinalizerQueueReport report = FinalizationQueues.Take(session, TestContext.Current.CancellationToken).Report(new FinalizerQueueOptions { Top = 0 });
        FinalizableObject[] registered = [.. report.Objects!.Items.Where(o => !o.Ready)];

        Assert.All(registered, o => Assert.True(
            Age(o.Generation) >= Age(o.Part!.Value) && (o.Part != FinalizationQueuePart.LargeObjectHeap || o.Generation == ObjectGeneration.Large),
            $"{o.Type} at {o.Address}, in {o.Generation}, is in the {o.Part} part."));
        Assert.Contains(registered, o => Age(o.Generation) == Age(o.Part!.Value));
    }

    public static TheoryData<string> FinalizerOrderSeries => SeriesCorpusCase.Ids(series: "finalizer-order");

    // The finalizer-order series dumps a round of objects waiting behind a held finalizer thread, then releases the
    // thread and notes the order their finalizers ran in, with no collection in between. The order read from the dump
    // is the order they ran in, but for one thing a dump cannot hold: each object with a finalizer registered after it,
    // by any thread, moves the first entry of the ready part and of the critical part to its end, where the thread
    // takes it next (CFinalize::RegisterForFinalization). The next dump holds those objects, registered, so the order
    // read must give the order run with no more such moves than objects were registered in between, and with none
    // registered, exactly.
    [Theory]
    [MemberData(nameof(FinalizerOrderSeries))]
    public void The_finalizers_run_in_the_order_read_from_the_queue(string id)
    {
        var series = SeriesCorpusCase.Load(id);
        Assert.True(series.StepPaths.Count >= 2);
        for (int step = 1; step < series.StepPaths.Count; step += 2)
        {
            JsonObject facts = series.Facts(step);
            string pattern = facts["pattern"]!.GetValue<string>();
            string[] types = [facts["queuedType"]!.GetValue<string>(), facts["criticalType"]!.GetValue<string>()];
            using var session = DumpSession.Open(series.StepPaths[step - 1], new DumpOpenOptions(), TestContext.Current.CancellationToken);
            FinalizableObject[] queue = Queue(session);
            FinalizableObject[] round = [.. queue.Where(o => types.Contains(o.Type))];
            int Index(FinalizableObject o) => session.Runtime!.Heap.GetObject(Parse(o.Address)).ReadField<int>("Index");

            Assert.Equal(pattern.Length, round.Length);
            Assert.All(round, o => Assert.True(o.Ready, $"{Index(o)} is in the {o.Part} part."));
            Assert.All(round, o => Assert.Equal(pattern[Index(o)] == 'C', o.Part == FinalizationQueuePart.ReadyCritical));
            Assert.Equal(
                Enumerable.Range(0, pattern.Length).Where(i => pattern[i] == 'S'),
                round.Where(o => o.FinalizerSuppressed is true).Select(Index).Order());

            // Each part as it lies in memory, the thread's next one last; the round's objects that run by their index,
            // the others, and the one whose finalizer is off, unseen.
            int?[] Part(FinalizationQueuePart part) => [.. queue
                .Where(o => o.Part == part)
                .OrderByDescending(o => o.Order)
                .Select(o => types.Contains(o.Type) && o.FinalizerSuppressed is false ? Index(o) : (int?)null)];
            int[] ran = [.. series.Facts(step + 1)["ran"]!.AsArray().Select(i => i!.GetValue<int>())];

            using var next = DumpSession.Open(series.StepPaths[step], new DumpOpenOptions(), TestContext.Current.CancellationToken);
            HashSet<string> before = [.. queue.Where(o => !o.Ready).Select(o => o.Address)];
            string[] registered = [.. Queue(next).Where(o => !o.Ready && !before.Contains(o.Address)).Select(o => o.Type)];

            int? moves = Moves(Part(FinalizationQueuePart.Ready), Part(FinalizationQueuePart.ReadyCritical), ran, registered.Length);
            Assert.True(
                moves is not null,
                $"Step {step}: the finalizers ran in the order {string.Join(", ", ran)}, which the order read, " +
                $"{string.Join(", ", round.Where(o => o.FinalizerSuppressed is false).OrderBy(o => o.Order).Select(Index))}, does not give with up to " +
                $"{registered.Length} objects registered before the next dump ({string.Join(", ", registered)}).");
        }
    }

    // The rule the check above rests on, on the orders the corpus met: the parts as they lie in memory, the thread's
    // next entry last, an unseen entry (another object, or one whose finalizer is off) null.
    [Fact]
    public void The_order_read_gives_the_order_run_with_the_moves_registrations_make()
    {
        // With none: the queue's order, also when the last ready entry left is one the thread skips.
        Assert.Equal(0, Moves([null, 6, 7, 9, 11, 0, 1, 3], [8, 10, 5, 2], [3, 1, 0, 11, 9, 7, 6, 2, 5, 10, 8], limit: 0));

        // One registration before the first entry is taken and one before the second: the first two come first.
        Assert.Equal(2, Moves([0, 1, 3, null, 6, 7, 9, 11], [], [0, 1, 11, 9, 7, 6, 3], limit: 4));
        Assert.Null(Moves([0, 1, 3, null, 6, 7, 9, 11], [], [0, 1, 11, 9, 7, 6, 3], limit: 1));

        // A registration moves the first entry of the critical part too.
        Assert.Equal(1, Moves([], [5, 8, 2], [5, 2, 8], limit: 1));

        // The reverse of the queue's order takes a move before every entry but the last: 3 here, more than the limit.
        Assert.Null(Moves([0, 1, 3, 6], [], [0, 1, 3, 6], limit: 2));
    }

    private static FinalizableObject[] Queue(DumpSession session) =>
        [.. FinalizationQueues.Take(session, TestContext.Current.CancellationToken).Report(new FinalizerQueueOptions { Top = 0 }).Objects!.Items];

    // The fewest registrations, up to the limit, after which the finalizer thread, taking the last entry of the ready
    // part each time and of the critical part once the ready one is empty, runs the objects given by index in the order
    // given; null when none does. A registration moves the first entry of each part to its end.
    private static int? Moves(int?[] ready, int?[] critical, int[] ran, int limit)
    {
        HashSet<string> seen = [];
        for (int moves = 0; moves <= limit; moves++)
        {
            seen.Clear();
            if (Runs(ready, critical, 0, moves))
            {
                return moves;
            }
        }

        return null;

        bool Runs(int?[] readyLeft, int?[] criticalLeft, int done, int movesLeft)
        {
            if (readyLeft.Length == 0 && criticalLeft.Length == 0)
            {
                return done == ran.Length;
            }

            // An unseen entry is written "?", so that a part holding only one is not taken for an empty part.
            if (!seen.Add($"{Key(readyLeft)}|{Key(criticalLeft)}|{done}|{movesLeft}"))
            {
                return false;
            }

            bool fromReady = readyLeft.Length > 0;
            int? taken = fromReady ? readyLeft[^1] : criticalLeft[^1];
            if ((taken is null || (done < ran.Length && ran[done] == taken))
                && Runs(fromReady ? readyLeft[..^1] : readyLeft, fromReady ? criticalLeft : criticalLeft[..^1], done + (taken is null ? 0 : 1), movesLeft))
            {
                return true;
            }

            return movesLeft > 0 && Runs([.. readyLeft.Skip(1), .. readyLeft.Take(1)], [.. criticalLeft.Skip(1), .. criticalLeft.Take(1)], done, movesLeft - 1);
        }

        static string Key(int?[] part) => string.Join(',', part.Select(static i => i?.ToString(CultureInfo.InvariantCulture) ?? "?"));
    }

    private static int Age(ObjectGeneration? generation) => generation switch
    {
        ObjectGeneration.Gen0 => 0,
        ObjectGeneration.Gen1 => 1,
        ObjectGeneration.Gen2 => 2,
        ObjectGeneration.Large => 3,
        _ => throw new Xunit.Sdk.XunitException($"A registered object is in {generation}."),
    };

    private static int Age(FinalizationQueuePart part) => part switch
    {
        FinalizationQueuePart.Generation0 => 0,
        FinalizationQueuePart.Generation1 => 1,
        FinalizationQueuePart.Generation2 => 2,
        FinalizationQueuePart.LargeObjectHeap => 3,
        _ => throw new Xunit.Sdk.XunitException($"A registered object is in the {part} part."),
    };

    private static bool IsCritical(ClrType? type) =>
        type is not null && (type.DisplayName == "System.Runtime.ConstrainedExecution.CriticalFinalizerObject" || IsCritical(type.BaseType));

    private static ulong Parse(string address) => ulong.Parse(address.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
}
