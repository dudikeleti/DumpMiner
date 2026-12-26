// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>DM0010 on the corpus: async calls that wait for tasks nothing else can complete, and calls that wait for a reason.</summary>
public sealed class AsyncHangRuleTests
{
    // The stack scan is conservative: a stale pointer on a thread stack to what a hung call waits for, or to an object
    // that leads to it, makes the wait look like something else can still end it, for every call that shares the object.
    // A method whose calls all share one object has no such allowance: one stale pointer there fails the test.
    private const int StaleReferences = 2;

    // What a call waits for, by the kind a scenario's facts name.
    private static readonly Dictionary<string, string> WaitsFor = new()
    {
        ["completion-source"] = "the task of a TaskCompletionSource that nothing but hung calls can reach",
        ["semaphore"] = "a SemaphoreSlim that nothing but hung calls can reach",
        ["never-started"] = "a task that was never started, which nothing but hung calls can reach",
        ["value-task-source"] = "a ValueTask whose source nothing but hung calls can reach",
        ["static-completion-source"] = "the task of a TaskCompletionSource that only static fields of the program can reach",
        ["unheld-lock"] = "the lock {2}, a SemaphoreSlim that no call or thread that can still run holds",
    };

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Async_hang_rule_reports_only_labelled_problems(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        AnalysisReport report = Analyze(corpusCase);

        RuleRun run = Assert.Single(report.Rules);
        if (corpusCase.IsNetFramework)
        {
            Assert.Equal((AnalysisStatus.Partial, RuleOutcome.Inconclusive, OutcomeReason.RuntimeNotSupported), (report.Status, run.Outcome, run.ReasonCode));
            return;
        }

        Assert.Equal(AnalysisStatus.Complete, report.Status);

        var allowed = corpusCase.Expected.Concat(corpusCase.Tolerated).Where(f => f.Problem == run.Problem).ToList();
        Assert.All(report.Findings, finding => Assert.Contains(allowed, label => label.IsMatchedBy(finding)));
        Assert.All(corpusCase.Expected.Where(f => f.Problem == run.Problem), label => Assert.Contains(report.Findings, label.IsMatchedBy));
        Assert.Equal(run.FindingIds.Count > 0 ? RuleOutcome.Found : RuleOutcome.RuledOut, run.Outcome);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_hung_method_counts_its_waiting_calls_and_shows_what_keeps_one(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        string[] groups = [.. Groups(corpusCase)];
        if (groups.Length == 0)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        // One finding per method: the calls that wait forever first, then those that wait for a lock that nothing holds,
        // then those that wait for a source in a static field, each the method with the most calls first.
        Assert.Equal(
            [
                .. groups
                    .OrderBy(group => corpusCase.Facts[$"{group}Waits"]!.GetValue<string>() switch
                    {
                        "unheld-lock" => 1,
                        "static-completion-source" => 2,
                        _ => 0,
                    })
                    .ThenByDescending(group => corpusCase.Facts[$"{group}Calls"]!.GetValue<int>())
                    .Select(group => Subject.Method(corpusCase.Facts[$"{group}Method"]!.GetValue<string>())),
            ],
            report.Findings.Select(static f => f.Subjects.First(static s => s.Kind == SubjectKind.Method)));
        foreach (string group in groups)
        {
            string method = corpusCase.Facts[$"{group}Method"]!.GetValue<string>();
            int calls = corpusCase.Facts[$"{group}Calls"]!.GetValue<int>();
            int perHolder = corpusCase.Facts[$"{group}CallsPerHolder"]?.GetValue<int>() ?? 1;
            Finding finding = Assert.Single(report.Findings, f => f.Subjects.Contains(Subject.Method(method)));
            string waits = corpusCase.Facts[$"{group}Waits"]!.GetValue<string>();
            string what = WaitsFor[waits];
            if (waits == "static-completion-source")
            {
                AssertOnStaticSource(corpusCase, report, finding, group, method, calls, what);
                continue;
            }

            if (waits == "unheld-lock")
            {
                AssertOnUnheldLock(corpusCase, report, finding, group, method, calls, what);
                continue;
            }

            Assert.Equal((FindingRole.Cause, Severity.High, Confidence.High), (finding.Role, finding.Severity, finding.Confidence));
            Assert.Equal([Subject.Method(method)], finding.Subjects);
            Assert.Empty(finding.NotChecked);
            AsyncCallsEvidence hung = Assert.Single(finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<AsyncCallsEvidence>());
            Assert.InRange(hung.Count, perHolder == calls ? calls : calls - (StaleReferences * perHolder), calls);
            AssertCalls(corpusCase, hung, method, waits);

            // A template of its own for each kind of wait, and for one call.
            string count = hung.Count.ToString("N0", CultureInfo.InvariantCulture);
            string template = hung.Count == 1 ? $"{{0}} of {{1}} waits forever: it awaits {what}." : $"{{0}} of {{1}} wait forever: each awaits {what}.";
            Assert.Equal(template, finding.Message.Template);
            Assert.Equal([hung.Count == 1 ? "1 call" : $"{count} calls", method], finding.Message.Arguments.Select(static a => a.Text));
            Assert.Equal(
                hung.Count == 1 ? $"1 call of {method} that waits forever for {what}" : $"{count} calls of {method} that wait forever for {what}",
                hung.Title);

            // The chain of references starts at the list that keeps the calls in flight and ends at the task one waits for.
            ObjectPathEvidence path = Assert.Single(finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<ObjectPathEvidence>());
            Assert.Equal(RootKind.StaticField, path.Root.Kind);
            Assert.EndsWith(".InFlight", path.Root.Name, StringComparison.Ordinal);
            Assert.Contains(path.Steps, s => IsCallOf(corpusCase, s.Type, method) || (corpusCase.RuntimeAsync && s.Type is RuntimeAsyncAwait or RuntimeAsyncValueTaskAwait));
            Assert.Matches(Awaited(waits), path.Steps[^1].Type);
        }
    }

    // Calls that wait to write to a full channel that nothing reads: one finding per method and channel, which names the
    // channel by its field and what read it, with the exception that ended it. A channel that code can look up later, with
    // no sign that a reader is over, is not reported, and the findings say so.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Calls_that_wait_for_a_full_channel_that_nothing_reads_name_it_and_its_reader(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["channels"] is not JsonArray channels)
        {
            return;
        }

        const string Unread = "which no async call, thread or timer that can still run reads";
        AnalysisReport report = Analyze(corpusCase, rule: null, "DM0009");
        Finding[] findings = [.. report.Findings.Where(static f => f.RuleId == "DM0010")];
        Assert.Equal(channels.Count, findings.Length);
        foreach ((JsonNode? channel, Finding finding) in channels.Zip(findings))
        {
            string method = channel!["method"]!.GetValue<string>();
            int calls = channel["calls"]!.GetValue<int>();
            string? field = channel["field"]?.GetValue<string>();
            string? failed = channel["failed"]?.GetValue<string>();

            // The task of a call that runtime async ran and that ended without an exception does not say what it ran.
            string? ended = failed is null && corpusCase.RuntimeAsync ? null : channel["ended"]?.GetValue<string>();
            string name = field ?? finding.Subjects[1].Id;
            Assert.Equal(
                $"{(calls == 1 ? $"1 call of {method} may wait forever: it awaits" : $"{calls} calls of {method} may wait forever: each awaits")} room in the full channel {name}, {Unread}"
                    + (ended is null ? "." : failed is null ? $"; {ended} has ended." : $"; {ended} failed with {failed}."),
                finding.Message.Text);
            Assert.Equal((FindingRole.Cause, Severity.High, Confidence.Medium), (finding.Role, finding.Severity, finding.Confidence));
            Assert.StartsWith("Code that did not run when the dump was taken may still read the channel", finding.Doubt, StringComparison.Ordinal);
            Subject what = field is null ? Subject.Type("System.Threading.Channels.BoundedChannel<System.String>") : Subject.Field(field);
            Assert.Equal(
                [Subject.Method(method), what, .. failed is null ? Array.Empty<Subject>() : [Subject.Type(failed)], .. ended is null ? Array.Empty<Subject>() : [Subject.Method(ended)]],
                finding.Subjects);

            Evidence[] evidence = [.. finding.EvidenceIds.Select(e => report.Evidence[e])];
            Assert.Equal(calls, Assert.Single(evidence.OfType<AsyncCallsEvidence>()).Count);
            Assert.StartsWith("System.Threading.Channels.BoundedChannel<", Assert.Single(evidence.OfType<ObjectPathEvidence>()).Steps[^1].Type, StringComparison.Ordinal);
            Assert.Equal(failed is null ? [] : [failed], evidence.OfType<ExceptionEvidence>().Select(static e => e.Exception.Type));
            Assert.Equal(
                (corpusCase.Facts["lookedUpLater"]?.AsObject() ?? []).Select(static m => ((double)m.Value!.GetValue<int>(), m.Key)),
                evidence.OfType<CounterEvidence>().Where(static c => c.Name == "full-channels-not-reported").Select(static c => (c.Value, Unquoted(c.Title))));

            // What ended the reader caused the wait, when DM0009 reports it: the host observes what a background service failed with.
            string[] causes = [.. report.Links.Where(l => l.To == finding.Id).Select(static l => l.From)];
            Finding[] faults = [.. report.Findings.Where(f => f.RuleId == "DM0009" && ended is not null && f.Subjects.Contains(Subject.Method(ended)))];
            Assert.Equal(faults.Select(static f => f.Id), causes);
            Assert.Equal(failed is not null && corpusCase.Scenario == "async-full-channels", causes.Length == 1);
        }

        // "4 calls of Shop.Orders.PlaceAsync await room in ...".
        static string Unquoted(string title) => title.Split(' ')[3];
    }

    // Calls that await each other: one finding for the circles of the same methods, whatever holds their tasks, that says how
    // many calls are in them and how many more wait, and whose evidence leads from each call to the one it waits for.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Calls_that_await_each_other_in_a_circle_are_reported_with_what_each_awaits(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "async-circles" || corpusCase.Facts["circles"] is not JsonArray circles)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);
        Assert.Equal(
            circles.Select(static c => string.Join(' ', Methods(c!))),
            report.Findings.Take(circles.Count).Select(static f => string.Join(' ', f.Subjects.Select(static s => s.Id))));
        foreach ((JsonNode? circle, Finding finding) in circles.Zip(report.Findings))
        {
            string[] methods = [.. Methods(circle!)];
            int calls = circle!["calls"]!.GetValue<int>();
            int count = circle["circles"]!.GetValue<int>();
            int waiting = circle["waiting"]!.GetValue<int>();
            Assert.Equal((Severity.High, Confidence.High, null), (finding.Severity, finding.Confidence, finding.Doubt));
            string named = string.Join(" and ", methods);
            Assert.Equal(
                calls == count
                    ? $"{calls} calls of {named} wait forever: each awaits its own task, directly or through others."
                    : $"{calls} calls of {named} await each other in {(count == 1 ? "a circle" : $"{count} circles")}, so they wait forever{(waiting == 0 ? "" : $", and so do {waiting} more calls that wait for them")}.",
                finding.Message.Text);

            Evidence[] evidence = [.. finding.EvidenceIds.Select(e => report.Evidence[e])];
            Dictionary<string, AsyncCall> byAddress = evidence.OfType<AsyncCallsEvidence>().SelectMany(static e => e.Calls).ToDictionary(static c => c.Call.Address);
            Assert.Equal((calls, methods.Length), (byAddress.Count, evidence.OfType<AsyncCallsEvidence>().Count()));
            Assert.All(byAddress.Values, static c => Assert.NotNull(c.WaitsAt));
            Assert.Equal(waiting, evidence.OfType<CounterEvidence>().SingleOrDefault(static c => c.Name == "calls-waiting-for-the-circle")?.Value ?? 0);
            ObjectPathEvidence path = Assert.Single(evidence.OfType<ObjectPathEvidence>());
            Assert.EndsWith(".InFlight", path.Root.Name, StringComparison.Ordinal);

            // With state machines the task of a call is the call, so what each awaits is the next, except through Task.WhenAll.
            if (!corpusCase.RuntimeAsync)
            {
                Assert.All(byAddress.Values, c => Assert.True(byAddress.ContainsKey(c.Awaits.Address) || c.Awaits.Type.StartsWith("System.Threading.Tasks.Task+WhenAllPromise", StringComparison.Ordinal)));
                Assert.Contains(path.Steps[^1].Address, byAddress.Keys);
            }
        }

        static IEnumerable<string> Methods(JsonNode circle) => circle["methods"]!.AsArray().Select(static m => m!.GetValue<string>());
    }

    // A hosted service that waits in StartAsync for its own application to have started: one finding, before those of other
    // waits, that names the service and the call that waits. Others that wait for something else, for the start in their
    // background work or for that of another host are not named, though some of them wait in the same method.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_hosted_service_that_waits_for_its_own_application_to_start_is_named(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["startWaits"] is not JsonArray waits)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);
        Assert.Equal(waits.Count, report.Findings.Count);
        foreach ((JsonNode? wait, Finding finding) in waits.Zip(report.Findings))
        {
            string start = wait!["start"]!.GetValue<string>();
            string method = wait["method"]!.GetValue<string>();
            bool certain = wait["certain"]!.GetValue<bool>();
            Assert.Equal(
                $"{start} keeps the application from starting: {(start == method ? "it awaits" : $"it waits in {method} for")} ApplicationStarted, which the host signals only once the call has returned.",
                finding.Message.Text);
            Assert.Equal((FindingRole.Cause, Severity.High, certain ? Confidence.High : Confidence.Medium), (finding.Role, finding.Severity, finding.Confidence));
            Assert.Equal(certain, finding.Doubt is null);
            Assert.Equal(new[] { start, method }.Distinct().Select(Subject.Method), finding.Subjects);

            Evidence[] evidence = [.. finding.EvidenceIds.Select(e => report.Evidence[e])];
            Assert.Equal(new[] { start, method }.Distinct().Select(static m => (m, 1)), evidence.OfType<AsyncCallsEvidence>().Select(static e => (e.Method, e.Count)));
            ObjectPathEvidence path = Assert.Single(evidence.OfType<ObjectPathEvidence>());
            string[] steps = [.. path.Steps.Select(static s => s.Type)];
            Assert.Contains("Microsoft.Extensions.Hosting.Internal.ApplicationLifetime", steps);
            Assert.Equal(evidence.OfType<AsyncCallsEvidence>().Last().Calls[0].Awaits.Type is var awaited && awaited.Contains("WhenAny", StringComparison.Ordinal) ? "System.Threading.Tasks.Task" : awaited, steps[^1]);
        }
    }

    // How a call that runtime async runs awaits a task, or the source of a ValueTask: the first object its task keeps.
    private const string RuntimeAsyncAwait = "System.Runtime.CompilerServices.RuntimeAsyncTaskContinuation";
    private const string RuntimeAsyncValueTaskAwait = "System.Runtime.CompilerServices.AsyncHelpers+ValueTaskSourceContinuation";

    // Whether a type holds a call of an async method: the box of its state machine, or for one that runtime async runs, a
    // type the runtime makes for the method's locals. An async iterator keeps its state machine in either form.
    private static bool IsCallOf(CorpusCase corpusCase, string type, string method) =>
        ClrTasks.AsyncMethod(type) == method || type.Contains($"+<{method[(method.LastIndexOf('.') + 1)..]}>d__", StringComparison.Ordinal) ||
        (corpusCase.RuntimeAsync && type.StartsWith("Continuation_", StringComparison.Ordinal));

    // The type of what a call awaits, by the kind of wait: a task, or a source of a ValueTask, of a channel or the program's.
    private static string Awaited(string waits) => waits == "value-task-source"
        ? @"^(System\.Threading\.Channels\.\w+AsyncOperation(<.+>)?|DumpMiner\.Corpus\.Scenarios\.Feeds\.Acknowledgement)$"
        : @"^System\.Threading\.(Tasks\.Task(<.+>)?|SemaphoreSlim\+TaskNode)$";

    // The calls are listed by address, at most the first 100, each by the object that holds it and what it awaits.
    private static void AssertCalls(CorpusCase corpusCase, AsyncCallsEvidence evidence, string method, string waits)
    {
        Assert.Equal(method, evidence.Method);
        Assert.Equal(Math.Min(evidence.Count, AsyncCallsEvidence.MaxCalls), evidence.Calls.Count);
        Assert.Equal(evidence.Calls.OrderBy(static c => Convert.ToUInt64(c.Call.Address, 16)), evidence.Calls);
        Assert.All(evidence.Calls, c => Assert.True(IsCallOf(corpusCase, c.Call.Type, method), $"{c.Call.Type} holds no call of {method}"));
        Assert.All(evidence.Calls, c => Assert.Matches(Awaited(waits), c.Awaits.Type));

        // Each call waits at an await of the method, on a line of the source that awaits.
        Assert.All(evidence.Calls, static c =>
        {
            AwaitPoint at = Assert.IsType<AwaitPoint>(c.WaitsAt);
            Assert.True(at.State >= 0);
            Assert.NotNull(at.IlOffset);
            Assert.Null(at.SourceNote);
            Assert.Contains("await ", SourceLine(Assert.IsType<SourceLocation>(at.Source)), StringComparison.Ordinal);
        });
    }

    // The line of a source file of the corpus, read from this checkout, which built it.
    private static string SourceLine(SourceLocation source) => File.ReadLines(RepositoryFiles.SourceOf(source.File)).ElementAt(source.Line - 1);

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_call_that_waits_at_a_later_await_names_that_await_and_not_the_first(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.IsNetFramework || corpusCase.Facts["laterAwaitIn"]?.GetValue<string>() is not { } method)
        {
            return;
        }

        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using var sources = new SourceLines(session);
        var awaits = new AwaitPoints(session, sources);
        var runtimeAsync = new RuntimeAsyncCalls(session.Runtime!, session);
        string machine = $"{method[..method.LastIndexOf('.')]}+<{method[(method.LastIndexOf('.') + 1)..]}>d__";
        ClrObject[] objects = [.. session.Runtime!.Heap.EnumerateObjects()];
        AwaitPoint[] points =
        [
            .. (corpusCase.RuntimeAsync
                ? objects.SelectMany(o => runtimeAsync.Of(o)?.Methods ?? []).Where(m => m.Name == method).Select(awaits.Of)
                : objects.Where(o => o.Type?.DisplayName?.Contains(machine, StringComparison.Ordinal) == true).Select(awaits.Of))
                .OfType<AwaitPoint>()
                .Where(static p => p.State > 0),
        ];

        Assert.NotEmpty(points);
        Assert.All(points, p => Assert.Contains(corpusCase.Facts["laterAwait"]!.GetValue<string>(), SourceLine(Assert.IsType<SourceLocation>(p.Source)), StringComparison.Ordinal));
    }

    // Calls that all await one completion source that only a static field holds: code that reads the field can still
    // complete it, so the finding has low confidence, says why, and shows how the field reaches the task.
    private static void AssertOnStaticSource(CorpusCase corpusCase, AnalysisReport report, Finding finding, string group, string method, int calls, string what)
    {
        string field = corpusCase.Facts[$"{group}Field"]!.GetValue<string>();
        Assert.Equal((FindingRole.Cause, Severity.High, Confidence.Low), (finding.Role, finding.Severity, finding.Confidence));
        Assert.Equal([Subject.Method(method), Subject.Field(field)], finding.Subjects);
        Assert.Empty(finding.NotChecked);
        Assert.Equal(
            $"Code that reads {field} can still complete the TaskCompletionSource, as for a gate that opens when startup ends; the dump cannot show whether any will.",
            finding.Doubt);
        AsyncCallsEvidence waiting = Assert.Single(finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<AsyncCallsEvidence>());
        Assert.Equal(calls, waiting.Count);
        Assert.InRange(calls, AsyncHangRule.MinCallsOnStaticSource, int.MaxValue);
        AssertCalls(corpusCase, waiting, method, "static-completion-source");
        string count = waiting.Count.ToString("N0", CultureInfo.InvariantCulture);
        Assert.Equal($"{{0}} of {{1}} may wait forever: each awaits {what}, such as {{2}}.", finding.Message.Template);
        Assert.Equal([$"{count} calls", method, field], finding.Message.Arguments.Select(static a => a.Text));
        Assert.Equal($"{count} calls of {method} that await {what}", waiting.Title);

        // The chain of references starts at the static field and ends at the task the calls await.
        ObjectPathEvidence path = Assert.Single(finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<ObjectPathEvidence>());
        Assert.Equal(finding.Message.Arguments[2].EvidenceId, report.Evidence.Single(e => e.Value == path).Key);
        Assert.Equal((RootKind.StaticField, field), (path.Root.Kind, path.Root.Name));
        Assert.Collection(
            path.Steps,
            static source => Assert.Matches(@"^System\.Threading\.Tasks\.TaskCompletionSource(<System\.Int32>)?$", source.Type),
            static task => Assert.Matches(@"^System\.Threading\.Tasks\.Task(<System\.Int32>)?$", task.Type));
    }

    // Calls that wait for a lock that an object they use holds in a field, and that nothing that can still run holds: code
    // that reaches the lock only through a static field can still release it, so the finding has medium confidence, says
    // why, names the field and shows how a root reaches the lock and its first wait.
    private static void AssertOnUnheldLock(CorpusCase corpusCase, AnalysisReport report, Finding finding, string group, string method, int calls, string what)
    {
        string field = corpusCase.Facts[$"{group}Field"]!.GetValue<string>();
        Assert.Equal((FindingRole.Cause, Severity.High, Confidence.Medium), (finding.Role, finding.Severity, finding.Confidence));
        Assert.Equal([Subject.Method(method), Subject.Field(field)], finding.Subjects);
        Assert.Empty(finding.NotChecked);
        Evidence[] evidence = [.. finding.EvidenceIds.Select(e => report.Evidence[e])];
        AsyncCallsEvidence waits = Assert.Single(evidence.OfType<AsyncCallsEvidence>());
        Assert.Equal(calls, waits.Count);
        Assert.InRange(calls, AsyncHangRule.MinCallsOnUnheldLock, int.MaxValue);
        AssertCalls(corpusCase, waits, method, "unheld-lock");
        string count = waits.Count.ToString("N0", CultureInfo.InvariantCulture);
        Assert.Equal($"{{0}} of {{1}} may wait forever: each awaits {what}.", finding.Message.Template);
        Assert.Equal([$"{count} calls", method, field], finding.Message.Arguments.Select(static a => a.Text));
        Assert.Equal($"{count} calls of {method} that await {what.Replace("{2}", field, StringComparison.Ordinal)}", waits.Title);

        // The chain of references starts at the static field of the lock's owner and goes through the field to the first
        // wait in the lock's list.
        string owner = field[..field.LastIndexOf('.')];
        ObjectPathEvidence path = Assert.Single(evidence.OfType<ObjectPathEvidence>());
        Assert.Equal(finding.Message.Arguments[2].EvidenceId, report.Evidence.Single(e => e.Value == path).Key);
        Assert.Equal((RootKind.StaticField, $"{owner}.Instance"), (path.Root.Kind, path.Root.Name));
        Assert.Equal([owner, "System.Threading.SemaphoreSlim", "System.Threading.SemaphoreSlim+TaskNode"], path.Steps.Select(static s => s.Type));
        Assert.Equal(field[(field.LastIndexOf('.') + 1)..], path.Steps[1].Field);
        Assert.Equal(
            $"Code that reaches the lock only through a static field, such as {path.Root.Name}, can still release it, and so can code that releases a lock it did not take, "
            + "as a resume after a pause does; the dump cannot show such code.",
            finding.Doubt);

        // The threads that wait for the lock in SemaphoreSlim.Wait, on its own lock or on a wait in its list, are cited
        // as waiting rather than holding it.
        int[] threads = [.. (corpusCase.Facts["waitingThreads"]?[field]?.AsArray() ?? []).Select(static t => t!.GetValue<int>()).Order()];
        CounterEvidence[] waiting = [.. evidence.OfType<CounterEvidence>().Where(static c => c.Name == "threads-waiting-for-the-lock")];
        if (threads.Length == 0)
        {
            Assert.Empty(waiting);
        }
        else
        {
            Assert.Equal(
                $"Threads {string.Join(" and ", threads)} wait for {field} in SemaphoreSlim.Wait, so they do not hold it",
                Assert.Single(waiting).Title);
        }
    }

    // A thread that sleeps for good is told by the code that made it sleep, read from the dump or, where a heap dump lacks
    // the module's image, as on Windows, from the same build of the module's file, which the finding then cites.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_thread_asleep_for_good_is_told_by_its_code_and_cited_when_that_code_is_read_outside_the_dump(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        string[] groups = [.. Groups(corpusCase).Where(g => corpusCase.Facts[$"{g}SleepingThread"] is not null)];
        if (groups.Length == 0)
        {
            return;
        }

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        AnalysisReport report = Analyze(corpusCase);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
        IReadOnlyList<ThreadActivity> activities = new ThreadStacks(session.Runtime!, dac: null, cancellationToken).Activities;
        foreach (string group in groups)
        {
            int thread = corpusCase.Facts[$"{group}SleepingThread"]!.GetValue<int>();
            SleepCheck sleep = Assert.IsType<SleepCheck>(Assert.Single(activities, a => a.Thread.ManagedThreadId == thread).CheckSleep(session));
            Assert.True(sleep.ForGood);
            Finding finding = Assert.Single(report.Findings, f => f.Subjects.Contains(Subject.Method(corpusCase.Facts[$"{group}Method"]!.GetValue<string>())));
            CounterEvidence[] cited =
            [
                .. finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<CounterEvidence>()
                    .Where(c => c.Name == "sleeps-read-outside-the-dump" && c.Title.StartsWith($"Thread {thread} sleeps for good", StringComparison.Ordinal)),
            ];
            Assert.Equal(sleep.FileSource is null ? 0 : 1, cited.Length);
        }

        Assert.DoesNotContain(report.Evidence.Values.OfType<CounterEvidence>(), static c => c.Name == "sleeps-not-checked");
    }

    // A debug build makes an async method's state machine a class, an object of its own, which the calls count as part
    // of them; an optimized one keeps it in the task, and runtime async needs none in either build.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Calls_of_a_debug_build_are_found_with_their_state_machines(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        string[] groups = [.. Groups(corpusCase).Where(g => corpusCase.Facts[$"{g}StateMachines"] is not null)];
        if (groups.Length == 0)
        {
            return;
        }

        using OpenDump dump = corpusCase.Open();
        Dictionary<string, (int Count, bool ValueType)> machines = [];
        foreach (ClrObject obj in dump.Runtime.Heap.EnumerateObjects())
        {
            if (obj.Type is { DisplayName: { } name } type && name.Contains(">d__", StringComparison.Ordinal) && !name.Contains("AsyncStateMachineBox", StringComparison.Ordinal))
            {
                machines[name] = (machines.GetValueOrDefault(name).Count + 1, type.IsValueType);
            }
        }

        foreach (string group in groups)
        {
            string method = corpusCase.Facts[$"{group}Method"]!.GetValue<string>();
            string prefix = $"{method[..method.LastIndexOf('.')]}+<{method[(method.LastIndexOf('.') + 1)..]}>d__";
            int objects = machines.Where(m => m.Key.StartsWith(prefix, StringComparison.Ordinal)).Sum(static m => m.Value.Count);
            Assert.Equal(!corpusCase.RuntimeAsync && corpusCase.Facts[$"{group}StateMachines"]!.GetValue<string>() == "class" ? corpusCase.Facts[$"{group}Calls"]!.GetValue<int>() : 0, objects);
        }
    }

    // ClrMD lists no method whose native code it cannot describe: a heap dump of .NET 10 on Windows lacks the GC
    // information of code compiled without optimizations, so the class state machine of a debug build has no MoveNext
    // among its methods there. The module's metadata defines it, with the same IL, which shows how the lock is used.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_state_machine_s_MoveNext_is_read_from_metadata_as_the_runtime_lists_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        string[] groups =
        [
            .. Groups(corpusCase).Where(g => corpusCase.Facts[$"{g}StateMachines"]?.GetValue<string>() == "class" && corpusCase.Facts[$"{g}Waits"]?.GetValue<string>() == "unheld-lock"),
        ];
        if (groups.Length == 0 || corpusCase.RuntimeAsync)
        {
            return;
        }

        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrType[] types = [.. session.Runtime!.Heap.EnumerateObjects().Select(static o => o.Type).OfType<ClrType>().DistinctBy(static t => t.MethodTable)];
        foreach (string group in groups)
        {
            string method = corpusCase.Facts[$"{group}Method"]!.GetValue<string>();
            string prefix = $"{method[..method.LastIndexOf('.')]}+<{method[(method.LastIndexOf('.') + 1)..]}>d__";
            ClrType machine = Assert.Single(types, t => t.DisplayName?.StartsWith(prefix, StringComparison.Ordinal) == true);
            MethodIL defined = Assert.IsType<MethodIL>(MethodBodyReader.ReadDefined(session, machine, "MoveNext")?.IL);
            Assert.NotNull(defined.MetadataSource);
            if (machine.Methods.FirstOrDefault(static m => m.Name == "MoveNext") is { } listed)
            {
                Assert.Equal(Assert.IsType<MethodIL>(MethodBodyReader.Read(session, listed).IL).Instructions, defined.Instructions);
            }

            string field = corpusCase.Facts[$"{group}Field"]!.GetValue<string>();
            Assert.True(SemaphoreWaiters.ReleasesField(defined.Instructions, field[..field.LastIndexOf('.')], field[(field.LastIndexOf('.') + 1)..]));
            Assert.Null(MethodBodyReader.ReadDefined(session, machine, "NoSuchMethod"));
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Waits_that_something_else_can_end_are_ruled_out(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["checkedTasks"] is not { } checkedTasks)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        RuleRun run = Assert.Single(report.Rules);
        Assert.Equal(RuleOutcome.RuledOut, run.Outcome);
        Assert.Equal(
            $"{run.Notable} {checkedTasks.GetValue<int>().ToString("N0", CultureInfo.InvariantCulture)} tasks that async calls of the program await can still be completed: something that does not wait for them can reach them.",
            run.Message);
        Assert.Empty(run.EvidenceIds);
    }

    // No problem that the rule can show, but of a program that hangs these calls are the place to look first.
    [Theory]
    [MemberData(nameof(Cases))]
    public void The_verdict_names_the_async_calls_that_wait_when_nothing_is_found(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["waitingCalls"] is not JsonArray waiting)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        RuleRun run = Assert.Single(report.Rules);
        string? sentence = waiting.Count == 0 ? null : "Async calls that wait are often normal, but the place to look first if the program hangs: "
            + string.Join("; ", waiting.Select(static w => $"{w!["calls"]} of {w["method"]}, each for {w["for"]}"))
            + (corpusCase.Facts["otherWaitingMethods"] is { } others ? $"; and those of {others} more methods." : ".");
        Assert.Equal(RuleOutcome.RuledOut, run.Outcome);
        Assert.Equal(sentence, run.Notable);
        Assert.StartsWith(sentence ?? "1 task that", run.Message, StringComparison.Ordinal);
        Assert.Equal(waiting.Select(static w => Subject.Method(w!["method"]!.GetValue<string>())), run.Subjects);
        Assert.StartsWith($"No known problem was found. {(sentence is null ? "" : $"{sentence} ")}Ruled out 1 of 1 check", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Tasks_past_the_limit_are_counted_and_no_call_that_waits_for_them_is_reported(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        string[] groups = [.. Groups(corpusCase)];
        if (corpusCase.IsNetFramework || (groups.Length == 0 && corpusCase.Facts["checkedTasks"] is null))
        {
            return;
        }

        // With no room, every task that something waits for is past the limit: each hung holder, and each task the
        // trap's calls await.
        AnalysisReport none = Analyze(corpusCase, new AsyncHangRule(maxWaitingObjects: 0));
        RuleRun run = Assert.Single(none.Rules);
        Assert.Equal(RuleOutcome.RuledOut, run.Outcome);
        CounterEvidence all = Assert.IsType<CounterEvidence>(none.Evidence[Assert.Single(run.EvidenceIds)]);
        Assert.Equal(("waits-past-the-limit", CounterUnit.Count), (all.Name, all.Unit));
        long holders = groups.Sum(group => corpusCase.Facts[$"{group}Calls"]!.GetValue<int>() / (corpusCase.Facts[$"{group}CallsPerHolder"]?.GetValue<int>() ?? 1));
        Assert.InRange(all.Value, Math.Max(holders, corpusCase.Facts["checkedTasks"]?.GetValue<int>() ?? 0), long.MaxValue);
        Assert.Equal(
            "No async call that the rule followed awaits a task that waits for its completion source, a semaphore or to be started, or the source of a ValueTask. "
            + $"{all.Value.ToString("N0", CultureInfo.InvariantCulture)} tasks were not followed: the rule follows at most 0 objects that wait for tasks.",
            run.Message);

        // The calls of a method that all wait for one task hold more objects than they are: past a limit of that many,
        // the method is not reported, and what is reported cites the tasks that were not followed.
        foreach (string group in groups.Where(g => corpusCase.Facts[$"{g}CallsPerHolder"]?.GetValue<int>() == corpusCase.Facts[$"{g}Calls"]!.GetValue<int>()))
        {
            int calls = corpusCase.Facts[$"{group}Calls"]!.GetValue<int>();
            AnalysisReport some = Analyze(corpusCase, new AsyncHangRule(maxWaitingObjects: calls));
            CounterEvidence pastLimit = Assert.Single(some.Evidence.Values.OfType<CounterEvidence>(), static c => c.Name == "waits-past-the-limit");
            Assert.InRange(pastLimit.Value, 1, all.Value);
            Assert.DoesNotContain(some.Findings, f => f.Subjects.Contains(Subject.Method(corpusCase.Facts[$"{group}Method"]!.GetValue<string>())));
            Assert.All(some.Findings, finding => Assert.Contains(finding.EvidenceIds, e => some.Evidence[e] == pastLimit));
        }
    }

    // The findings past the limit are the last in the rule's order, and each finding says how many they are.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Findings_past_the_limit_are_counted(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.IsNetFramework || Groups(corpusCase).Count() < 3)
        {
            return;
        }

        AnalysisReport all = Analyze(corpusCase);
        Assert.DoesNotContain(all.Evidence.Values.OfType<CounterEvidence>(), static c => c.Name == "findings-left-out");
        foreach (int limit in (int[])[1, all.Findings.Count - 1])
        {
            AnalysisReport some = Analyze(corpusCase, new AsyncHangRule(maxFindings: limit));
            Assert.Equal((RuleOutcome.Found, null), (some.Rules.Single().Outcome, some.Rules.Single().Message));
            Assert.Equal(all.Findings.Take(limit).Select(static f => f.Message.Text), some.Findings.Select(static f => f.Message.Text));
            CounterEvidence leftOut = Assert.Single(some.Evidence.Values.OfType<CounterEvidence>(), static c => c.Name == "findings-left-out");
            Assert.Equal((all.Findings.Count - limit, CounterUnit.Count), (leftOut.Value, leftOut.Unit));
            Assert.All(some.Findings, finding => Assert.Contains(finding.EvidenceIds, e => some.Evidence[e] == leftOut));
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_wait_takes_its_objects_from_the_limit_and_one_past_it_spends_the_rest(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.IsNetFramework || !Groups(corpusCase).Any())
        {
            return;
        }

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        ObjectPathEvidence[] paths = [.. Analyze(corpusCase).Evidence.Values.OfType<ObjectPathEvidence>()];
        Assert.NotEmpty(paths);
        using var session = DumpSession.Open(corpusCase.DumpPath, cancellationToken: cancellationToken);
        ClrHeap heap = session.Runtime!.Heap;
        var calls = new RuntimeAsyncCalls(session.Runtime, session);
        var valueTasks = new ValueTaskWaits(heap.EnumerateObjects().Where(static o => o.Type is { } type && ClrTasks.IsTask(type)), calls, cancellationToken);
        foreach (ObjectPathEvidence path in paths)
        {
            // The path ends at the task, or the source of a ValueTask, that the calls wait for.
            ClrObject task = heap.GetObject(Address(path.Steps[^1]));
            int budget = int.MaxValue;
            AsyncHangRule.WaitChain chain = Assert.IsType<AsyncHangRule.WaitChain>(AsyncHangRule.Chain(task, calls, valueTasks, ref budget, cancellationToken));
            Assert.NotEmpty(chain.Calls);

            // Each object that waits takes a place, and each slot of a list of continuations, but not the list itself.
            int taken = int.MaxValue - budget;
            ClrObject[] lists = [.. chain.Objects.Select(heap.GetObject).Where(static o => o.Type?.DisplayName is "System.Collections.Generic.List<System.Object>" or "System.Object[]")];
            Assert.Equal(chain.Objects.Count - lists.Length + lists.Where(static o => o.IsArray).Sum(static o => o.AsArray().Length), taken);
            foreach (int spare in (int[])[0, 5])
            {
                budget = taken + spare;
                Assert.Equal(chain.Objects, AsyncHangRule.Chain(task, calls, valueTasks, ref budget, cancellationToken)?.Objects);
                Assert.Equal(spare, budget);
            }

            budget = taken - 1;
            Assert.Null(AsyncHangRule.Chain(task, calls, valueTasks, ref budget, cancellationToken));
            Assert.Equal(0, budget);
        }

        static ulong Address(PathStep step) => ulong.Parse(step.Address.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_task_whose_list_of_continuations_holds_none_has_nothing_that_waits(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.IsNetFramework || corpusCase.Facts["unansweredIn"] is not { } unanswered)
        {
            return;
        }

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using OpenDump dump = corpusCase.Open();
        var calls = new RuntimeAsyncCalls(dump.Runtime, session: null);
        var valueTasks = new ValueTaskWaits([], calls, cancellationToken);
        ClrObject quotes = dump.StaticObject(unanswered.GetValue<string>());
        ClrArray items = quotes.ReadObjectField("_items").AsArray();
        ClrObject[] tasks = [.. Enumerable.Range(0, quotes.ReadField<int>("_size")).Select(i => items.GetObjectValue(i).ReadObjectField("_task"))];
        Assert.Equal(2, tasks.Length);
        foreach (ClrObject task in tasks)
        {
            // The list must have room for its slots, and then takes nothing: an empty one, not even from a spent limit.
            int slots = task.ReadObjectField("m_continuationObject").ReadObjectField("_items").AsArray().Length;
            int budget = slots;
            Assert.Empty(Assert.IsType<AsyncHangRule.WaitChain>(AsyncHangRule.Chain(task, calls, valueTasks, ref budget, cancellationToken)).Objects);
            Assert.Equal(slots, budget);
            if (slots > 0)
            {
                budget = slots - 1;
                Assert.Null(AsyncHangRule.Chain(task, calls, valueTasks, ref budget, cancellationToken));
                Assert.Equal(0, budget);
            }
        }

        // One race leaves the shared empty array; more leave a list with the room it first took.
        Assert.Equal([0, 4], tasks.Select(static t => t.ReadObjectField("m_continuationObject").ReadObjectField("_items").AsArray().Length));
    }

    private static IEnumerable<string> Groups(CorpusCase corpusCase) =>
        corpusCase.Facts.Select(static fact => fact.Key)
            .Where(static key => key.EndsWith("Method", StringComparison.Ordinal))
            .Select(static key => key[..^"Method".Length])
            .Where(group => corpusCase.Facts.ContainsKey($"{group}Calls"));

    private static AnalysisReport Analyze(CorpusCase corpusCase, AsyncHangRule? rule = null, params string[] otherRules) =>
        (rule is not null ? new AnalysisRunner([rule]) : AnalysisRunner.CreateDefault()).Analyze(
            corpusCase.DumpPath,
            new AnalysisOptions { RuleIds = new HashSet<string> { "DM0010" }.Union(otherRules).ToHashSet(), Dump = corpusCase.OpenOptions },
            TestContext.Current.CancellationToken);
}
