// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Diff;
using DumpMiner.Dumps;
using DumpMiner.Engine;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// Checks each series of the generated corpus: its dumps hold what its labels say, read with ClrMD alone, and the diff
/// finds the labelled growth and nothing in the traps.
/// </summary>
public sealed class SeriesTests
{
    public static TheoryData<string> Ids => SeriesCorpusCase.Ids();

    public static TheoryData<string> IdsWithFix => SeriesCorpusCase.Ids(withFix: true);

    [Theory]
    [MemberData(nameof(Ids))]
    public void Every_dump_of_a_series_is_of_one_process(string id)
    {
        var series = SeriesCorpusCase.Load(id);
        string[] dumps = series.AfterFixPath is { } afterFix ? [.. series.StepPaths, afterFix] : [.. series.StepPaths];

        (int ProcessId, ulong RuntimeBase)[] processes = [.. dumps.Select(path =>
        {
            using OpenDump dump = series.Open(path);
            return (dump.ProcessId, dump.RuntimeBase);
        })];

        Assert.Single(processes.Distinct());

        // macOS core dumps do not record the process ID: ClrMD reads 0, and the runtime's load address alone tells.
        if (!series.IsMacOS)
        {
            Assert.True(processes[0].ProcessId > 0);
        }
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void A_series_is_in_the_order_its_dumps_were_written_where_the_dumps_record_it(string id)
    {
        var series = SeriesCorpusCase.Load(id);

        DateTimeOffset?[] captured = [.. series.StepPaths.Select(DumpOrigin.CapturedAt)];

        if (series.IsWindows)
        {
            Assert.All(captured, time => Assert.NotNull(time));
            Assert.Equal(captured.Order(), captured);
        }
        else
        {
            Assert.All(captured, time => Assert.Null(time));
        }
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Each_dump_holds_what_its_facts_say(string id)
    {
        var series = SeriesCorpusCase.Load(id);
        for (int step = 1; step <= series.StepPaths.Count; step++)
        {
            using OpenDump dump = series.Open(series.StepPaths[step - 1]);
            CheckFacts(series, dump, series.Facts(step), step);
        }

        if (series.AfterFixPath is { } afterFix)
        {
            using OpenDump dump = series.Open(afterFix);
            CheckFacts(series, dump, series.AfterFixFacts, step: 0);
        }
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Labelled_subjects_exist_in_the_last_dump(string id)
    {
        var series = SeriesCorpusCase.Load(id);
        using OpenDump dump = series.Open(series.StepPaths[^1]);

        Assert.All(series.Parsed.Grown.SelectMany(g => g.Subjects), s => Assert.True(dump.Contains(s), $"{s.Kind} {s.Id} is not in the dump"));
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void The_diff_of_the_steps_finds_the_labelled_growth_and_none_in_a_trap(string id)
    {
        var series = SeriesCorpusCase.Load(id);

        DiffReport report = DumpDiff.Compare(series.StepPaths, new DiffOptions { Top = 0 }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(
            report.Status == DiffStatus.Complete,
            string.Join("; ", report.Dumps.Where(d => !d.Compared).Select(d => $"{Path.GetFileName(d.Dump.Path)}: {d.ReasonCode}: {d.Note}")));
        Assert.Equal(series.IsMacOS ? null : true, report.SameProcess);
        string[] growing = [.. report.Types.Items.Where(t => t.Growing).Select(t => t.Type)];
        OwnerChange[] growingOwners = [.. report.Owners!.Items.Where(o => o.Growing)];
        if (series.IsTrap)
        {
            Assert.Empty(growing);
            Assert.Empty(growingOwners);
            Assert.Equal(DiffVerdictKind.NoGrowth, report.Verdict.Kind);
            return;
        }

        Assert.Equal(DiffVerdictKind.Growth, report.Verdict.Kind);
        string[] labelled = [.. series.Parsed.Grown.SelectMany(g => g.Subjects).Where(s => s.Kind == SubjectKind.Type).Select(s => s.Id)];
        Assert.All(labelled, type => Assert.Contains(type, growing));

        // Exactly the objects the series added are counted: no dead ones, none missed.
        TypeChange grown = Assert.Single(report.Types.Items, t => t.Type == Assert.Single(labelled));
        Assert.Equal(LiveCount(series.Name, series.Facts(series.StepPaths.Count)) - LiveCount(series.Name, series.Facts(1)), grown.CountDelta);

        // The owner that gained the most is the top of the chain through the labelled field, and keeps alive at least
        // every object of the labelled type the series added.
        string field = Assert.Single(series.Parsed.Grown.SelectMany(g => g.Subjects), s => s.Kind == SubjectKind.Field).Id;
        OwnerChange first = growingOwners[0];
        Assert.Null(first.Parent);
        Assert.Contains(growingOwners, o => o.Root == first.Root && o.Steps.Take(first.Steps.Count).SequenceEqual(first.Steps) && Holds(o, field));
        Assert.True(first.CountDelta >= grown.CountDelta, $"{first.CountDelta} objects gained by the owner, {grown.CountDelta} by the type");
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void A_dump_compared_with_itself_matches_every_owner(string id)
    {
        var series = SeriesCorpusCase.Load(id);
        var options = new DiffOptions { Top = 0 };
        long start = Stopwatch.GetTimestamp();

        HeapCensus[] censuses = [.. Enumerable.Range(0, 2).Select(_ => HeapCensus.Take(series.StepPaths[^1], options.Dump, TestContext.Current.CancellationToken))];

        Assert.NotEmpty(censuses[0].Heap!.Owners!.Items);
        Assert.Equal(censuses[0].Heap!.Owners!.Items, censuses[1].Heap!.Owners!.Items);
        DiffReport report = DumpDiff.Compare(censuses, options, start);
        Assert.Empty(report.Owners!.Items);
        Assert.Empty(report.Types.Items);
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void An_owner_a_static_field_or_handle_holds_keeps_its_signature_while_the_root_remains(string id)
    {
        var series = SeriesCorpusCase.Load(id);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        OwnerCensus[] censuses = [.. series.StepPaths.Select(path => HeapCensus.Take(path, new DumpOpenOptions(), cancellationToken).Heap!.Owners!)];
        HashSet<(RootKind, string)>[] roots = [.. series.StepPaths.Select(path =>
        {
            using DumpSession session = DumpSession.Open(path, new DumpOpenOptions(), cancellationToken);
            return RetainedAnalysis.Measure(session, new RetainedOptions { Top = 0, MinBytes = 0 }, cancellationToken).Roots!.Items
                .Select(static root => RootKey(root.Kind, root.Name))
                .ToHashSet();
        })];

        // Between dumps of one process a static field or handle keeps holding the same objects. Their owner changes
        // only when another root comes to reference some of them: from then on several roots keep them alive, so they
        // start an owner rooted in several roots whose chain is the tail of the old one. A root the program let go of
        // (a handle it freed, a static field it cleared) takes its owners with it, so only owners whose root is still
        // in the later dump are checked.
        List<string> lost = [];
        int checkedOwners = 0;
        foreach ((string signature, OwnerTotal owner) in censuses[0].Items.Where(o => o.Value.Root.Kind is RootKind.StaticField or RootKind.Handle))
        {
            string[] chain = Chain(censuses[0], signature);
            for (int step = 1; step < censuses.Length; step++)
            {
                if (!roots[step].Contains(RootKey(owner.Root.Kind, owner.Root.Name!)))
                {
                    continue;
                }

                checkedOwners++;
                if (!censuses[step].Items.ContainsKey(signature)
                    && !censuses[step].Items.Any(o => o.Value.Root.Kind == RootKind.Multiple && chain.AsSpan().EndsWith(Chain(censuses[step], o.Key))))
                {
                    lost.Add($"step {step + 1}: {owner.Root.Name} > {string.Join(" > ", chain)}");
                }
            }
        }

        Assert.True(checkedOwners > 100, $"only {checkedOwners} owners checked");
        Assert.Empty(lost);

        static (RootKind, string) RootKey(RootKind kind, string name) => (kind, OwnerSignature.RootKey(kind, name));
    }

    // Whether an owner's path names the field: the static field it is rooted in, or the field by which one step
    // references the next, as Namespace.Type.Field.
    private static bool Holds(OwnerChange owner, string field) =>
        (owner.Root.Kind == RootKind.StaticField && owner.Root.Name == field)
        || Enumerable.Range(1, owner.Steps.Count - 1).Any(i => owner.Steps[i].Field is { } name && $"{owner.Steps[i - 1].Type}.{name}" == field);

    // The types of an owner's chain, from the top-level owner down.
    private static string[] Chain(OwnerCensus census, string signature)
    {
        List<string> types = [];
        for (string? current = signature; current is not null; current = census.Items[current].Parent)
        {
            types.Add(census.Items[current].Step.Type);
        }

        types.Reverse();
        return [.. types];
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Censuses_taken_on_open_dumps_and_sent_as_json_compare_like_the_dumps(string id)
    {
        var series = SeriesCorpusCase.Load(id);
        var options = new DiffOptions { Top = 0 };
        long start = Stopwatch.GetTimestamp();

        HeapCensus[] censuses = [.. series.StepPaths.Select(path =>
        {
            using DumpSession session = DumpSession.Open(path, options.Dump, TestContext.Current.CancellationToken);
            string json = JsonSerializer.Serialize(HeapCensus.Take(session, TestContext.Current.CancellationToken), EngineJsonContext.Default.HeapCensus);
            return JsonSerializer.Deserialize(json, EngineJsonContext.Default.HeapCensus)!;
        })];

        Assert.Equal(
            Json(DumpDiff.Compare(series.StepPaths, options, cancellationToken: TestContext.Current.CancellationToken)),
            Json(DumpDiff.Compare(censuses, options, start)));
    }

    [Theory]
    [MemberData(nameof(IdsWithFix))]
    public void After_the_fix_the_leaked_objects_are_gone(string id)
    {
        var series = SeriesCorpusCase.Load(id);

        DiffReport report = DumpDiff.Compare([series.StepPaths[^1], series.AfterFixPath!], new DiffOptions { Top = 0 }, cancellationToken: TestContext.Current.CancellationToken);

        JsonObject last = series.Facts(series.StepPaths.Count);
        TypeChange leaked = Assert.Single(report.Types.Items, t => t.Type == last["leakedType"]!.GetValue<string>());
        Assert.Equal(-last["closedTiles"]!.GetValue<long>(), leaked.CountDelta);
        Assert.Equal(DiffVerdictKind.NoGrowth, report.Verdict.Kind);
    }

    // Live objects of the labelled type, from the facts of one step.
    private static long LiveCount(string series, JsonObject facts) => series switch
    {
        "event-subscriber-growth" => facts["openTiles"]!.GetValue<long>() + facts["closedTiles"]!.GetValue<long>(),
        _ => facts["entries"]!.GetValue<long>(),
    };

    private static void CheckFacts(SeriesCorpusCase series, OpenDump dump, JsonObject facts, int step)
    {
        switch (series.Name)
        {
            case "event-subscriber-growth":
                // Each step ends with a full collection, so the heap holds only the tiles the event keeps.
                long tiles = LiveCount(series.Name, facts);
                Assert.Equal(tiles, dump.Objects(facts["leakedType"]!.GetValue<string>()).Count());
                Assert.Equal(tiles, OpenDump.InvocationCount(dump.StaticObject(facts["retainedBy"]!.GetValue<string>())));
                break;
            case "static-collection-growth":
                // Nothing ever removes an entry, so every entry object in the heap is live.
                Assert.Equal(facts["entries"]!.GetValue<int>(), dump.Objects(facts["entryType"]!.GetValue<string>()).Count());
                Assert.Equal(facts["entries"]!.GetValue<int>(), DictionaryCount(dump.StaticObject(facts["retainedBy"]!.GetValue<string>())));
                break;
            case "singleton-cache-growth":
                Assert.Equal(facts["entries"]!.GetValue<int>(), dump.Objects(facts["entryType"]!.GetValue<string>()).Count());
                string images = facts["retainedBy"]!.GetValue<string>();
                ClrObject service = dump.StaticObject(facts["root"]!.GetValue<string>());
                Assert.Equal(facts["entries"]!.GetValue<int>(), DictionaryCount(service.ReadObjectField(images[(images.LastIndexOf('.') + 1)..])));
                break;
            case "bounded-cache-warmup":
                // Each step ends with a full collection, so the evicted thumbnails are gone.
                int cached = facts["cached"]!.GetValue<int>();
                Assert.Equal(Math.Min(facts["added"]!.GetValue<int>(), facts["capacity"]!.GetValue<int>()), cached);
                Assert.Equal(facts["added"]!.GetValue<int>() - cached, facts["evicted"]!.GetValue<int>());
                Assert.Equal(cached, dump.StaticObject(facts["retainedBy"]!.GetValue<string>()).ReadField<int>("_size"));
                Assert.Equal(cached, Arrays(dump, facts["arrayType"]!.GetValue<string>(), facts["arrayBytes"]!.GetValue<int>()).Count());
                break;
            case "steady-state":
                ClrArray ring = dump.StaticObject(facts["retainedBy"]!.GetValue<string>()).AsArray();
                int kept = facts["kept"]!.GetValue<int>();
                Assert.Equal(kept, ring.Length);
                ClrObject[] summaries = [.. Enumerable.Range(0, ring.Length).Select(ring.GetObjectValue)];
                Assert.All(summaries, o => Assert.Equal(facts["summaryType"]!.GetValue<string>(), o.Type?.DisplayName));

                // The ring holds the last requests handled, so its newest has the last ID.
                Assert.Equal(facts["handled"]!.GetValue<long>() - 1, summaries.Max(o => o.ReadField<long>("<Id>k__BackingField")));
                break;
            case "allocation-churn":
                // No collection ran since the first step, so every buffer of every batch is still in the heap, dead.
                Assert.True(facts["noGCRegion"]!.GetValue<bool>());
                Assert.Equal(series.Facts(1)["gen0Collections"]!.GetValue<int>(), facts["gen0Collections"]!.GetValue<int>());
                long garbage = dump.Objects(facts["arrayType"]!.GetValue<string>()).Sum(o => (long)o.Size);
                Assert.True(garbage >= facts["batches"]!.GetValue<long>() * facts["garbageBytesPerBatchAtLeast"]!.GetValue<long>(), $"only {garbage} bytes of arrays");
                break;
            case "finalizer-order" when step % 2 == 1:
                // The round waits in the queue, dead, behind the gate whose finalizer holds the finalizer thread.
                string pattern = facts["pattern"]!.GetValue<string>();
                Assert.Equal(pattern.Count(c => c != 'C'), dump.Objects(facts["queuedType"]!.GetValue<string>()).Count());
                Assert.Equal(pattern.Count(c => c == 'C'), dump.Objects(facts["criticalType"]!.GetValue<string>()).Count());
                break;
            case "finalizer-order":
                // Every finalizer of the round ran once, but the one turned off, and no collection moved the queue's
                // entries from the dump before to the end of the run.
                string round = series.Facts(step - 1)["pattern"]!.GetValue<string>();
                Assert.Equal(0, facts["collectionsSinceDump"]!.GetValue<int>());
                Assert.Equal(
                    Enumerable.Range(0, round.Length).Where(i => round[i] != 'S'),
                    facts["ran"]!.AsArray().Select(i => i!.GetValue<int>()).Order());
                break;
            default:
                Assert.Fail($"No check for the facts of {series.Name}; add one.");
                break;
        }
    }

    // Entries in a Dictionary<TKey, TValue>.
    private static int DictionaryCount(ClrObject dictionary) => dictionary.ReadField<int>("_count") - dictionary.ReadField<int>("_freeCount");

    private static IEnumerable<ClrObject> Arrays(OpenDump dump, string type, int length) =>
        dump.Objects(type).Where(o => o.AsArray().Length == length);

    private static string Json(DiffReport report) =>
        JsonSerializer.Serialize(report with { Timing = new DiffTiming { TotalMs = 0, DumpMs = [] } }, AnalysisJsonContext.Default.DiffReport);
}
