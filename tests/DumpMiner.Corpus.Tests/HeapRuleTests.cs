// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Tests.Corpus;

/// <summary>Checks the heap index and the rules that read the heap against the labels and facts of every corpus dump.</summary>
public sealed class HeapRuleTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    /// <summary>Cases whose scenario keeps values that only a thread's thread-static storage holds.</summary>
    public static TheoryData<string> ThreadStorageCases => CorpusCase.Ids(static c => c.Facts.ContainsKey("threadStaticValues"));

    public static TheoryData<string> EmptiedTables => CorpusCase.Ids(static c => c.Scenario == "emptied-tables");

    [Theory]
    [MemberData(nameof(Cases))]
    public void Heap_rules_report_only_labelled_problems(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        string[] heapRules = ["DM0100", "DM0101", "DM0102", "DM0103", "DM0104", "DM0107", "DM0108", "DM0110"];

        var report = AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, new AnalysisOptions { RuleIds = heapRules.ToHashSet() }, TestContext.Current.CancellationToken);

        // A whole dump that is taken for a damaged one says here what is missing.
        Assert.True(report.Status == AnalysisStatus.Complete, $"{report.Status}: {report.Rules.FirstOrDefault(static r => r.Outcome == RuleOutcome.Inconclusive)?.Message}");
        Assert.Equal(heapRules, report.Rules.Select(r => r.RuleId).Order());
        var problems = report.Rules.Select(r => r.Problem).ToHashSet();
        var expected = corpusCase.Expected.Where(f => problems.Contains(f.Problem)).ToList();
        var allowed = corpusCase.Expected.Concat(corpusCase.Tolerated).Where(f => problems.Contains(f.Problem)).ToList();
        Assert.All(report.Findings, finding => Assert.Contains(allowed, label => label.IsMatchedBy(finding)));
        Assert.All(expected, label => Assert.Contains(report.Findings, label.IsMatchedBy));
        Assert.All(report.Rules, run => Assert.Equal(run.FindingIds.Count > 0 ? RuleOutcome.Found : RuleOutcome.RuledOut, run.Outcome));
        AssertHeapMeasurements(corpusCase, report);
    }

    [Theory]
    [MemberData(nameof(EmptiedTables))]
    public void A_table_that_does_not_only_grow_is_named_with_the_reason(string id)
    {
        const string Namespace = "DumpMiner.Corpus.Scenarios.Motorways.";
        Dictionary<string, string?> reasons = new()
        {
            ["Archive._passages"] = $"{Namespace}Archive.Bill takes items out of it",
            ["Lane._waiting"] = $"{Namespace}Sweeper.Sweep takes items out of it",
            ["Spool._printed"] = "it goes on to code that this check does not follow",
            ["Sample._kept"] = $"{Namespace}Sample.Offer looks at the number of items before it adds one",
            ["NightlyBook._passages"] = $"each run of {Namespace}NightlyBook.StartDay starts a new one",
            ["StatusPage._shown"] = $"{Namespace}StatusPage.OnReset takes items out of it",
            ["ExampleBook._examples"] = $"{Namespace}ExampleBook.Load fills it in one go",
            ["Shift._recorded"] = null,
        };
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);

        var code = new ItemCode(session, session.Runtime!);
        Assert.All(reasons, expected =>
        {
            ItemUse? use = code.Of([Namespace + expected.Key], out string? reason);
            Assert.Equal((expected.Value, expected.Value is null), (reason, use is not null));
        });

        // The rule names the largest one, and which of them that is differs from one runtime to the next.
        var report = AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, new AnalysisOptions { RuleIds = new HashSet<string> { "DM0101" } }, TestContext.Current.CancellationToken);
        string message = Assert.Single(report.Rules).Message!;
        Assert.Single(reasons, r => message.Contains($" {Namespace}{r.Key} keeps ", StringComparison.Ordinal)
            && message.EndsWith($" alive, but {r.Value ?? $"it goes with the object that has it when {Namespace}CarefulRoad.StartShift runs"}.", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_finalizer_backlog_is_linked_to_the_blocked_finalizer_that_explains_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (!corpusCase.Facts.ContainsKey("minimumQueued"))
        {
            return;
        }

        var report = new AnalysisRunner([new BlockedFinalizerStub(), new FinalizerBacklogRule()]).Analyze(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);

        Finding blocked = Assert.Single(report.Findings, f => f.RuleId == BlockedFinalizerStub.Id);
        Finding backlog = Assert.Single(report.Findings, f => f.RuleId == "DM0103");
        Assert.Equal(FindingRole.Mechanism, backlog.Role);
        CausalLink link = Assert.Single(report.Links);
        Assert.Equal((blocked.Id, backlog.Id, CausalRelation.Causes), (link.From, link.To, link.Relation));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void An_out_of_memory_crash_is_linked_to_the_fragmentation_that_contributed_to_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (!corpusCase.Facts.ContainsKey("heapHardLimit"))
        {
            return;
        }

        var report = AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, new AnalysisOptions { RuleIds = new HashSet<string> { "DM0002", "DM0104" } }, TestContext.Current.CancellationToken);

        Finding crash = Assert.Single(report.Findings, f => f.RuleId == "DM0002");
        Finding fragmentation = Assert.Single(report.Findings, f => f.RuleId == "DM0104");
        Assert.Equal(Severity.High, fragmentation.Severity);
        CausalLink link = Assert.Single(report.Links);
        Assert.Equal((fragmentation.Id, crash.Id, CausalRelation.ContributesTo), (link.From, link.To, link.Relation));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Channels_whose_readers_left_are_counted_with_those_that_still_have_one(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "event-streams-left")
        {
            return;
        }

        AnalysisReport report = AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, new AnalysisOptions { RuleIds = new HashSet<string> { "DM0100" } }, TestContext.Current.CancellationToken);

        JsonObject facts = corpusCase.Facts;
        string end = $"while {facts["watching"]} others have one: the code that read them has ended.";
        Assert.Equal(
            [
                $"{facts["others"]} channels in {facts["channelIn"]} have no reader, and only {facts["listenersIn"]} keeps them alive, {end}",
                $"{facts["others"]} channels in {facts["outboxesIn"]} have no reader, {end}",
            ],
            report.Findings.Select(static f => f.Message.Text).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_heap_index_scans_every_thread_stack(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);

        var heap = new HeapGraph(session.Runtime!, TestContext.Current.CancellationToken, session: session);

        // A Windows dump does not list a thread that started while it was written, so what the thread holds can be unknown.
        HashSet<uint> listed = [.. Assert.IsAssignableFrom<IThreadReader>(session.Target.DataReader).EnumerateOSThreadIds()];
        ClrThread[] unscanned = [.. heap.UnscannedThreads.Where(t => listed.Contains(t.OSThreadId) || session.Target.DataReader.TargetPlatform != OSPlatform.Windows)];
        Assert.True(
            unscanned.Length == 0,
            $"Not scanned: {string.Join(", ", unscanned.Select(static t => $"thread {t.ManagedThreadId} (OS {t.OSThreadId}, state {t.State})"))}; exited: {heap.ExitedThreads}");
        Assert.Contains(heap.Roots, static r => r.Kind == RootKind.Stack);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_field_root_alone_retains_what_the_scenario_built(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        JsonObject facts = corpusCase.Facts;
        long built = facts switch
        {
            _ when facts["leakedCount"] is { } count => count.GetValue<long>() * facts["bytesPerInstanceAtLeast"]!.GetValue<long>(),
            _ when (facts["capacity"] ?? facts["minimumCount"] ?? facts["arrayCount"]) is { } count && facts["arrayBytes"] is { } arrayBytes => count.GetValue<long>() * arrayBytes.GetValue<long>(),
            _ => 0,
        };
        if (built == 0)
        {
            return;
        }

        using var session = DumpSession.Open(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);
        var heap = new HeapGraph(session.Runtime!, TestContext.Current.CancellationToken, session: session);

        string name = (facts["root"] ?? facts["retainedBy"])!.GetValue<string>();
        RootKind kind = facts["rootKind"] is { } wire ? Enum.GetValues<RootKind>().Single(k => AnalysisJsonContext.Wire(k) == wire.GetValue<string>()) : RootKind.StaticField;
        var roots = heap.Roots.Where(r => r.Kind == kind && r.Name == name).ToList();

        // A thread-static field has a value on each thread that set it.
        Assert.Equal(facts["threadIds"]?.AsArray().Count ?? 1, roots.Count);
        Assert.All(roots, root => Assert.True(heap.HasSingleReferrer(root.Object), $"{name} looks shared"));

        // A stack scan counts every word that points at a live object, also a dead word that points where the GC later
        // moved a small object of the scenario: what such a word reaches is not the field's alone.
        long sharedWithStacks = BytesAlsoReachedFromStacks(session.Runtime!.Heap, heap, roots);
        Assert.True(sharedWithStacks * 2 < built, $"Stack words also reach {sharedWithStacks:N0} of the {built:N0} bytes built.");
        Assert.InRange(roots.Sum(root => heap.RetainedBytes(root.Object)), built - sharedWithStacks, heap.LiveBytes);
    }

    /// <summary>Bytes of the objects that <paramref name="roots"/> reach and that a stack word also reaches.</summary>
    private static long BytesAlsoReachedFromStacks(ClrHeap clrHeap, HeapGraph heap, IEnumerable<HeapRoot> roots)
    {
        HashSet<ulong> reached = Reach(roots.Select(static r => r.Object), static _ => true);
        HashSet<ulong> shared = Reach(heap.RootReferences.Where(r => r.Kind == RootKind.Stack && reached.Contains(r.Object)).Select(static r => r.Object), reached.Contains);
        return shared.Sum(address => (long)clrHeap.GetObject(address).Size);

        HashSet<ulong> Reach(IEnumerable<ulong> from, Func<ulong, bool> within)
        {
            HashSet<ulong> seen = [];
            Stack<ulong> pending = new(from);
            while (pending.TryPop(out ulong address))
            {
                if (seen.Add(address))
                {
                    foreach (ulong child in clrHeap.GetObject(address).EnumerateReferenceAddresses().Where(within))
                    {
                        pending.Push(child);
                    }
                }
            }

            return seen;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_value_of_a_thread_static_field_is_live(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        var heap = new HeapGraph(runtime, TestContext.Current.CancellationToken, session: session);

        // The types a module lists and those of every object on the heap, live or not, which includes the generic
        // instantiations a module does not list. A plain walk can stop early on a heap that is being changed.
        IEnumerable<ClrType> types = runtime.EnumerateModules().SelectMany(static m => m.EnumerateTypesWithStaticFields())
            .Concat(runtime.Heap.EnumerateObjects(carefully: true).Select(static o => o.Type).OfType<ClrType>())
            .DistinctBy(static t => t.MethodTable);

        // A struct field's slot holds a box of the struct, which is checked to be one.
        var values = (from type in types
                      from field in type.ThreadStaticFields
                      where field.IsObjectReference || field.ElementType == ClrElementType.Struct
                      from thread in runtime.Threads
                      where thread.IsAlive
                      let slot = field.AddressOn(thread)
                      where slot != 0
                      let value = field.IsObjectReference ? field.ReadObject(thread) : runtime.Heap.GetObject(runtime.DataTarget.DataReader.ReadPointer(slot))
                      where value.IsValid && (field.IsObjectReference || value.Type?.MethodTable == field.Type?.MethodTable)
                      select (Field: $"{type.DisplayName}.{field.Name}", value.Address, Slot: slot)).ToList();

        Assert.All(values, v => Assert.True(heap.IsLive(v.Address), $"{v.Field} holds {v.Address:x} on a thread, but the graph counts it dead"));

        // A slot in an array the graph reached is that array's reference. Any other slot is a root reference of its own,
        // also when something else reaches the value, so a walk from the roots finds every value without that path.
        HashSet<ulong> rooted = [.. heap.RootReferences.Where(static r => r.Kind == RootKind.ThreadStatic).Select(static r => r.Object)];
        Assert.All(
            values.Where(v => !InLiveObject(v.Slot)),
            v => Assert.True(rooted.Contains(v.Address), $"{v.Field} holds {v.Address:x} on a thread, but no thread-static root references it"));

        bool InLiveObject(ulong address) =>
            runtime.Heap.GetSegmentByAddress(address) is not null &&
            runtime.Heap.FindPreviousObjectOnSegment(address + 1) is { IsValid: true } start &&
            heap.IsLive(start.Address) &&
            start.Address + start.Size > address;
    }

    /// <summary>
    /// A value that only a thread's thread-static storage holds is a root on each thread that holds it, named by its
    /// field where the dump tells it: also a struct's box, and the value of a generic type that has no object.
    /// </summary>
    [Theory]
    [MemberData(nameof(ThreadStorageCases))]
    public void A_value_only_a_threads_storage_holds_is_a_root_of_that_thread(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);
        var heap = new HeapGraph(session.Runtime!, TestContext.Current.CancellationToken, session: session);
        int threads = corpusCase.Facts["threadIds"]!.AsArray().Count;

        foreach (JsonNode? value in corpusCase.Facts["threadStaticValues"]!.AsArray())
        {
            string name = value!["root"]!.GetValue<string>();
            string type = value["type"]!.GetValue<string>();
            if (corpusCase.RuntimeMajorVersion < 9 && (name.Contains('<', StringComparison.Ordinal) || name[0] == '('))
            {
                // Which field of a generic type a value is of is not told there: the array of the thread's values is held by a handle.
                Assert.Equal(threads, session.Runtime!.Heap.EnumerateObjects().Count(o => o.Type?.DisplayName == type && heap.IsLive(o.Address)));
                continue;
            }

            var roots = heap.RootReferences.Where(r => r.Kind == RootKind.ThreadStatic && r.Name == name).ToList();
            Assert.True(roots.Count == threads, $"{roots.Count} roots named {name}, not one on each of the {threads} threads");
            Assert.All(roots, root => Assert.Equal(type, heap.GetObject(root.Object).Type?.DisplayName));
            Assert.All(roots, root => Assert.True(heap.IsLive(root.Object), $"{name} holds {root.Object:x}, but the graph counts it dead"));
        }
    }

    /// <summary>
    /// The runtime leaves the addresses of the arrays it keeps thread-static values in on stacks, also of those a thread
    /// outgrew. They tell nothing of what holds a value: with all of them written to one stack, every root stays the same,
    /// also where the dump lacks the GC information that tells them from what a frame holds.
    /// </summary>
    [Theory]
    [InlineData("thread-static-cache.net10.0", false)]
    [InlineData("thread-static-cache.net10.0", true)]
    [InlineData("thread-static-cache.net11.0", false)]
    [InlineData("collection-shapes.net10.0", false)]
    [InlineData("collection-shapes.net10.0", true)]
    [InlineData("collection-shapes.net11.0", false)]
    public void Addresses_of_thread_storage_on_a_stack_make_it_the_root_of_no_value(string id, bool withoutGCInformation)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Only a Linux core and a Windows minidump can be written to.");
        Assert.SkipWhen(withoutGCInformation && !OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        var corpusCase = CorpusCase.Load(id);
        string folder = Directory.CreateTempSubdirectory("dumpminer-storage-").FullName;
        try
        {
            string original = Path.Combine(folder, "original.dmp");
            string copy = Path.Combine(folder, "dump.dmp");
            File.Copy(corpusCase.DumpPath, original);
            if (withoutGCInformation)
            {
                DumpMemory.Hide(original, FrameReferencesTests.GCInformation(corpusCase, start: true));
            }

            File.Copy(original, copy);
            (List<HeapRoot> Values, long LiveObjects) before = Read(original, (heap, runtime) =>
            {
                HashSet<ulong> values = [.. ThreadStatics(heap).Select(static r => r.Object)];
                ClrArray[] arrays = [.. runtime.Heap.EnumerateObjects().Where(o => o.Type?.DisplayName == "System.Object[]" && !heap.IsLive(o.Address)).Select(static o => o.AsArray())];
                HashSet<ulong> containers = [.. ArraysWith(arrays, values)];
                ulong[] storage = [.. containers, .. ArraysWith(arrays, containers)];
                Assert.True(storage.Length > containers.Count);
                foreach ((ulong address, ulong word) in EmptyStackWords(heap, runtime.DataTarget.DataReader).Zip(storage, static (address, word) => (address, word)))
                {
                    DumpMemory.Write(copy, address, word);
                }
            });
            (List<HeapRoot> Values, long LiveObjects) after = Read(copy);

            Assert.Equal(before.Values, after.Values);
            Assert.Equal(before.LiveObjects, after.LiveObjects);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        static List<HeapRoot> ThreadStatics(HeapGraph heap) => [.. heap.RootReferences.Where(static r => r.Kind == RootKind.ThreadStatic)];

        static (List<HeapRoot> Values, long LiveObjects) Read(string dump, Action<HeapGraph, ClrRuntime>? inspect = null)
        {
            using var session = DumpSession.Open(dump, cancellationToken: TestContext.Current.CancellationToken);
            var heap = new HeapGraph(session.Runtime!, TestContext.Current.CancellationToken, session: session);
            inspect?.Invoke(heap, session.Runtime!);
            return (ThreadStatics(heap), heap.LiveObjects);
        }

        static IEnumerable<ulong> ArraysWith(ClrArray[] arrays, HashSet<ulong> objects) =>
            arrays.Where(a => Enumerable.Range(0, a.Length).Any(i => objects.Contains(a.GetObjectValue(i).Address))).Select(static a => a.Address);

        // Words that hold nothing, between the first and the last managed frame of a stack the graph scanned.
        static IEnumerable<ulong> EmptyStackWords(HeapGraph heap, IDataReader reader)
        {
            ulong[] frames = heap.StackThreads.Values.Select(static t => ThreadWalk.Frames(t).Select(static f => f.StackPointer).ToArray()).First(static f => f.Length > 1);
            for (ulong address = frames[0]; address < frames[^1]; address += (ulong)reader.PointerSize)
            {
                if (reader.ReadPointer(address, out ulong word) && word == 0)
                {
                    yield return address;
                }
            }
        }
    }

    // The labels only tolerate large-retention and finalizer-backlog, and say nothing of sizes and counts, so the
    // numbers are checked against what each scenario built.
    private static void AssertHeapMeasurements(CorpusCase corpusCase, AnalysisReport report)
    {
        JsonObject facts = corpusCase.Facts;
        double Counter(Finding finding, string name) =>
            finding.EvidenceIds.Select(id => report.Evidence[id]).OfType<CounterEvidence>().Single(c => c.Name == name).Value;
        Finding Single(string ruleId, string subject) =>
            Assert.Single(report.Findings, f => f.RuleId == ruleId && f.Subjects.Any(s => s.Id == subject));
        long Fact(string name) => facts[name]!.GetValue<long>();
        IReadOnlyList<string> Cited(string ruleId) => report.Rules.Single(r => r.RuleId == ruleId).FindingIds;
        bool Has(params string[] names) => names.All(facts.ContainsKey);

        if (Has("leakedType", "leakedCount", "bytesPerInstanceAtLeast"))
        {
            Finding leak = Single("DM0100", facts["leakedType"]!.GetValue<string>());
            // A stale address of a subscriber or of its handler left on any stack makes it look shared, so the count
            // can only fall short. One dump of 20,000 had 17 of them, in adjacent words on the idle finalizer's stack.
            long leaked = Fact("leakedCount");
            Assert.InRange(Counter(leak, "subscribers-referenced-only-by-event"), leaked - leaked / 200, leaked);
            CounterEvidence subscribers = leak.EvidenceIds.Select(id => report.Evidence[id]).OfType<CounterEvidence>().Single(c => c.Name == "subscribers-referenced-only-by-event");
            Assert.All(subscribers.Objects!, o => Assert.Equal(facts["leakedType"]!.GetValue<string>(), o.Type));
            Assert.True(Counter(leak, "retained-bytes") >= leaked * Fact("bytesPerInstanceAtLeast"));
            Assert.Equal([leak.Id], Cited("DM0102"));
            // The note names the event once when the event is the root itself.
            string note = report.Rules.Single(r => r.RuleId == "DM0102").Message!;
            string holdingEvent = facts["retainedBy"]!.GetValue<string>();
            string root = facts["root"]?.GetValue<string>() ?? holdingEvent;
            string through = root == holdingEvent ? "" : $" through {holdingEvent}";
            Assert.Matches($"^{Regex.Escape(root)} keeps [0-9.,]+ \\S+ alive by itself{Regex.Escape(through)}, which {leak.Id} already reports\\.$", note);
        }

        if (Has("leaks", "bytesOfEachAtLeast"))
        {
            Assert.Equal(facts["leaks"]!.AsArray().Count, report.Findings.Count(static f => f.RuleId == "DM0100"));
            foreach (JsonNode? leak in facts["leaks"]!.AsArray())
            {
                Finding finding = Single("DM0100", leak!["type"]!.GetValue<string>());
                long leaked = leak["leaked"]!.GetValue<long>();
                long handlers = leak["handlersInEachEvent"]!.GetValue<long>();
                string[] events = [.. leak["events"]!.AsArray().Select(static e => e!.GetValue<string>())];

                // Stale addresses on a stack, as above.
                long fewest = leaked - 20;
                Assert.InRange(Counter(finding, "subscribers-referenced-only-by-event"), fewest, leaked);
                Assert.True(Counter(finding, "retained-bytes") >= fewest * Fact("bytesOfEachAtLeast"));
                Assert.All(events, e => Assert.Contains(e, finding.Message.Text, StringComparison.Ordinal));

                CounterEvidence[] shares = [.. finding.EvidenceIds.Select(id => report.Evidence[id]).OfType<CounterEvidence>().Where(static c => c.Name == "handlers-of-event")];
                Assert.Equal(events.Length > 1 ? events.Length : 0, shares.Length);
                Assert.All(shares, s => Assert.InRange(s.Value, fewest * handlers, leaked * handlers));

                // Each event has a path from its root to a subscriber, through its own field.
                ObjectPathEvidence[] paths = [.. finding.EvidenceIds.Select(id => report.Evidence[id]).OfType<ObjectPathEvidence>()];
                Assert.Equal(events.Length, paths.Length);
                Assert.All(events, e => Assert.Single(paths, p => p.Root.Name == e || p.Steps[1].Field == OpenDump.SplitMember(e).Member));
                Assert.All(paths, p => Assert.Equal(leak["type"]!.GetValue<string>(), p.Steps[^1].Type));
            }
        }

        if (Has("subscriptions", "leakedOfEach"))
        {
            JsonArray subscriptions = facts["subscriptions"]!.AsArray();
            Assert.Equal(subscriptions.Count, report.Findings.Count(static f => f.RuleId == "DM0100"));
            foreach (JsonNode? subscription in subscriptions)
            {
                string type = subscription!["type"]!.GetValue<string>();
                string? subscribedTo = subscription["subscribedTo"]?.GetValue<string>();
                Finding finding = Single("DM0100", type);

                // Stale addresses on a stack, as above.
                long fewest = Fact("leakedOfEach") - 20;
                Assert.InRange(Counter(finding, "subscribers-referenced-only-by-event"), fewest, Fact("leakedOfEach"));
                Assert.True(Counter(finding, "retained-bytes") >= fewest * subscription["bytesOfEachAtLeast"]!.GetValue<long>());

                // The path goes from the root to one subscriber, and leaves out the callbacks before its own.
                ObjectPathEvidence path = Assert.Single(finding.EvidenceIds.Select(id => report.Evidence[id]).OfType<ObjectPathEvidence>());
                if (subscribedTo is null)
                {
                    Assert.Contains("only by their subscriptions to the thread pool's list of registered waits,", finding.Message.Text, StringComparison.Ordinal);
                }
                else if (subscription["knownBy"]?.GetValue<string>() is { } known)
                {
                    Assert.Contains(Subject.Type(known), finding.Subjects);
                    Assert.Contains($"only by the event {known} in a GC handle,", finding.Message.Text, StringComparison.Ordinal);
                }
                else if (Has("runningJobs"))
                {
                    // The message names the field that has the callbacks, a library's own when a library has them, and
                    // the subjects name the program's field that leads there too.
                    Assert.Equal(subscribedTo, path.Root.Name);
                    Assert.Contains(Subject.Field(subscribedTo), finding.Subjects);
                    Assert.Contains(finding.Subjects, s => s.Kind == SubjectKind.Field && finding.Message.Text.Contains($" {s.Id},", StringComparison.Ordinal));
                }
                else
                {
                    Assert.Equal(subscribedTo, path.Root.Name);
                    Assert.Contains($"only by their subscriptions to {subscribedTo},", finding.Message.Text, StringComparison.Ordinal);
                }

                Assert.Equal(type, path.Steps[^1].Type);
                Assert.InRange(path.Steps.Count, 3, 20);
            }

            // Its handlers are the only collection that keeps much alive, and the leak says so already.
            if (report.Findings.SingleOrDefault(f => f.Subjects.Any(static s => s.Id.EndsWith(".Bus.Handlers", StringComparison.Ordinal))) is { } handlers)
            {
                Assert.Equal([handlers.Id], Cited("DM0101"));
                Assert.Equal([handlers.Id], Cited("DM0102"));
            }
        }

        if (Has("retainedBy", "minimumCount", "arrayBytes"))
        {
            Finding growth = Single("DM0101", facts["retainedBy"]!.GetValue<string>());
            Assert.True(Counter(growth, "collection-items") >= Fact("minimumCount"));
            Assert.True(Counter(growth, "retained-bytes") >= Fact("minimumCount") * Fact("arrayBytes"));
            Assert.Equal([growth.Id], Cited("DM0102"));
        }

        if (Has("retainedBy", "entryCount"))
        {
            Assert.Equal(Fact("entryCount"), Counter(Single("DM0101", facts["retainedBy"]!.GetValue<string>()), "collection-items"));
        }

        if (Has("passages", "addedBy", "neverCalled"))
        {
            string unused = facts["neverCalled"]!.GetValue<string>();
            List<string> growing = [];
            foreach ((string field, JsonNode? method) in facts["addedBy"]!.AsObject())
            {
                Finding growth = Single("DM0101", field);
                growing.Add(growth.Id);
                Assert.All(growth.EvidenceIds.Select(id => report.Evidence[id]).OfType<CounterEvidence>().Where(static c => c.Name == "collection-items"), c => Assert.Equal(Fact("passages"), c.Value));
                Assert.StartsWith(
                    unused.StartsWith(field[..field.LastIndexOf('.')], StringComparison.Ordinal)
                        ? $"Only {unused} takes anything out of {field}, and no code calls it, while {method} adds to it: "
                        : $"No code of the program takes anything out of {field}, to which {method} adds: ",
                    growth.Message.Text,
                    StringComparison.Ordinal);
            }

            Assert.Equal(growing.Order(), Cited("DM0102").Order());
        }

        if (Has("index", "recency", "itemCount"))
        {
            // The list and the index hold every item together: the finding names both, and the index's large-retention
            // finding cites it. WhatIfTests checks the bytes.
            Finding growth = Single("DM0101", facts["recency"]!.GetValue<string>());
            Assert.Contains(Subject.Field(facts["index"]!.GetValue<string>()), growth.Subjects);
            Assert.Equal(Fact("itemCount"), Counter(growth, "collection-items"));
            Assert.Equal([growth.Id], Cited("DM0102"));
        }

        if (Has("retainedBy", "capacity", "arrayBytes"))
        {
            Finding retention = Single("DM0102", facts["retainedBy"]!.GetValue<string>());
            Assert.True(Counter(retention, "retained-bytes") >= Fact("capacity") * Fact("arrayBytes"));
        }

        if (Has("retainedBy", "arrayCount", "arrayBytes", "threadIds"))
        {
            // Each thread's value keeps less than the rule's threshold, so the finding counts the sum: more than one
            // thread's value. A_field_root_alone_retains_what_the_scenario_built checks the bytes.
            Finding retention = Single("DM0102", facts["retainedBy"]!.GetValue<string>());
            Assert.True(Counter(retention, "retained-bytes") > Fact("arrayCount") / facts["threadIds"]!.AsArray().Count * Fact("arrayBytes"));
            Assert.EndsWith($", on {facts["threadIds"]!.AsArray().Count} threads", retention.EvidenceIds.Select(id => report.Evidence[id]).OfType<CounterEvidence>().Single(c => c.Name == "retained-bytes").Title, StringComparison.Ordinal);
        }

        if (Has("named", "thumbnails", "profiles"))
        {
            // Each field is told from the others, also where the dump does not name them.
            bool named = facts["named"]!.GetValue<bool>();
            foreach (JsonNode? kept in facts["thumbnails"]!.AsArray())
            {
                string field = kept!["field"]!.GetValue<string>();
                string type = kept["type"]!.GetValue<string>();
                long bytes = kept["count"]!.GetValue<long>() * kept["bytesOfEach"]!.GetValue<long>();
                Finding retention = Single("DM0102", type);
                Assert.Equal(named, retention.Subjects.Contains(Subject.Field(field)));
                Assert.StartsWith(named ? $"{field} keeps 18.0 MiB alive, " : "A static field that the dump does not name keeps 18.0 MiB alive, ", retention.Message.Text, StringComparison.Ordinal);
                Assert.EndsWith($" of the live heap, through {type}[]; the type with the most bytes is {type}.", retention.Message.Text, StringComparison.Ordinal);
                Assert.InRange(Counter(retention, "retained-bytes"), bytes, bytes * 1.01);
                ObjectPathEvidence path = Assert.Single(retention.EvidenceIds.Select(id => report.Evidence[id]).OfType<ObjectPathEvidence>());
                Assert.Equal(named ? [$"{type}[]"] : ["System.Object[]", $"{type}[]"], path.Steps.Select(static s => s.Type));
            }

            Assert.Equal(3, Cited("DM0102").Count);
            JsonNode profiles = facts["profiles"]!;
            if (profiles["problem"]!.GetValue<string>() == "memory-growth")
            {
                // What DM0101 reports is not reported again.
                Finding growth = Assert.Single(report.Findings, static f => f.RuleId == "DM0101");
                Assert.Equal(profiles["count"]!.GetValue<long>(), Counter(growth, "collection-items"));
                Assert.Contains(growth.Id, Cited("DM0102"));
                Assert.StartsWith(
                    named ? $"{profiles["field"]!.GetValue<string>()} keeps " : "A static field that the dump does not name keeps ",
                    report.Rules.Single(static r => r.RuleId == "DM0102").Message,
                    StringComparison.Ordinal);
            }
            else
            {
                Finding retention = Single("DM0102", "System.Byte[]");
                Assert.StartsWith("A static field that the dump does not name keeps 18.2 MiB alive, ", retention.Message.Text, StringComparison.Ordinal);
                Assert.EndsWith(
                    " of the live heap, through System.Collections.Generic.Dictionary<System.Int32, System.Byte[]>.entries; the type with the most bytes is System.Byte[].",
                    retention.Message.Text,
                    StringComparison.Ordinal);
            }
        }

        if (Has("documents", "uploadBytes") && report.Findings.SingleOrDefault(f => f.RuleId == "DM0104") is { } fragmentation)
        {
            Assert.Equal(Fact("documents"), Counter(fragmentation, "loh-holes"));
            Assert.Equal(Fact("documents"), Counter(fragmentation, "objects-between-holes"));
            Assert.True(Counter(fragmentation, "loh-free-bytes") >= Fact("uploadBytes"));
            double pinned = fragmentation.EvidenceIds.Select(id => report.Evidence[id]).OfType<CounterEvidence>().SingleOrDefault(c => c.Name == "pinned-objects-between-holes")?.Value ?? 0;
            long thumbnails = Has("heapHardLimit") ? Fact("documents") : 0;
            Assert.InRange(pinned, thumbnails, thumbnails + RuntimeLargeObjectPins(corpusCase));

            Assert.Equal(Has("heapHardLimit") ? Confidence.High : Confidence.Medium, fragmentation.Confidence);
        }

        if (Has("minimumQueued"))
        {
            Assert.True(Counter(Assert.Single(report.Findings, f => f.RuleId == "DM0103"), "finalization-queue-length") >= Fact("minimumQueued"));
        }
    }


    /// <summary>
    /// .NET Framework keeps the references of static fields in object arrays on the large object heap, pinned by a
    /// handle, and the scenario's own setup can put one next to a hole. .NET puts them on the pinned object heap.
    /// </summary>
    private static int RuntimeLargeObjectPins(CorpusCase corpusCase)
    {
        if (!corpusCase.IsNetFramework)
        {
            return 0;
        }

        using var session = DumpSession.Open(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);
        ClrHeap heap = session.Runtime!.Heap;
        var pins = session.Runtime.EnumerateHandles()
            .Where(h => h.IsPinned && heap.GetSegmentByAddress(h.Object.Address) is { Kind: GCSegmentKind.Large } && h.Object.Type?.DisplayName != "System.Byte[]")
            .Select(h => h.Object.Type?.DisplayName)
            .ToList();
        Assert.All(pins, type => Assert.Equal("System.Object[]", type));
        return pins.Count;
    }
    private sealed class BlockedFinalizerStub : IRule
    {
        public const string Id = "DM0005";

        public RuleDescriptor Descriptor { get; } = new()
        {
            Id = Id,
            Title = "Blocked finalizer (test stub)",
            Problem = "blocked-finalizer",
            Cost = RuleCost.Stacks,
            HeapAccess = HeapAccess.None,
            Description = "Always reports a blocked finalizer thread.",
            MessageFormat = CompositeFormat.Parse("The finalizer thread is blocked."),
        };

        public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken) =>
            new Detected([context.CreateFinding(FindingRole.Cause, Severity.High, Confidence.High, [], [], [])]);
    }
}
