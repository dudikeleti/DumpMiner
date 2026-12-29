// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Engine;
using DumpMiner.Rules;
using DumpMiner.Symbols;

namespace DumpMiner.Tests.Corpus;

/// <summary>Runs the full analysis on every corpus dump and checks the built-in rules against the labels.</summary>
public sealed partial class AnalysisTests
{
    private const string Starvation = "thread-pool-starvation";

    public static TheoryData<string> Cases => CorpusCase.Ids();

    public static TheoryData<string> Variants => CorpusCase.VariantIds();

    public static TheoryData<string> RuntimeAsyncCases => CorpusCase.RuntimeAsyncIds();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Analysis_completes_and_the_report_round_trips(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        var runner = AnalysisRunner.CreateDefault();
        var options = new AnalysisOptions { Dump = corpusCase.OpenOptions };

        List<AnalysisUpdate> updates = [.. runner.Run(corpusCase.DumpPath, options, TestContext.Current.CancellationToken)];
        AnalysisReport report = Assert.IsType<AnalysisCompleted>(updates[^1].Value).Report;

        // Some checks do not read .NET Framework's data, or native frames of macOS, so they cannot rule their problem out there.
        Assert.Equal(corpusCase.IsNetFramework || report.Rules.Any(CorpusCase.NeedsNativeFrames) ? AnalysisStatus.Partial : AnalysisStatus.Complete, report.Status);
        Assert.All(report.Rules, r => Assert.True(
            r.Outcome is RuleOutcome.Found or RuleOutcome.RuledOut
                || CorpusCase.NeedsNativeFrames(r)
                || (r is { RuleId: "DM0007" or "DM0010" or "DM0106", Outcome: RuleOutcome.Inconclusive, ReasonCode: OutcomeReason.RuntimeNotSupported } && corpusCase.IsNetFramework),
            $"{r.RuleId}: {r.Outcome} {r.Message}"));
        Assert.NotNull(report.Timing.FirstVerdictMs);

        // A message names only what its subjects name, the native function where a crash faulted or whose call went to a bad
        // address, and the expression that was null or zero: the AI layer hides a name the dump writes as a sentence through
        // these, wherever a message quotes it.
        foreach (Finding finding in report.Findings)
        {
            string[] names =
            [
                .. finding.Subjects.Where(s => s.Kind is SubjectKind.Type or SubjectKind.Method or SubjectKind.Field or SubjectKind.Module).Select(s => s.Id),
                .. finding.EvidenceIds.Select(id => report.Evidence[id]).OfType<FatalErrorEvidence>().SelectMany(e => (string?[])[e.FaultLocation?.Function, e.Fault?.Call?.Function]).OfType<string>(),
                .. finding.EvidenceIds.Select(id => report.Evidence[id]).OfType<ExceptionEvidence>().SelectMany(e => e.Exception.Chain()).Select(e => e.FaultingValue?.Expression).OfType<string>(),
            ];
            foreach (Match name in finding.Message.Arguments.SelectMany(a => DottedName().Matches(a.Text)))
            {
                Assert.True(
                    names.Any(n => n.Contains(name.Value, StringComparison.Ordinal) || name.Value.Contains(n, StringComparison.Ordinal)),
                    $"{finding.RuleId} quotes {name.Value}, which none of its subjects holds.");
            }
        }

        // A counter of objects lists the first of them by address, each once.
        foreach (CounterEvidence counter in report.Evidence.Values.OfType<CounterEvidence>().Where(static c => c.Objects is not null))
        {
            ulong[] addresses = [.. counter.Objects!.Select(static o => Convert.ToUInt64(o.Address, 16))];
            Assert.Equal(Math.Min(CounterEvidence.MaxObjects, counter.Value), addresses.Length);
            Assert.Equal(addresses.Order().Distinct(), addresses);
        }

        // A sentence or a title that also states its sizes to the byte says the same with each size rounded as the
        // report rounds sizes, so the expert view never reads differently from the plain one but in the sizes.
        IEnumerable<(string? Rounded, string? Exact)> twins =
        [
            .. report.Rules.Select(static r => (r.Message, r.ExactMessage)),
            .. report.Evidence.Values.OfType<CounterEvidence>().Select(static c => ((string?)c.Title, c.ExactTitle)),
        ];
        foreach ((string? rounded, string? exact) in twins.Where(static t => t.Exact is not null))
        {
            Assert.Equal(rounded, ExactSize().Replace(exact!, static m => HeapFindings.Bytes(long.Parse(m.Groups[1].Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture))));
        }

        string json = JsonSerializer.Serialize(report, AnalysisJsonContext.Default.AnalysisReport);
        Assert.Equal(json, JsonSerializer.Serialize(JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.AnalysisReport), AnalysisJsonContext.Default.AnalysisReport));

        // A host that runs the analysis in an engine process builds the same report from the progress the engine sends,
        // so that it can still build one, partial, when the engine crashes or hangs.
        AnalysisRecorder recorder = EngineProgress.Replay(runner.Record(report.Dump, options, TimeSpan.Zero), updates);
        Assert.Equal(EngineProgress.WithoutTimes(report), EngineProgress.WithoutTimes(recorder.Complete()));
    }

    [Fact]
    public void The_report_says_which_files_the_rules_looked_for()
    {
        var corpusCase = CorpusCase.Load("deadlock.net11.0");
        string cache = Directory.CreateTempSubdirectory("dumpminer-analysis-").FullName;
        try
        {
            var options = new AnalysisOptions { Dump = corpusCase.OpenOptions with { Symbols = new SymbolStoreOptions { CacheDirectory = cache, Offline = true } } };

            List<AnalysisUpdate> updates = [.. new AnalysisRunner([new FileLookupRule()]).Run(corpusCase.DumpPath, options, TestContext.Current.CancellationToken)];

            IReadOnlyList<string> whenOpened = Assert.IsType<DumpOpened>(updates[0].Value).Dump.SymbolNotes;
            IReadOnlyList<string> inTheReport = Assert.IsType<AnalysisCompleted>(updates[^1].Value).Report.Dump.SymbolNotes;
            Assert.DoesNotContain(whenOpened, IsOfTheRule);
            Assert.Single(inTheReport, IsOfTheRule);
        }
        finally
        {
            Directory.Delete(cache, recursive: true);
        }

        static bool IsOfTheRule(string note) => note.StartsWith(FileLookupRule.File, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void DM0001_reports_only_labelled_exceptions(string id)
    {
        var corpusCase = CorpusCase.Load(id);

        var report = AnalysisRunner.CreateDefault().Analyze(
            corpusCase.DumpPath,
            new AnalysisOptions { Dump = corpusCase.OpenOptions, RuleIds = new HashSet<string> { "DM0001" } },
            TestContext.Current.CancellationToken);

        RuleRun run = Assert.Single(report.Rules);
        var expected = corpusCase.Expected.Where(f => f.Problem == "exception-in-flight").ToList();
        var allowed = corpusCase.Expected.Concat(corpusCase.Tolerated).Where(f => f.Problem == "exception-in-flight").ToList();
        Assert.All(report.Findings, finding => Assert.Contains(allowed, label => label.IsMatchedBy(finding)));
        Assert.All(expected, label => Assert.Contains(report.Findings, label.IsMatchedBy));
        Assert.Equal(report.Findings.Count == 0 ? RuleOutcome.RuledOut : RuleOutcome.Found, run.Outcome);
        if (report.Findings.Count == 0)
        {
            Assert.Equal(VerdictKind.NoFindings, report.Verdict.Kind);
        }

        // A thread that waits in the catch block that caught its exception shows the exception caught.
        if (corpusCase.Scenario == "handled-exception")
        {
            JsonNode retrier = corpusCase.Facts["retrier"]!;
            Finding caught = Assert.Single(report.Findings);
            Assert.Equal((FindingRole.Info, Confidence.High), (caught.Role, caught.Confidence));
            Assert.Contains(Subject.Thread(retrier["managedThreadId"]!.GetValue<int>()), caught.Subjects);
            Assert.Contains(Subject.Method(retrier["catchingMethod"]!.GetValue<string>()), caught.Subjects);
            Assert.StartsWith($"Thread {retrier["managedThreadId"]!.GetValue<int>()} was running the catch block in {retrier["catchingMethod"]!.GetValue<string>()} that caught ", caught.Message.Text, StringComparison.Ordinal);

            // The method that caught it opens the exception's evidence, which shows the catch: the clause, where the
            // exception passed through its try block, and the line of its handler that the thread runs.
            string exceptionId = Assert.Single(caught.EvidenceIds, id => report.Evidence[id] is ExceptionEvidence);
            Assert.Equal(exceptionId, caught.Message.Arguments[3].EvidenceId);
            CaughtBy by = Assert.IsType<CaughtBy>(((ExceptionEvidence)report.Evidence[exceptionId]).CaughtBy);
            Assert.Equal((retrier["catchingMethod"]!.GetValue<string>(), corpusCase.Facts["exceptionType"]!.GetValue<string>()), (by.Method, by.CatchType));
            Assert.Matches("^0x[0-9a-f]+$", by.MethodDesc);
            Assert.InRange(by.PassedAt, by.TryOffset, by.TryOffset + by.TryLength - 1);
            Assert.InRange(by.RunsAt, by.HandlerOffset, by.HandlerOffset + by.HandlerLength - 1);
            Assert.NotNull(by.Source);
            Assert.Equal("retry.Wait();", LineOf(by.Source));
        }

        // The same for a catch block with a filter, and for a finally block that runs before the catch block. An exception that
        // the catch block of another one led to is not caught by that catch block.
        if (corpusCase.Scenario == "exceptions-being-handled")
        {
            JsonNode filtered = corpusCase.Facts["filtered"]!;
            Finding caught = Assert.Single(report.Findings, f => f.Subjects.Contains(Subject.Method(Text(filtered, "handlingMethod"))));
            Assert.Equal("Threads {0} were running the catch block in {3} that caught {1}, thrown in {2}, when the dump was taken.", caught.Message.Template);
            Assert.All(caught.EvidenceIds.Select(e => report.Evidence[e]).OfType<ExceptionEvidence>(), e =>
            {
                Assert.Equal((Text(filtered, "handlingMethod"), corpusCase.Facts["exceptionType"]!.GetValue<string>()), (e.CaughtBy!.Method, e.CaughtBy.CatchType));
                Assert.InRange(e.CaughtBy.FilterOffset!.Value, e.CaughtBy.TryOffset + e.CaughtBy.TryLength, e.CaughtBy.HandlerOffset - 1);
                Assert.Equal("next.Wait();", LineOf(e.CaughtBy.Source));
                Assert.Null(e.RunsFinally);
            });

            JsonNode disposing = corpusCase.Facts["disposing"]!;
            Finding cleaning = Assert.Single(report.Findings, f => f.Subjects.Contains(Subject.Method(Text(disposing, "handlingMethod"))));
            Assert.Equal("Thread {0} was running the finally block in {3} before the catch block in {4} that takes {1}, thrown in {2}, when the dump was taken.", cleaning.Message.Template);
            ExceptionEvidence passed = Assert.Single(cleaning.EvidenceIds.Select(e => report.Evidence[e]).OfType<ExceptionEvidence>());
            Assert.Null(passed.CaughtBy);
            FinallyRun cleanup = Assert.IsType<FinallyRun>(passed.RunsFinally);
            Assert.Equal((Text(disposing, "handlingMethod"), Text(disposing, "handlingMethod")), (cleanup.Method, cleanup.CatchMethod));
            Assert.InRange(cleanup.PassedAt, cleanup.TryOffset, cleanup.TryOffset + cleanup.TryLength - 1);
            Assert.InRange(cleanup.RunsAt, cleanup.HandlerOffset, cleanup.HandlerOffset + cleanup.HandlerLength - 1);
            Assert.All([caught, cleaning], static f => Assert.Equal((FindingRole.Info, Severity.Info, Confidence.High, null), (f.Role, f.Severity, f.Confidence, f.Doubt)));

            Finding thrown = Assert.Single(report.Findings, f => f.Subjects.Contains(Subject.Method(Text(corpusCase.Facts["thrown"]!, "throwingMethod"))));
            Assert.Equal(("Thread {0} was throwing {1} in {2} when the dump was taken.", FindingRole.Cause), (thrown.Message.Template, thrown.Role));
            Assert.Equal(3, report.Findings.Count);
        }

        // The process ended in the catch block, by the throw that ended it.
        if (corpusCase.Scenario == "rethrown-exception")
        {
            Assert.Equal("Thread {0} was throwing {1} in {2} when the dump was taken.", Assert.Single(report.Findings).Message.Template);
        }

        if (corpusCase.Scenario != "unhandled-exception")
        {
            return;
        }

        // The crash dump is written while the exception unwinds, so it is in flight whatever the labels tolerate.
        var facts = corpusCase.Facts;
        Finding crash = Assert.Single(report.Findings);
        Assert.Equal(
            [
                Subject.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>()),
                Subject.Type(facts["exceptionType"]!.GetValue<string>()),
                Subject.Method(facts["throwingMethod"]!.GetValue<string>()),
            ],
            crash.Subjects);
        var exception = Assert.IsType<ExceptionEvidence>(report.Evidence[crash.EvidenceIds[0]]);
        Assert.Equal(facts["exceptionType"]!.GetValue<string>(), exception.Exception.Type);
        Assert.IsType<ThreadGroupEvidence>(report.Evidence[crash.EvidenceIds[1]]);
        Assert.Equal(VerdictKind.Inconclusive, report.Verdict.Kind);
        Assert.Equal([crash.Id], report.Verdict.FindingIds);

        static string Text(JsonNode node, string name) => node[name]!.GetValue<string>();

        static string LineOf(SourceLocation? source) =>
            File.ReadLines(RepositoryFiles.SourceOf(Assert.IsType<SourceLocation>(source).File)).ElementAt(source!.Line - 1).Trim();
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void DM0001_reports_threads_that_throw_one_type_in_one_method_as_one_finding(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["backingOff"] is null)
        {
            return;
        }

        var report = AnalysisRunner.CreateDefault().Analyze(
            corpusCase.DumpPath,
            new AnalysisOptions { Dump = corpusCase.OpenOptions, RuleIds = new HashSet<string> { "DM0001" } },
            TestContext.Current.CancellationToken);

        // Four workers throw in one method and two in another, and each waits in the catch block that caught the
        // exception: two findings, each naming all of its threads, and each a fact worth knowing, not a cause.
        string type = corpusCase.Facts["exceptionType"]!.GetValue<string>();
        JsonNode[] groups = [corpusCase.Facts["backingOff"]!, corpusCase.Facts["retrying"]!];
        Assert.Equal(groups.Length, report.Findings.Count);
        foreach (JsonNode group in groups)
        {
            string method = group["throwingMethod"]!.GetValue<string>();
            string catcher = group["waitingMethod"]!.GetValue<string>();
            string[] threads = [.. group["managedThreadIds"]!.AsArray().Select(t => t!.GetValue<int>()).Order().Select(t => t.ToString(CultureInfo.InvariantCulture))];
            Finding finding = Assert.Single(report.Findings, f => f.Subjects.Contains(Subject.Method(method)));
            Assert.Equal([.. threads.Select(t => new Subject { Kind = SubjectKind.Thread, Id = t }), Subject.Type(type), Subject.Method(method), Subject.Method(catcher)], finding.Subjects);
            Assert.Equal($"Threads {List(threads)} were running the catch block in {catcher} that caught {type}, thrown in {method}, when the dump was taken.", finding.Message.Text);
            Assert.Equal("Threads {0} were running the catch block in {3} that caught {1}, thrown in {2}, when the dump was taken.", finding.Message.Template);
            Assert.Equal((FindingRole.Info, Confidence.High, null), (finding.Role, finding.Confidence, finding.Doubt));

            var counter = Assert.IsType<CounterEvidence>(report.Evidence[finding.EvidenceIds[0]]);
            Assert.Equal(("threads-throwing", threads.Length), (counter.Name, (int)counter.Value));
            Assert.Equal(finding.EvidenceIds[0], finding.Message.Arguments[0].EvidenceId);
            Evidence[] cited = [.. finding.EvidenceIds.Select(e => report.Evidence[e])];
            Assert.Equal(threads, cited.OfType<ExceptionEvidence>().Select(e => e.Thread!.ManagedThreadId.ToString(CultureInfo.InvariantCulture)));
            Assert.Equivalent(threads, cited.OfType<ThreadGroupEvidence>().SelectMany(g => g.Threads).Select(t => t.ManagedThreadId.ToString(CultureInfo.InvariantCulture)), strict: true);
        }

        static string List(string[] items) => items.Length == 1 ? items[0] : $"{string.Join(", ", items[..^1])} and {items[^1]}";
    }

    // A rule that reads no heap must reach the same result without it. A rule that does must not rule its problem out
    // on a dump whose heap it cannot walk: on a minidump it either still finds the problem or says it cannot decide.
    // The traces the runner adds to findings that name threads are read from the heap: a minidump may lack some or all
    // of them, but must never show one the full dump does not.
    [Theory]
    [MemberData(nameof(Variants))]
    public void Rules_report_the_same_on_a_minidump_unless_they_read_the_heap(string id)
    {
        var (corpusCase, variant) = CorpusCase.LoadVariant(id);
        var runner = AnalysisRunner.CreateDefault();

        var (full, fullTraces) = Results(runner, corpusCase.DumpPath, corpusCase.OpenOptions);
        var (mini, miniTraces) = Results(runner, variant.Path, corpusCase.OpenOptions);
        Assert.Subset(fullTraces, miniTraces);

        Assert.All(runner.Rules, rule =>
        {
            Assert.NotEqual(RuleOutcome.Failed, full[rule.Id].Outcome);
            if (rule.HeapAccess == HeapAccess.None)
            {
                // DM0006 needs the heap for one thing: what the threads that the program started and that block on a task wait for.
                // DM0008 needs it for what else references the object that a library's thread works for.
                // DM0011 can need it too: a minidump holds what the runtime says of the code its own walk of a stack shows only.
                Assert.True(
                    mini[rule.Id] == full[rule.Id]
                        || (rule.Id is "DM0006" or "DM0008" or "DM0011" && mini[rule.Id] is { Outcome: RuleOutcome.Inconclusive, Reason: OutcomeReason.HeapNotInDump })
                        || (rule.Id == "DM0006" && corpusCase.Facts["poolBlocking"] is not null && full[rule.Id].Findings.StartsWith(mini[rule.Id].Findings, StringComparison.Ordinal)),
                    $"{rule.Id} on the minidump: {mini[rule.Id]}, on the full dump: {full[rule.Id]}");
            }
            else
            {
                Assert.True(
                    mini[rule.Id] is { Outcome: RuleOutcome.Found or RuleOutcome.NotApplicable } or { Outcome: RuleOutcome.Inconclusive, Reason: OutcomeReason.HeapNotInDump }
                        || (full[rule.Id] is { Reason: OutcomeReason.RuntimeNotSupported or OutcomeReason.PlatformNotSupported } && mini[rule.Id] == full[rule.Id])
                        || (rule.Id == "DM0200" && mini[rule.Id] is { Outcome: RuleOutcome.Inconclusive, Reason: OutcomeReason.MemoryNotInDump or OutcomeReason.MemoryMapNotInDump }),
                    $"{rule.Id} on the minidump: {mini[rule.Id]}");
            }
        });
    }

    // The same program, run once with state machines and once by .NET 11's runtime async: what waits, fails or leaks in it
    // does so in both, so each rule reaches the same verdict, with the same findings about the same methods.
    [Theory]
    [MemberData(nameof(RuntimeAsyncCases))]
    public void Rules_report_the_same_whether_runtime_async_or_state_machines_ran_the_program(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        var machines = CorpusCase.Load(corpusCase.StateMachineCase!);
        var runner = AnalysisRunner.CreateDefault();

        // How a method that runs often is compiled depends on when the runtime counted its calls, and with it whether the code
        // still tells what was null: of 28 runs of one program on macOS, one left out one value that the others named.
        bool isHot = id.Contains("-hot.", StringComparison.Ordinal);
        (Dictionary<string, (RuleOutcome, OutcomeReason?, string)> expected, Dictionary<(string, string), string[]> expectedUncounted) = Outcomes(machines);
        (Dictionary<string, (RuleOutcome, OutcomeReason?, string)> actual, Dictionary<(string, string), string[]> actualUncounted) = Outcomes(corpusCase);

        // How many pool threads block is a matter of timing where the labels tolerate starvation: one run can show it and
        // the other not.
        bool canStarve = corpusCase.Tolerated.Any(static f => f.Problem == Starvation);
        string other = string.Join("\n", runner.Rules.Where(rule => !(canStarve && rule.Problem == Starvation) && expected[rule.Id] != actual[rule.Id])
            .Select(rule => $"{rule.Id}: with state machines {OnlyIn(expected[rule.Id], actual[rule.Id])}; with runtime async {OnlyIn(actual[rule.Id], expected[rule.Id])}"));
        Assert.True(other.Length == 0, other);
        Assert.All(expectedUncounted.Keys.Intersect(actualUncounted.Keys), member =>
        {
            // Two crashes can have the same member, and one of the runs find what held the value of one alone: a variable of an
            // async method is a field of the state machine, and one of the method itself with runtime async.
            if (expectedUncounted[member].Except(actualUncounted[member]).Any() && actualUncounted[member].Except(expectedUncounted[member]).Any())
            {
                Assert.Equal(expectedUncounted[member], actualUncounted[member]);
            }
        });

        // Two runs give a thread another ID and a server another port, which orders findings of the same size.
        (Dictionary<string, (RuleOutcome, OutcomeReason?, string)> Rules, Dictionary<(string Rule, string Member), string[]> Uncounted) Outcomes(CorpusCase of)
        {
            AnalysisReport report = runner.Analyze(of.DumpPath, new AnalysisOptions { Dump = of.OpenOptions }, TestContext.Current.CancellationToken);

            // An address that finished work left on the stack of a waiting pool thread can keep an object live in one run and
            // not in the other, and only the first then has others to compare with. So where the labels do not count the
            // objects of a crash, the runs have to agree only on the fields that both compare, and not on what the objects
            // without the value share: among few objects, one more or one less decides whether that is named. Of code that runs
            // often, only the crashes whose value both runs name have a comparison and usages in both.
            HashSet<int>? counted = of.Parsed.Facts?.Crashes is { } crashes
                ? [.. crashes.Where(static c => c.Comparison is not null).Select(static c => c.Thread.ManagedThreadId)]
                : null;
            HashSet<Finding> uncounted = isHot ? [.. report.Findings.Where(static f => f.RuleId is "DM0015" or "DM0016")] : counted is null ? [] : [.. report.Findings.Where(f => f.RuleId == "DM0015"
                && !f.EvidenceIds.Select(id => report.Evidence[id]).OfType<ExceptionEvidence>().Any(e => e.Thread is { } thread && counted.Contains(thread.ManagedThreadId)))];
            return (
                report.Rules.ToDictionary(static r => r.RuleId, r =>
                {
                    Finding[] all = [.. report.Findings.Where(f => f.RuleId == r.RuleId)];
                    Finding[] compared = [.. all.Where(f => !uncounted.Contains(f))];
                    return (all.Length > 0 && compared.Length == 0 ? RuleOutcome.RuledOut : r.Outcome, r.ReasonCode, string.Join("; ", compared.Select(Described).Order(StringComparer.Ordinal)));
                }),
                uncounted.GroupBy(static f => (f.RuleId, f.Subjects[0].Id))
                    .ToDictionary(static g => g.Key, g => g.Select(f => Described(OnlyOf(f, g.Key.Id))).Order(StringComparer.Ordinal).ToArray()));
        }

        static string OnlyIn((RuleOutcome Outcome, OutcomeReason? Reason, string Findings) of, (RuleOutcome, OutcomeReason?, string Findings) than) =>
            $"{of.Outcome} {of.Reason} {string.Join("; ", of.Findings.Split("; ").Except(than.Findings.Split("; "), StringComparer.Ordinal))}";

        // Without the fields that a comparison found shared, and the method that uses the member: it is named when it is the
        // only one but for the crashes, and those count only where the run names their value.
        static Finding OnlyOf(Finding finding, string member) =>
            finding with { Subjects = [.. finding.Subjects.Where(s => s.Kind is not (SubjectKind.Field or SubjectKind.Method) || s.Id == member)] };

        string Described(Finding finding) => isHot && finding.RuleId == "DM0001"
            ? $"{finding.Problem} [{string.Join(", ", finding.Subjects.Where(static s => s.Kind != SubjectKind.Field).Select(Named))}]"
            : $"{finding.Problem} {finding.Confidence} [{string.Join(", ", finding.Subjects.Where(s => !IsEndedCall(finding, s)).Select(Named))}]";

        // A call of a state machine that ended leaves its object on the heap for a while, and with it the method's name. Runtime
        // async leaves nothing, so a finding can only name a reader that is gone where a state machine ran it.
        static bool IsEndedCall(Finding finding, Subject subject) => subject.Kind == SubjectKind.Method && finding.Message.Text.Contains($"{subject.Id} has ended", StringComparison.Ordinal);

        // An await of no task fails in the method that awaits when a state machine runs it. Otherwise it fails in the runtime's
        // own method, or in the one that returned no task when that is compiled into it.
        static string Named(Subject subject) => subject.Kind switch
        {
            SubjectKind.Thread => "Thread",
            SubjectKind.Method when subject.Id.StartsWith("System.Runtime.CompilerServices.AsyncHelpers.", StringComparison.Ordinal)
                || subject.Id.Contains(".FlowShapes.NoTask", StringComparison.Ordinal)
                || subject.Id.EndsWith(".FlowShapes.LoadNoTask", StringComparison.Ordinal) => "Await of no task",
            _ => $"{subject.Kind}:{subject.Id}",
        };
    }

    private static (Dictionary<string, (RuleOutcome Outcome, OutcomeReason? Reason, string Findings)> Rules, HashSet<string> Traces) Results(
        AnalysisRunner runner, string dump, DumpOpenOptions options)
    {
        var report = runner.Analyze(dump, new AnalysisOptions { Dump = options }, TestContext.Current.CancellationToken);
        var rules = report.Rules.ToDictionary(
            r => r.RuleId,
            r => (r.Outcome, r.ReasonCode, string.Join("; ", report.Findings.Where(f => f.RuleId == r.RuleId)
                .Select(f => $"{f.Problem} {f.Confidence} [{string.Join(", ", f.Subjects.Where(s => !OnlyTheHeapShows(f, s)).Select(s => $"{s.Kind}:{s.Id}"))}]"))));
        var traces = report.Findings
            .SelectMany(f => f.EvidenceIds.Select(id => report.Evidence[id]).OfType<ActivityEvidence>().Select(a => $"{f.Id} {a}"))
            .ToHashSet(StringComparer.Ordinal);
        return (rules, traces);
    }

    // The trace current on a thread, and the synchronization context of a UI thread whose queue DM0006 could not read.
    private static bool OnlyTheHeapShows(Finding finding, Subject subject) =>
        subject.Kind == SubjectKind.Trace || (finding.RuleId == "DM0006" && subject.Kind == SubjectKind.Type);

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_damaged_dump_is_reported_as_invalid_data(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        string damaged = Path.GetTempFileName();
        try
        {
            byte[] header = new byte[64];
            using (FileStream dump = File.OpenRead(corpusCase.DumpPath))
            {
                dump.ReadExactly(header);
            }

            byte[] noise = new byte[1 << 20];
            new Random(42).NextBytes(noise);
            File.WriteAllBytes(damaged, [.. header, .. noise]);

            Assert.Throws<InvalidDataException>(() => DumpSession.Open(damaged, cancellationToken: TestContext.Current.CancellationToken).Dispose());
        }
        finally
        {
            File.Delete(damaged);
        }
    }

    [GeneratedRegex(@"(?<![\d,.])(\d{1,3}(?:,\d{3})*) bytes")]
    private static partial Regex ExactSize();

    [GeneratedRegex(@"[A-Za-z_][\w`]*(?:[.+][\w`<>\[\],]+)+")]
    private static partial Regex DottedName();

    /// <summary>Looks for a file of the runtime that no computer has.</summary>
    private sealed class FileLookupRule : IRule
    {
        public const string File = "Gone.dll";

        public RuleDescriptor Descriptor { get; } = new()
        {
            Id = "DM0001",
            Title = "File lookup (test stub)",
            Problem = "file-lookup",
            Cost = RuleCost.Stacks,
            HeapAccess = HeapAccess.None,
            Description = "Looks for a file.",
            MessageFormat = CompositeFormat.Parse("A file is missing."),
        };

        public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
        {
            Assert.Null(context.Session!.Files.FindPEImage(File, 1, 1, checkProperties: true));
            return new RuledOut("No file.");
        }
    }
}
