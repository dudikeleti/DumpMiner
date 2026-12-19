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
        Assert.Equal(runtime.Heap.SubHeaps.Select(h => h.Index), report.Queues.Select(q => q.Heap));
        foreach (FinalizationQueueLayout queue in report.Queues)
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
            FinalizationQueueRange part = Assert.Single(report.Queues.Single(q => q.Heap == obj.Heap).Parts, p => Parse(p.Start) <= Parse(obj.Slot) && Parse(obj.Slot) < Parse(p.End) && p.Count > 0);
            Assert.True(obj.Part == part.Part, $"{obj.Type} at {obj.Address}: slot {obj.Slot} is in the {part.Part} part, not {obj.Part}.");
            Assert.Equal(Parse(obj.Address), memory.ReadPointer(Parse(obj.Slot)));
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
            Age(o.Generation) >= Age(o.Part) && (o.Part != FinalizationQueuePart.LargeObjectHeap || o.Generation == ObjectGeneration.Large),
            $"{o.Type} at {o.Address}, in {o.Generation}, is in the {o.Part} part."));
        Assert.Contains(registered, o => Age(o.Generation) == Age(o.Part));
    }

    public static TheoryData<string> FinalizerOrderSeries => SeriesCorpusCase.Ids(series: "finalizer-order");

    // The finalizer-order series dumps a round of objects waiting behind a held finalizer thread, then releases the
    // thread and notes the order their finalizers ran in, with no collection in between: the order read from the dump
    // is the order they ran in.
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
            FinalizerQueueReport report = FinalizationQueues.Take(session, TestContext.Current.CancellationToken).Report(new FinalizerQueueOptions { Top = 0 });
            FinalizableObject[] round = [.. report.Objects!.Items.Where(o => types.Contains(o.Type))];
            int Index(FinalizableObject o) => session.Runtime!.Heap.GetObject(Parse(o.Address)).ReadField<int>("Index");

            Assert.Equal(pattern.Length, round.Length);
            Assert.All(round, o => Assert.True(o.Ready, $"{Index(o)} is in the {o.Part} part."));
            Assert.All(round, o => Assert.Equal(pattern[Index(o)] == 'C', o.Part == FinalizationQueuePart.ReadyCritical));
            Assert.Equal(
                Enumerable.Range(0, pattern.Length).Where(i => pattern[i] == 'S'),
                round.Where(o => o.FinalizerSuppressed).Select(Index).Order());
            Assert.Equal(
                series.Facts(step + 1)["ran"]!.AsArray().Select(i => i!.GetValue<int>()),
                round.Where(o => !o.FinalizerSuppressed).OrderBy(o => o.Order).Select(Index));
        }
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
        type is not null && (type.Name == "System.Runtime.ConstrainedExecution.CriticalFinalizerObject" || IsCritical(type.BaseType));

    private static ulong Parse(string address) => ulong.Parse(address.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
}
