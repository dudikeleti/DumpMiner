// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Clinic;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Async calls that wait through what the program and .NET put between a call and the task it waits for, for tasks that
/// nothing can complete, next to calls that wait the same way for a reason.
/// </summary>
internal sealed class AsyncComposedWaitsScenario : Scenario
{
    private const string Types = "DumpMiner.Corpus.Scenarios.Clinic.";

    private static readonly List<Task> InFlight = [];

    public override string Name => "async-composed-waits";

    public override string Title => "Async calls wait forever through combinators, interfaces, base methods and disposal";

    public override string Description =>
        "Each of these calls waits for a TaskCompletionSource that was dropped: 9 calls of WardRound.DisposeAsync, which " +
        "WardRound.VisitAsync awaits at the end of await using; 8 calls of SampleRack<TSample>.Tray.CollectAsync, a method " +
        "of a type nested in a generic type; 7 calls of Intake.AdmitAsync, awaited by the method that overrides it; 6 " +
        "calls of Pharmacy's explicit implementation of IPrescriptions<int>.FillAsync; and 3 calls of Archive.StoreAsync, " +
        "through ContinueWith. A call of Screening.InviteAllAsync waits for a Parallel.ForEachAsync whose 5 calls of " +
        "Screening.InviteAsync waited for sources that were dropped, so the garbage collector freed them. The rest can " +
        "end, so a finding that names them is a false positive: 7 calls of Tray.PeekAsync on trays that a static " +
        "list holds, 6 of Archive.RestoreAsync for records that a static table expects, 5 of Imaging.ScanAsync for a scan " +
        "that a thread delivers in an hour, 4 of Consult.OpinionWithinAsync, which waits an hour at most, 3 of " +
        "Screening.RemindAsync, which wait an hour, and 12 of Cabinet.DisposeAsync for a lock that Cabinet.RestockAsync " +
        "holds for an hour.";

    public override bool HasAsyncMethods => true;

    public override string Problem => "async-hang";

    // One finding per method that awaits what nothing completes; the methods that await its calls get none.
    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        .. facts.Where(static fact => fact.Key.EndsWith("Method", StringComparison.Ordinal))
            .Select(fact => new ExpectedFinding(Problem, [Subject.Method(fact.Value!.GetValue<string>())])),
    ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        // Delivers the scan in an hour: until then only this thread holds its source.
        var scan = new TaskCompletionSource<Task<int>>();
        ScenarioContext.StartThread("Scanner", () =>
        {
            var slices = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            scan.SetResult(slices.Task);
            Thread.Sleep(TimeSpan.FromHours(1));
            slices.SetResult(64);
        });

        // On a thread that ends, so no stack in the dump keeps the address of a waiting call or of what it waits for.
        ScenarioContext.StartThread("Reception", () =>
        {
            Start(9, static i => WardRound.VisitAsync(i));
            Start(8, static _ => new SampleRack<string>.Tray().CollectAsync());
            Start(7, static i => new SurgicalIntake().AdmitAsync($"patient-{i}"));
            Start(6, static i => ((IPrescriptions<int>)new Pharmacy()).FillAsync(i));
            Start(1, static _ => Screening.InviteAllAsync(5));
            Start(3, static i => Archive.StoreAsync($"record-{i}"));

            Start(7, static _ =>
            {
                var tray = new SampleRack<string>.Tray();
                SampleRack<string>.Open.Add(tray);
                return tray.PeekAsync();
            });
            Start(6, static i => Archive.RestoreAsync($"record-{i}"));
            Start(5, _ => Imaging.ScanAsync(scan.Task.Result));
            Start(4, static _ => Consult.OpinionWithinAsync(TimeSpan.FromHours(1)));
            Start(1, static _ => Screening.RemindAllAsync(3));
            Start(1, static _ => Cabinet.Instance.RestockAsync(TimeSpan.FromHours(1)));
            Start(12, static _ => Cabinet.Instance.DisposeAsync().AsTask());
        }).Join();

        ScenarioContext.WaitUntil(static () => Screening.Asked == 8, "every screening is asked for");
        ScenarioContext.WaitUntilPoolIsIdle("every call on the thread pool waits");
        GC.Collect();

        string fill = typeof(Pharmacy).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic).Single(static m => m.Name.EndsWith(".FillAsync", StringComparison.Ordinal)).Name;
        return new JsonObject
        {
            ["disposeMethod"] = Types + "WardRound.DisposeAsync",
            ["disposeCalls"] = 9,
            ["disposeWaits"] = "completion-source",
            ["collectMethod"] = Types + "SampleRack+Tray.CollectAsync",
            ["collectCalls"] = 8,
            ["collectWaits"] = "completion-source",
            ["admitMethod"] = Types + "Intake.AdmitAsync",
            ["admitCalls"] = 7,
            ["admitWaits"] = "completion-source",
            ["fillMethod"] = $"{Types}Pharmacy.{fill}",
            ["fillCalls"] = 6,
            ["fillWaits"] = "completion-source",
            ["storeMethod"] = Types + "Archive.StoreAsync",
            ["storeCalls"] = 3,
            ["storeWaits"] = "completion-source",
            ["inviteMethod"] = Types + "Screening.InviteAllAsync",
            ["inviteCalls"] = 1,
            ["inviteWaits"] = "completion-source",
            ["canEnd"] = new JsonObject
            {
                [Types + "SampleRack+Tray.PeekAsync"] = 7,
                [Types + "Archive.RestoreAsync"] = 6,
                [Types + "Imaging.ScanAsync"] = 5,
                [Types + "Consult.OpinionWithinAsync"] = 4,
                [Types + "Screening.RemindAsync"] = 3,
                [Types + "Screening.RemindAllAsync"] = 1,
                [Types + "Cabinet.RestockAsync"] = 1,
                [Types + "Cabinet.DisposeAsync"] = 12,
            },
            ["inFlight"] = new JsonObject { [$"{GetType().FullName}.{nameof(InFlight)}"] = InFlight.Count },
            ["gates"] = new JsonObject { [Types + "Cabinet._key"] = 12 },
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
