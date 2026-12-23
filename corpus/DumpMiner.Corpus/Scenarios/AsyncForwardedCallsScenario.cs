// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Parcels;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Async calls that wait for tasks which methods that are not async handed them. .NET 11's runtime async puts a wrapper it
/// makes between an async method and one that is not, on a thread's stack and in a call that waits.
/// </summary>
internal sealed class AsyncForwardedCallsScenario : Scenario
{
    private const string Types = "DumpMiner.Corpus.Scenarios.Parcels.";

    private static readonly List<Task> InFlight = [];

    public override string Name => "async-forwarded-calls";

    public override string Title => "Async calls wait forever for tasks that methods which are not async returned";

    public override string Description =>
        "Four async methods of ParcelDesk each await a method that is not async and returns the task of a reply whose " +
        "TaskCompletionSource was dropped: 8 calls of TrackAsync await CarrierClient.LocateAsync, 6 of IsHeavyAsync await " +
        "CarrierClient.WeighAsync, which returns a ValueTask, 5 of OwnerAsync await Registry<string>.FindAsync, and 4 of " +
        "BillAsync await CarrierClient.PriceAsync, which returns WeighAsync's reply through AsTask. The methods that wait " +
        "are ParcelDesk's: the methods they call have returned. 3 calls of ParcelDesk.CoverAsync await " +
        "CarrierClient.InsureAsync, which returns the task of its own async method SignAsync, and that is the one that " +
        "waits for such a reply. 7 calls of ParcelDesk.HandOverAsync wait for replies that CarrierClient still expects, " +
        "so a finding that names them is a false positive. A thread sleeps for an hour in NightSort.ScanAsync, which " +
        "SortAsync awaits through CountAsync, which is not async.";

    public override bool HasAsyncMethods => true;

    public override string Problem => "async-hang";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        .. facts.Where(static fact => fact.Key.EndsWith("Method", StringComparison.Ordinal))
            .Select(fact => new ExpectedFinding(Problem, [Subject.Method(fact.Value!.GetValue<string>())])),
    ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        // On a thread that ends, so no stack in the dump keeps the address of a waiting call or of what it waits for.
        ScenarioContext.StartThread("Counter", () =>
        {
            var desk = new ParcelDesk(new CarrierClient());
            Start(8, desk.TrackAsync);
            Start(6, desk.IsHeavyAsync);
            Start(5, desk.OwnerAsync);
            Start(4, desk.BillAsync);
            Start(3, desk.CoverAsync);
            Start(7, desk.HandOverAsync);
        }).Join();

        Thread sorter = ScenarioContext.StartThread("Night sort", static () => new NightSort(100).SortAsync(3).GetAwaiter().GetResult());
        NightSort.Scanning.Wait();
        ScenarioContext.WaitUntil(() => (sorter.ThreadState & ThreadState.WaitSleepJoin) != 0, "the sorter sleeps");
        GC.Collect();

        return new JsonObject
        {
            ["trackMethod"] = Types + "ParcelDesk.TrackAsync",
            ["trackCalls"] = 8,
            ["trackWaits"] = "completion-source",
            ["weighMethod"] = Types + "ParcelDesk.IsHeavyAsync",
            ["weighCalls"] = 6,
            ["weighWaits"] = "completion-source",
            ["ownerMethod"] = Types + "ParcelDesk.OwnerAsync",
            ["ownerCalls"] = 5,
            ["ownerWaits"] = "completion-source",
            ["billMethod"] = Types + "ParcelDesk.BillAsync",
            ["billCalls"] = 4,
            ["billWaits"] = "completion-source",
            ["signMethod"] = Types + "CarrierClient.SignAsync",
            ["signCalls"] = 3,
            ["signWaits"] = "completion-source",
            ["canEnd"] = new JsonObject { [Types + "ParcelDesk.HandOverAsync"] = 7 },
            ["inFlight"] = new JsonObject { [$"{GetType().FullName}.{nameof(InFlight)}"] = InFlight.Count },
            ["gates"] = new JsonObject(),
            ["sleepingThread"] = sorter.ManagedThreadId,
        };
    }

    private static void Start(int calls, Func<int, Task> start)
    {
        for (int i = 0; i < calls; i++)
        {
            InFlight.Add(start(i));
        }
    }
}
