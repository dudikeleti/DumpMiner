// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap for crash rules: exceptions are thrown and caught, and the process keeps running.</summary>
internal sealed class HandledExceptionScenario : Scenario
{
    public override string Name => "handled-exception";

    public override string Title => "Exceptions thrown and handled, no crash (trap)";

    public override string Description =>
        "The Importer thread skips a row it cannot parse: PriceParser.Parse throws FormatException, ImportJob.Run " +
        "catches it, and the thread goes on to wait for the next batch, so no exception is in flight on it. The " +
        "Retrier thread caught the same exception and waits inside its catch block for a signal to retry, so its " +
        "exception is still in flight but handled. The process did not crash, and an unhandled-exception finding is " +
        "a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["unhandled-exception"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
    [
        new("exception-in-flight", [
            Subject.Thread(facts["retrier"]!["managedThreadId"]!.GetValue<int>()),
            Subject.Type(facts["exceptionType"]!.GetValue<string>())]),
    ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        using var importerIdle = new ManualResetEventSlim();
        using var retrierWaiting = new ManualResetEventSlim();
        var never = new ManualResetEventSlim();
        int importerId = 0, retrierId = 0;

        ScenarioContext.StartThread("Importer", () =>
        {
            importerId = Environment.CurrentManagedThreadId;
            Imports.ImportJob.Run(["12.50", "n/a", "7.25"]);
            importerIdle.Set();
            Imports.ImportJob.WaitForNextBatch(never);
        });
        ScenarioContext.StartThread("Retrier", () =>
        {
            retrierId = Environment.CurrentManagedThreadId;
            Imports.RetryPolicy.ParseOrWaitForRetry("n/a", retrierWaiting, never);
        });

        importerIdle.Wait();
        retrierWaiting.Wait();

        return new JsonObject
        {
            ["exceptionType"] = typeof(FormatException).FullName,
            ["throwingMethod"] = "DumpMiner.Corpus.Scenarios.Imports.PriceParser.Parse",
            ["importer"] = new JsonObject
            {
                ["managedThreadId"] = importerId,
                ["catchingMethod"] = "DumpMiner.Corpus.Scenarios.Imports.ImportJob.Run",
                ["waitingMethod"] = "DumpMiner.Corpus.Scenarios.Imports.ImportJob.WaitForNextBatch",
                ["rejectedBy"] = "DumpMiner.Corpus.Scenarios.Imports.ImportJob.Rejected",
                ["rejected"] = Imports.ImportJob.Rejected.Count,
            },
            ["retrier"] = new JsonObject
            {
                ["managedThreadId"] = retrierId,
                ["catchingMethod"] = "DumpMiner.Corpus.Scenarios.Imports.RetryPolicy.ParseOrWaitForRetry",
            },
        };
    }
}
