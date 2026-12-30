// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Vehicles;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Async calls that wait for tasks nothing can complete, one method of each shape that compiles differently, next to
/// calls of the same shapes that wait for a reason.
/// </summary>
internal sealed class AsyncMethodShapesScenario : Scenario
{
    private const string Types = "DumpMiner.Corpus.Scenarios.Vehicles.";

    public override string Name => "async-method-shapes";

    public override string Title => "Async methods of every shape wait forever for tasks nothing can complete";

    public override string Description =>
        "18 calls of ReadingTable<TKey, TValue>.ReadAsync<TResult>, a generic async method of a generic type, wait for " +
        "readings the table forgot; 11 calls of Odometer.ReadKilometresAsync, which returns a ValueTask, wait for a reading " +
        "that was dropped, each awaited by TripReport.BuildAsync; 9 calls of GeoFence.WaitForEntryAsync, an async method " +
        "of a struct, wait for an event nothing reports; 8 calls of Uplink.SendWithRetryAsync wait in a catch block, at " +
        "their second await, for a back-off nothing ends; 7 calls of VehicleCommands.UnlockAsync wait for a task that a " +
        "method that is not async made; 6 calls of FirmwareStore.DownloadAsync wait for the gate that a failed download " +
        "kept; and 12 calls of FleetStart.StatusAsync, whose result is a struct with a reference in it, wait for the " +
        "completion source of a static field. 5 calls of LiveTelemetry.FollowTripAsync wait an hour, and 14 calls of " +
        "LiveTelemetry.ReadFuelAsync wait for readings that a static table still expects: these can end, so a finding that " +
        "names them is a false positive. An async lambda and an async local function wait for tasks nothing can complete, " +
        "4 calls each.";

    public override bool HasAsyncMethods => true;

    public override string Problem => "async-hang";

    // One finding per method that awaits, naming the field that holds what it awaits when the facts give one.
    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        .. facts.Select(static fact => fact.Key)
            .Where(static key => key.EndsWith("Method", StringComparison.Ordinal))
            .Select(key => key[..^"Method".Length])
            .Select(group => new ExpectedFinding(
                Problem,
                [
                    Subject.Method(facts[$"{group}Method"]!.GetValue<string>()),
                    .. facts[$"{group}Field"] is { } field ? [Subject.Field(field.GetValue<string>())] : (Subject[])[],
                ])),
    ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        // On threads that end, so no stack in the dump keeps the address of a waiting call or of what it waits for.
        ScenarioContext.StartThread("Withdrawn firmware", () => FirmwareStore.Instance.DownloadAsync("4.1", CancellationToken.None).GetAwaiter().GetResult()).Join();
        ScenarioContext.StartThread("Requests", () =>
        {
            var readings = new ReadingTable<int, double>();
            Repeat(18, i => Callbacks.InFlight.Add(readings.ReadAsync(i, static celsius => celsius.ToString(System.Globalization.CultureInfo.InvariantCulture))));
            readings.Forget();

            Repeat(11, i =>
            {
                var odometer = new Odometer();
                TripReport.InFlight.Add(TripReport.BuildAsync(odometer, i));
                odometer.Disconnect();
            });
            Repeat(9, i => GeoFence.InFlight.Add(new GeoFence($"depot-{i}", new TaskCompletionSource<string>().Task).WaitForEntryAsync()));
            Repeat(8, i => Uplink.InFlight.Add(Uplink.SendWithRetryAsync($"message-{i}", new TaskCompletionSource().Task)));
            Repeat(7, i => VehicleCommands.InFlight.Add(VehicleCommands.UnlockAsync(i)));
            Repeat(6, i => FirmwareStore.InFlight.Add(FirmwareStore.Instance.DownloadAsync("4.2", CancellationToken.None)));
            Repeat(12, i => FleetStart.InFlight.Add(FleetStart.StatusAsync(i, DateTimeOffset.UnixEpoch)));
            Repeat(4, i => Callbacks.InFlight.Add(Callbacks.StartLambda(new TaskCompletionSource<int>().Task)));
            Repeat(4, i => Callbacks.InFlight.Add(Callbacks.StartLocalFunction(new TaskCompletionSource<int>().Task)));

            Repeat(5, _ => LiveTelemetry.InFlight.Add(LiveTelemetry.FollowTripAsync(TimeSpan.FromHours(1))));
            Repeat(14, i => LiveTelemetry.InFlight.Add(LiveTelemetry.ReadFuelAsync($"vehicle-{i}")));
        }).Join();

        // The failed transmissions resume on the thread pool, and each send then waits in its catch block.
        ScenarioContext.WaitUntil(static () => Uplink.BackingOff == 8, "every transmission has failed");
        ScenarioContext.WaitUntilPoolIsIdle("every send backs off");
        GC.Collect();

        return new JsonObject
        {
            ["readingMethod"] = Types + "ReadingTable.ReadAsync",
            ["readingCalls"] = 18,
            ["readingWaits"] = "completion-source",
            ["odometerMethod"] = Types + "Odometer.ReadKilometresAsync",
            ["odometerCalls"] = 11,
            ["odometerWaits"] = "completion-source",
            ["fenceMethod"] = Types + "GeoFence.WaitForEntryAsync",
            ["fenceCalls"] = 9,
            ["fenceWaits"] = "completion-source",
            ["uplinkMethod"] = Types + "Uplink.SendWithRetryAsync",
            ["uplinkCalls"] = 8,
            ["uplinkWaits"] = "completion-source",
            ["unlockMethod"] = Types + "VehicleCommands.UnlockAsync",
            ["unlockCalls"] = 7,
            ["unlockWaits"] = "completion-source",
            ["firmwareMethod"] = Types + "FirmwareStore.DownloadAsync",
            ["firmwareCalls"] = 6,
            ["firmwareWaits"] = "unheld-lock",
            ["firmwareField"] = Types + "FirmwareStore._gate",
            ["statusMethod"] = Types + "FleetStart.StatusAsync",
            ["statusCalls"] = 12,
            ["statusCallsPerHolder"] = 12,
            ["statusWaits"] = "static-completion-source",
            ["statusField"] = Types + "FleetStart.Ready",
            ["lambdaMethod"] = Callbacks.LambdaName,
            ["lambdaCalls"] = 4,
            ["lambdaWaits"] = "completion-source",
            ["localFunctionMethod"] = Callbacks.LocalFunctionName,
            ["localFunctionCalls"] = 4,
            ["localFunctionWaits"] = "completion-source",
            ["canEnd"] = new JsonObject
            {
                [Types + "ReadingTable.ReadAsync"] = 14,
                [Types + "LiveTelemetry.ReadFuelAsync"] = 14,
                [Types + "LiveTelemetry.FollowTripAsync"] = 5,
            },
            ["inFlight"] = new JsonObject
            {
                [Types + "TripReport.InFlight"] = 11,
                [Types + "GeoFence.InFlight"] = 9,
                [Types + "Uplink.InFlight"] = 8,
                [Types + "VehicleCommands.InFlight"] = 7,
                [Types + "FirmwareStore.InFlight"] = 6,
                [Types + "FleetStart.InFlight"] = 12,
                [Types + "LiveTelemetry.InFlight"] = 19,
                [$"{typeof(Callbacks).FullName}.InFlight"] = 26,
            },
            ["gates"] = new JsonObject { [Types + "FirmwareStore._gate"] = 6 },
        };
    }

    private static void Repeat(int count, Action<int> start)
    {
        for (int i = 0; i < count; i++)
        {
            start(i);
        }
    }

    /// <summary>
    /// An async lambda and an async local function, which the compiler names. A stack names the method itself, without the
    /// state machine: the compiler puts the lambda in a type of its own and the local function next to its method.
    /// </summary>
    private static class Callbacks
    {
        public static readonly List<Task> InFlight = [];

        public static string LambdaName { get; private set; } = "";

        public static string LocalFunctionName { get; private set; } = "";

        public static Task<int> StartLambda(Task<int> speed)
        {
            Func<Task<int>, Task<int>> follow = static async source => await source.ConfigureAwait(false) + 1;
            LambdaName = NameOf(follow);
            return follow(speed);
        }

        public static Task<int> StartLocalFunction(Task<int> speed)
        {
            Func<Task<int>, Task<int>> follow = FollowAsync;
            LocalFunctionName = NameOf(follow);
            return follow(speed);

            static async Task<int> FollowAsync(Task<int> source) => await source.ConfigureAwait(false) + 2;
        }

        private static string NameOf(Delegate method) => $"{method.Method.DeclaringType!.FullName}.{method.Method.Name}";
    }
}
