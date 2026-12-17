// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Rules;
using DumpMiner.Tests.Analysis;

namespace DumpMiner.Tests.Rules;

/// <summary>
/// Checks that cannot read .NET Framework's data did not look for their problem there, so they never say that it cannot
/// occur. The corpus has .NET Framework dumps on Windows only; these rules decide before they read the runtime.
/// </summary>
public sealed class UnsupportedRuntimeTests
{
    private static readonly DumpSummary Framework = new(
        @"C:\dumps\shop.dmp",
        DumpOS.Windows,
        "X64",
        [new RuntimeSummary(RuntimeKind.Framework, "4.8.9300.0", null, @"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\clr.dll", null, [], 3, 1 << 20, 1, true, false, null, null)]);

    public static TheoryData<string, string> Rules => new()
    {
        { "DM0010", ".NET Framework resumes async methods through MoveNextRunner objects, which this check does not follow, so an async hang is not ruled out." },
        { "DM0106", ".NET Framework's HttpClient keeps its connections in service points, which this check does not read, so HttpClient misuse is not ruled out." },
    };

    [Theory]
    [MemberData(nameof(Rules))]
    public void A_check_that_does_not_read_NET_Framework_is_inconclusive_there(string id, string message)
    {
        IRule rule = BuiltInRules.Create().Single(r => r.Descriptor.Id == id);

        AnalysisReport report = Analyze(Framework, rule);

        RuleRun run = Assert.Single(report.Rules);
        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.RuntimeNotSupported, message), (run.Outcome, run.ReasonCode, run.Message));
        Assert.Equal((AnalysisStatus.Partial, VerdictKind.Inconclusive), (report.Status, report.Verdict.Kind));
        Assert.Equal(
            "Inconclusive. No known problem was found, but 1 of 1 checks could not be done, because it does not read this .NET runtime's data. Ruled out 0 of 1 checks.",
            report.Verdict.Text);
    }

    [Fact]
    public void A_heap_the_dump_lacks_is_reported_before_the_runtime_for_HttpClient_misuse()
    {
        DumpSummary partial = Framework with { Runtimes = [Framework.Runtimes[0] with { ManagedHeapCoverage = 0.5, ManagedHeapWalkable = false }] };

        RuleRun run = Assert.Single(Analyze(partial, BuiltInRules.Create().Single(r => r.Descriptor.Id == "DM0106")).Rules);

        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.HeapNotInDump), (run.Outcome, run.ReasonCode));
    }

    [Fact]
    public void Only_a_NET_Framework_runtime_that_opened_counts()
    {
        RuntimeSummary failed = Framework.Runtimes[0] with { Error = "No DAC was found.", ErrorCode = RuntimeOpenError.DacNotFound };
        RuntimeSummary core = Framework.Runtimes[0] with { Kind = RuntimeKind.Core };
        List<bool> seen = [];
        var rule = new FakeRule("DM9001", RuleCost.Stacks, (context, _) =>
        {
            seen.Add(context.IsNetFramework);
            return new RuledOut("Not here.");
        });

        Analyze(Framework with { Runtimes = [failed, core] }, rule);
        Analyze(Framework, rule);

        Assert.Equal([false, true], seen);
    }

    private static AnalysisReport Analyze(DumpSummary dump, IRule rule)
    {
        // These checks decide from the dump's summary before they read the runtime, so they need no dump.
        using var state = new AnalysisState(dump, runtime: null!, TestContext.Current.CancellationToken);
        return Assert.IsType<AnalysisCompleted>(new AnalysisRunner([rule])
            .Execute(dump, state, new AnalysisOptions(), TimeProvider.System.GetTimestamp(), 0, TestContext.Current.CancellationToken)
            .Last().Value).Report;
    }
}
