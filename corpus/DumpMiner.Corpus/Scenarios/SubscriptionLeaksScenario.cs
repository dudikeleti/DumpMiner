// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Finished jobs that only a subscription keeps alive, and none of them to an event.</summary>
internal sealed class SubscriptionLeaksScenario : Scenario
{
    /// <summary>Callbacks registered with a token that lives as long as the program.</summary>
    public static readonly SubscriptionLeaksScenario Callbacks = new(
        "token-callback-leak",
        "Memory leaks through callbacks registered with a cancellation token",
        "A depot never ends the registrations of the jobs it finishes: 800 of each of four types are leaked, and 200 of each " +
        "run, in Job.Running. A ScanJob registers a method with the token of App.Stopping, a SortJob a static lambda with " +
        "itself as the state, and a LoadJob a lambda that captures a variable. A CallJob links a source of its own to the " +
        "token and never disposes it: the finished job is garbage, the source is not.",
        (typeof(Depot.ScanJob).FullName!, static _ => new Depot.ScanJob(), Stopping, Depot.Job.LabelSize),
        (typeof(Depot.SortJob).FullName!, static _ => new Depot.SortJob(), Stopping, Depot.Job.LabelSize),
        (typeof(Depot.LoadJob).FullName!, static parcel => new Depot.LoadJob(parcel), Stopping, Depot.Job.LabelSize),
        ("System.Threading.CancellationTokenSource+Linked1CancellationTokenSource", static _ => new Depot.CallJob(), Stopping, 0));

    /// <summary>Observers, recipients and handlers in collections.</summary>
    public static readonly SubscriptionLeaksScenario Lists = new(
        "subscription-leaks",
        "Memory leaks through a subject, a messenger and an event aggregator",
        "A depot never ends the subscriptions of the jobs it finishes: 800 of each of three types are leaked, and 200 of each " +
        "run, in Job.Running. A TrackJob subscribes to the subject Tracking.Positions through two operators of Rx, a ScreenJob " +
        "is a recipient of the MVVM Toolkit's StrongReferenceMessenger, and a BillJob handles a message of the program's own " +
        "event aggregator, a dictionary of lists of delegates.",
        (typeof(Depot.TrackJob).FullName!, static parcel => new Depot.TrackJob(parcel), Namespace + "Tracking.Positions", Depot.Job.LabelSize),
        (typeof(Depot.ScreenJob).FullName!, static _ => new Depot.ScreenJob(), "CommunityToolkit.Mvvm.Messaging.StrongReferenceMessenger.Default", Depot.Job.LabelSize),
        (typeof(Depot.BillJob).FullName!, static _ => new Depot.BillJob(), Namespace + "Bus.Handlers", Depot.BillJob.LabelSize));

    /// <summary>What .NET and its libraries hold for the program: a wait, a metric and a listener; and an event of a generic class.</summary>
    public static readonly SubscriptionLeaksScenario Libraries = new(
        "library-subscription-leaks",
        "Memory leaks through a registered wait, a metric, a library's list and an event of a generic class",
        "A depot never ends the subscriptions of the jobs it finishes: 800 of each of four types are leaked, and 200 of each " +
        "run, in Job.Running. A DoorJob registers a method with the thread pool for an event that opens the gate, a WeighJob " +
        "makes an observable gauge of the meter Measures.Depot, a MapJob adds a handler to the static event of the generic " +
        "class Changes, and a ChargeJob listens for new settings with OptionsMonitor.OnChange, which keeps its method in an " +
        "object of its own.",
        (typeof(Depot.DoorJob).FullName!, static _ => new Depot.DoorJob(), null, Depot.Job.LabelSize),
        (typeof(Depot.WeighJob).FullName!, static parcel => new Depot.WeighJob(parcel), DepotMeter, Depot.Job.LabelSize),
        (typeof(Depot.MapJob).FullName!, static _ => new Depot.MapJob(), Namespace + "Changes<" + Namespace + "Position>.Saved", Depot.Job.LabelSize),
        (typeof(Depot.ChargeJob).FullName!, static _ => new Depot.ChargeJob(), Namespace + "Rates.Current", Depot.Job.LabelSize));

    private const int Finished = 800;
    private const int Running = 200;

    private const string Namespace = "DumpMiner.Corpus.Scenarios.Depot.";
    private const string Stopping = Namespace + "App.Stopping";
    private const string DepotMeter = Namespace + "Measures.Depot";

    // .NET keeps every meter in a list until it is disposed.
    private const string AllMeters = "System.Diagnostics.Metrics.Meter.s_allMeters";

    private readonly (string Type, Func<int, Depot.Job> Create, string? SubscribedTo, int Bytes)[] _leaks;

    private SubscriptionLeaksScenario(string name, string title, string description, params (string Type, Func<int, Depot.Job> Create, string? SubscribedTo, int Bytes)[] leaks)
    {
        Name = name;
        Title = title;
        Description = description;
        _leaks = leaks;
    }

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => "memory-leak";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        .. facts["subscriptions"]!.AsArray().Select(leak => new ExpectedFinding(
            Problem,
            [
                Subject.Type(leak!["type"]!.GetValue<string>()),
                .. leak["knownBy"] is { } type ? new[] { Subject.Type(type.GetValue<string>()) }
                    : leak["subscribedTo"] is { } field ? [Subject.Field(field.GetValue<string>())] : [],
            ])),
    ];

    // A heap dump that .NET 10 writes on Windows lacks a generic class that no object is of, and before .NET 9 the runtime keeps
    // the values of such a class where nothing leads back to it. So nothing names its static field: only the type of the
    // event's delegate is known.
    private static string? KnownBy(string? field) =>
        Environment.Version.Major < (OperatingSystem.IsWindows() ? 11 : 9) && field?.IndexOf('<', StringComparison.Ordinal) is > 0 and var arguments
            ? $"System.Action{field[arguments..field.LastIndexOf('.')]}"
            : null;

    public override JsonObject Arrange(ScenarioContext context)
    {
        // On a thread that ends, so the stack that built them, full of their addresses, is not in the dump.
        ScenarioContext.StartThread("Depot", () =>
        {
            foreach (var leak in _leaks)
            {
                for (int i = 0; i < Finished + Running; i++)
                {
                    Depot.Job job = leak.Create(i);
                    Depot.Job.Running.Add(job);
                    if (i % ((Finished + Running) / Running) != 0)
                    {
                        job.Finish();
                    }
                }
            }
        }).Join();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        return new JsonObject
        {
            ["runningJobs"] = Namespace + "Job.Running",
            ["leakedOfEach"] = Finished,
            ["inUseOfEach"] = Running,
            ["subscriptions"] = new JsonArray(
            [
                .. _leaks.Select(static leak => new JsonObject
                {
                    ["type"] = leak.Type,
                    ["subscribedTo"] = leak.SubscribedTo,
                    ["knownBy"] = KnownBy(leak.SubscribedTo),
                    ["alsoHeldBy"] = leak.SubscribedTo == DepotMeter ? AllMeters : null,
                    ["bytesOfEachAtLeast"] = leak.Bytes,
                }),
            ]),
        };
    }
}
