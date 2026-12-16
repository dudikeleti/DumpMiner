// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Pricing;
using DumpMiner.Corpus.Scenarios.Reporting;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Threads that run code of the program without waiting: three in a loop that never ends, or, as a trap, two that each
/// work through a long computation that ends.
/// </summary>
internal sealed class HotLoopScenario : Scenario
{
    private const int Repricers = 3;

    private readonly bool _endless;

    private HotLoopScenario(bool endless) => _endless = endless;

    /// <summary>Three threads recalculate prices in a loop that never converges.</summary>
    public static HotLoopScenario Endless { get; } = new(endless: true);

    /// <summary>Trap: two threads each run a long computation of their own that ends.</summary>
    public static HotLoopScenario InProgress { get; } = new(endless: false);

    public override string Name => _endless ? "hot-loop" : "report-in-progress";

    public override string Title => _endless
        ? "Three threads recalculate prices in a loop that never ends"
        : "Two threads each work through a long computation that ends (trap)";

    public override string Description => _endless
        ? "Three Repricer threads run PriceSolver.Converge, whose estimates swing between two prices and never come " +
          "within the tolerance, so each thread spins on a core for as long as the process lives. They wait for " +
          "nothing: the process burns three cores in one method of the program."
        : "One thread adds up a quarter's ledger in QuarterlyReport.TotalLedger and another computes the archive's " +
          "checksum in QuarterlyReport.ChecksumArchive. Both are running, but each computation ends, and one dump " +
          "cannot tell a moment of work from a loop that never ends: no method runs on more than one thread, so a " +
          "high-cpu finding is a false positive.";

    public override string Problem => _endless ? "high-cpu" : "none";

    public override IReadOnlyList<string> TrapFor => _endless ? [] : ["high-cpu"];

    public override JsonObject Arrange(ScenarioContext context) => _endless ? ArrangeEndless() : ArrangeInProgress();

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        _endless ? [new ExpectedFinding(Problem, [Subject.Method(facts["hotMethod"]!.GetValue<string>())])] : [];

    private static JsonObject ArrangeEndless()
    {
        var ids = new int[Repricers];
        var threads = Enumerable.Range(0, Repricers)
            .Select(i => ScenarioContext.StartThread($"Repricer-{i + 1}", () =>
            {
                ids[i] = Environment.CurrentManagedThreadId;
                PriceSolver.Converge(100.0 + i, 101.5);
            }))
            .ToArray();
        ScenarioContext.WaitUntil(() => PriceSolver.Running == Repricers, "every repricer runs");

        // Let the loops leave the runtime's first, unoptimized code.
        Thread.Sleep(500);
        return new JsonObject
        {
            ["hotMethod"] = "DumpMiner.Corpus.Scenarios.Pricing.PriceSolver.Converge",
            ["hotThreads"] = new JsonArray([.. ids.Select(id => (JsonNode)id)]),
            ["threadNames"] = new JsonArray([.. threads.Select(t => (JsonNode)t.Name!)]),
        };
    }

    private static JsonObject ArrangeInProgress()
    {
        int ledger = 0;
        int archive = 0;
        ScenarioContext.StartThread("Quarterly totals", () =>
        {
            ledger = Environment.CurrentManagedThreadId;
            QuarterlyReport.TotalLedger();
        });
        ScenarioContext.StartThread("Archive checksum", () =>
        {
            archive = Environment.CurrentManagedThreadId;
            QuarterlyReport.ChecksumArchive();
        });
        ScenarioContext.WaitUntil(() => QuarterlyReport.Running == 2, "both computations run");
        Thread.Sleep(500);
        return new JsonObject
        {
            ["runningMethods"] = new JsonArray(
                new JsonObject { ["method"] = "DumpMiner.Corpus.Scenarios.Reporting.QuarterlyReport.TotalLedger", ["thread"] = ledger },
                new JsonObject { ["method"] = "DumpMiner.Corpus.Scenarios.Reporting.QuarterlyReport.ChecksumArchive", ["thread"] = archive }),
        };
    }
}
