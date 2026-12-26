// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap for leak rules: what a token, a subject, a messenger, a table and a queue hold, all of it in use.</summary>
internal sealed class SubscriptionsInUseScenario : Scenario
{
    private const int Count = 1_000;
    private const int Printed = 100;

    private const string Namespace = "DumpMiner.Corpus.Scenarios.Depot.";

    private static readonly Type[] JobTypes =
    [
        typeof(Depot.ScanJob), typeof(Depot.SortJob), typeof(Depot.LoadJob), typeof(Depot.TrackJob), typeof(Depot.ScreenJob), typeof(Depot.CallJob),
        typeof(Depot.DoorJob), typeof(Depot.WeighJob), typeof(Depot.MapJob), typeof(Depot.ChargeJob),
    ];

    public override string Name => "subscriptions-in-use";

    public override string Title => "Many subscriptions that are not events, all in use (trap)";

    public override string Description =>
        "The depot of token-callback-leak, subscription-leaks and library-subscription-leaks with nothing finished: 1,000 of each type of job run, in Job.Running. Four async " +
        "methods of UntilStopped have 1,000 calls each that wait until the depot stops: in Task.Delay and " +
        "SemaphoreSlim.WaitAsync with the token of App.Stopping, and for a TaskCompletionSource that a callback of the " +
        "token completes, once in a lambda and once in an object. Command.Table has 1,000 commands that only the table's " +
        "delegates hold, and Print.Waiting is a queue of 1,000 labels to print that only its delegates hold. A memory-leak " +
        "finding is a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["memory-leak"];

    public override bool HasAsyncMethods => true;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        ScenarioContext.StartThread("Depot", () =>
        {
            for (int i = 0; i < Count; i++)
            {
                Depot.Job.Running.AddRange([new Depot.ScanJob(), new Depot.SortJob(), new Depot.LoadJob(i), new Depot.TrackJob(i), new Depot.ScreenJob(), new Depot.CallJob()]);
                Depot.Job.Running.AddRange([new Depot.DoorJob(), new Depot.WeighJob(i), new Depot.MapJob(), new Depot.ChargeJob()]);
                _ = Depot.UntilStopped.WithDelay(i);
                _ = Depot.UntilStopped.WithSemaphore(i);
                _ = Depot.UntilStopped.WithSource(i);
                _ = Depot.UntilStopped.WithObject(i);
                Depot.Command.Add($"command {i}");
            }

            for (int i = 0; i < Count + Printed; i++)
            {
                Depot.Print.Add();
            }

            for (int i = 0; i < Printed; i++)
            {
                Depot.Print.Waiting.Dequeue()();
            }
        }).Join();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        return new JsonObject
        {
            ["runningJobs"] = Namespace + "Job.Running",
            ["commands"] = Namespace + "Command.Table",
            ["waitingLabels"] = Namespace + "Print.Waiting",
            ["stopping"] = Namespace + "App.Stopping",
            ["asyncMethods"] = new JsonArray(Namespace + "UntilStopped.WithDelay", Namespace + "UntilStopped.WithSemaphore", Namespace + "UntilStopped.WithSource", Namespace + "UntilStopped.WithObject"),
            ["countOfEach"] = Count,
            ["jobTypes"] = new JsonArray([.. JobTypes.Select(static t => JsonValue.Create(t.FullName))]),
            ["commandType"] = typeof(Depot.Command).FullName,
            ["labelType"] = typeof(Depot.Print).FullName,
        };
    }
}
