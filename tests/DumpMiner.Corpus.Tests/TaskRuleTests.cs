// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>Checks the rules that read tasks from the heap against the labels and facts of every corpus dump.</summary>
public sealed class TaskRuleTests
{
    private static readonly string[] TaskRules = ["DM0009"];

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Task_rules_report_only_labelled_problems(string id)
    {
        var corpusCase = CorpusCase.Load(id);

        AnalysisReport report = Analyze(corpusCase);

        Assert.Equal(AnalysisStatus.Complete, report.Status);
        var problems = report.Rules.Select(r => r.Problem).ToHashSet();
        var allowed = corpusCase.Expected.Concat(corpusCase.Tolerated).Where(f => problems.Contains(f.Problem)).ToList();
        Assert.All(report.Findings, finding => Assert.Contains(allowed, label => label.IsMatchedBy(finding)));
        Assert.All(corpusCase.Expected.Where(f => problems.Contains(f.Problem)), label => Assert.Contains(report.Findings, label.IsMatchedBy));
        Assert.All(report.Rules, run => Assert.Equal(run.FindingIds.Count > 0 ? RuleOutcome.Found : RuleOutcome.RuledOut, run.Outcome));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Faulted_tasks_are_counted_with_those_already_unreachable(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["keptFaulted"] is not { } kept)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        Finding finding = Assert.Single(report.Findings);
        long dropped = corpusCase.Facts["droppedFaulted"]!.GetValue<long>();
        double faulted = Counter(report, finding, "unobserved-faulted-tasks");
        double unreachable = Counter(report, finding, "unreachable-unobserved-faulted-tasks");
        if (corpusCase.Facts["noGcRegion"]!.GetValue<bool>())
        {
            // A stale address of a dropped task left on a stack makes it look referenced, so a few can look reachable.
            Assert.Equal(kept.GetValue<long>() + dropped, faulted);
            Assert.InRange(unreachable, dropped - (dropped / 10), dropped);
        }
        else
        {
            Assert.InRange(faulted, kept.GetValue<long>(), kept.GetValue<long>() + dropped);
        }

        string method = corpusCase.Facts["faultedMethod"]!.GetValue<string>();
        string exceptionType = corpusCase.Facts["exceptionType"]!.GetValue<string>();
        Assert.Equal("{0} of {1} faulted with {2}, and no code observed the exception.", finding.Message.Template);
        Assert.Equal($"{faulted} tasks of {method} faulted with {exceptionType}, and no code observed the exception.", finding.Message.Text);

        ExceptionEvidence exception = Assert.Single(finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<ExceptionEvidence>());
        Assert.Equal(exceptionType, exception.Exception.Type);
        Assert.Contains(finding.Subjects, s => s.Kind == SubjectKind.Method && s.Id == corpusCase.Facts["throwingMethod"]!.GetValue<string>());
    }

    // The task of a call that runtime async ran no longer says which method it was, so the stack of its exception does. ClrMD
    // reads no precompiled method of an assembly that the dump does not list, which on macOS is any, among them the
    // runtime's own that resumes the calls.
    [Theory]
    [MemberData(nameof(CorpusCase.RuntimeAsyncIds), MemberType = typeof(CorpusCase))]
    public void A_faulted_call_is_named_also_when_ClrMD_lacks_the_methods_of_its_stack(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["faultedMethod"]?.GetValue<string>() is not { } method)
        {
            return;
        }

        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        var calls = new RuntimeAsyncCalls(session.Runtime!, session);
        (ClrMethod? Method, ulong InstructionPointer)[][] stacks =
        [
            .. session.Runtime!.Heap.EnumerateObjects()
                .Where(o => o.Type?.DisplayName == corpusCase.Facts["exceptionType"]!.GetValue<string>())
                .Select(static o => o.AsException()!.EnumerateExceptionStackTrace().Select(static f => (f.Method, f.InstructionPointer)).ToArray())
                .Where(static stack => stack.Length > 0),
        ];

        Assert.NotEmpty(stacks);
        Assert.All(stacks.SelectMany(static stack => stack).Distinct(), frame =>
        {
            string? name = calls.NameAt(frame.InstructionPointer - 1);
            Assert.True(name is not null, $"The runtime's library names no method at 0x{frame.InstructionPointer:x}; ClrMD reads {frame.Method?.Signature ?? "none"}.");
            if (frame.Method is { } read)
            {
                Assert.Equal(RuntimeAsyncCalls.NameOf(read), name);
            }
        });
        Assert.All(stacks, stack =>
        {
            Assert.Equal(method, calls.Faulted(stack));
            Assert.Equal(method, calls.Faulted([.. stack[..^1], stack[^1] with { Method = null }]));
            Assert.Equal(method, calls.Faulted(stack.Select(static frame => frame with { Method = null })));
        });
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Observed_faults_and_those_held_by_pending_WhenAll_tasks_are_ruled_out(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["observedFaulted"] is not { } observed)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        RuleRun run = Assert.Single(report.Rules);
        Assert.Equal(RuleOutcome.RuledOut, run.Outcome);
        Assert.Contains($"{observed.GetValue<int>()} tasks observed, {corpusCase.Facts["heldByPendingBatches"]!.GetValue<int>()} tasks held by pending tasks", run.Message, StringComparison.Ordinal);
    }

    private static AnalysisReport Analyze(CorpusCase corpusCase) =>
        AnalysisRunner.CreateDefault().Analyze(
            corpusCase.DumpPath,
            new AnalysisOptions { RuleIds = TaskRules.ToHashSet(), Dump = corpusCase.OpenOptions },
            TestContext.Current.CancellationToken);

    private static double Counter(AnalysisReport report, Finding finding, string name) =>
        finding.EvidenceIds.Select(id => report.Evidence[id]).OfType<CounterEvidence>().Single(c => c.Name == name).Value;
}
