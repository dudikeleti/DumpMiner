// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Ledger;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap for a native memory rule: a large, healthy managed heap and no native memory growth.</summary>
internal sealed class InFlightWorkSetScenario : Scenario
{
    private const int Pages = 64;
    private const int EntriesPerPage = 2_000;

    public override string Name => "in-flight-work-set";

    public override string Title => "A reconciliation holds 256 MiB of parsed pages while it waits for the database (trap)";

    public override string Description =>
        "Thread Reconciliation has parsed a ledger file of 64 pages, each a 4 MiB raw page on the large object heap and " +
        "2,000 entries, and waits for the database to post them in one transaction. Only the thread's locals hold the " +
        "pages, and the work ends with the transaction, so most of the process's memory is a large managed heap in " +
        "use, with no native memory growth: neither native memory nothing accounts for, nor a leak, memory growth or " +
        "a fragmented large object heap is a correct finding.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["native-memory"];

    public override JsonObject Arrange(ScenarioContext context)
    {
        using var parsed = new ManualResetEventSlim();

        // Never set: the database stays busy until the process is dumped.
        var databaseFree = new ManualResetEventSlim();
        var run = ScenarioContext.StartThread("Reconciliation", () => Reconciliation.Run(Pages, EntriesPerPage, parsed, databaseFree));
        parsed.Wait();
        ScenarioContext.WaitUntil(() => (run.ThreadState & ThreadState.WaitSleepJoin) != 0, "the reconciliation waits for the database");
        GC.Collect();

        return new JsonObject
        {
            ["thread"] = new JsonObject
            {
                ["name"] = run.Name,
                ["managedThreadId"] = run.ManagedThreadId,
                ["method"] = "DumpMiner.Corpus.Scenarios.Ledger.Reconciliation.Run",
            },
            ["pageType"] = typeof(LedgerPage).FullName,
            ["pages"] = Pages,
            ["pageBytes"] = Reconciliation.PageBytes,
            ["entries"] = Pages * EntriesPerPage,
        };
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];
}
