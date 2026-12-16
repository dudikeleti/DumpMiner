// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap for leak and growth rules: a large batch that only a waiting thread's locals hold, which ends with the batch.</summary>
internal sealed class BatchInProgressScenario : Scenario
{
    private const int StatementCount = 20_000;

    private const int PreviewCount = 500;

    public override string Name => "batch-in-progress";

    public override string Title => "Large work in progress on a thread's stack, not a leak (trap)";

    public override string Description =>
        "Thread StatementRun has rendered 20,000 statements of 1 KB and waits for the printer, holding the printer's " +
        "lock, which no other thread waits for; the printer is in the static set PrintRoom.Busy, which took its hash code " +
        "while the lock was held, so the lock is in the printer's sync block. Its locals hold a list of " +
        "the statements, which only grew and keeps most of the heap alive; the run's progress object, whose event " +
        "alone references 20,000 page counters; and a list of 500 statements open in preview, each subscribed to the " +
        "static Branding.Changed event. Only the thread's stack holds the two lists and the progress object, and all " +
        "of it is released when the run ends, so neither memory growth nor a leak is a correct finding.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["memory-leak", "memory-growth"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        using var rendered = new ManualResetEventSlim();

        // Never set: the printer stays busy until the process is dumped.
        var printerFree = new ManualResetEventSlim();
        var printer = new Statements.Printer("statements");
        var run = ScenarioContext.StartThread("StatementRun", () =>
            Statements.StatementRun.Render(StatementCount, PreviewCount, printer, rendered, printerFree));
        rendered.Wait();
        ScenarioContext.WaitUntil(() => (run.ThreadState & ThreadState.WaitSleepJoin) != 0, "the statement run waits for the printer");

        // Leaves in the dump only what the run's locals keep alive, not the invocation lists its subscriptions replaced.
        GC.Collect();

        return new JsonObject
        {
            ["thread"] = new JsonObject
            {
                ["name"] = run.Name,
                ["managedThreadId"] = run.ManagedThreadId,
                ["method"] = "DumpMiner.Corpus.Scenarios.Statements.StatementRun.Render",
            },
            ["statementType"] = typeof(Statements.Statement).FullName,
            ["statementCount"] = StatementCount,
            ["progressType"] = typeof(Statements.RunProgress).FullName,
            ["counterType"] = typeof(Statements.PageCounter).FullName,
            ["counterCount"] = StatementCount,
            ["previewType"] = typeof(Statements.StatementPreview).FullName,
            ["previewCount"] = PreviewCount,
            ["subscribedTo"] = "DumpMiner.Corpus.Scenarios.Statements.Branding.Changed",
            ["printerType"] = typeof(Statements.Printer).FullName,
            ["busyPrinters"] = "DumpMiner.Corpus.Scenarios.Statements.PrintRoom.Busy",
        };
    }
}
