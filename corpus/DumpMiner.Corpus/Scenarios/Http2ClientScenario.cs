// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.ParcelTracking;
using Grpc.Net.Client;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>gRPC channels and HTTP/2 clients made for each use and dropped, and a trap of ones that are shared, kept, or still read.</summary>
internal sealed class Http2ClientScenario : Scenario
{
    private const int Tracked = 30;
    private const int Cleared = 25;
    private const int ClearedHeld = 3;
    private const int Labels = 25;
    private const int SharedAnswered = 40;
    private const int SharedHeld = 30;
    private const int Depots = 25;
    private const int Printers = 25;
    private const int Watched = 25;

    /// <summary>The calls that wait for their service, kept as a server keeps the requests it serves.</summary>
    private static readonly List<Task> InFlight = [];

    /// <summary>The event streams that the program reads.</summary>
    private static readonly List<Stream> Watching = [];

    private static readonly List<LabelPrinter> Kept = [];

    private readonly bool _shared;

    private Http2ClientScenario(string name, string title, string description, bool shared)
    {
        Name = name;
        Title = title;
        Description = description;
        _shared = shared;
    }

    public static Http2ClientScenario PerCall { get; } = new(
        "grpc-channel-per-call",
        "Each gRPC call makes a channel of its own and drops it",
        "TrackingDesk.WhereIsAsync makes a new GrpcChannel for each parcel and never disposes it: 30 calls completed, and " +
        "two full garbage collections ran since, but the HTTP/2 connection of each channel waits for data, and that read " +
        "keeps the connection, its pool and, through the stream and the callback that the channel connects with, the " +
        "channel. CustomsDesk.ClearAsync makes one for each parcel too, and disposes it: 25 calls completed after the " +
        "collections, and 3 wait for the service. LabelPrinter makes a new HttpClient over HTTP/2 for each of 25 labels, " +
        "whose handler connects through a method of the printer, so the handler's settings lead back to it. Each service " +
        "should have one channel or handler, shared.",
        shared: false);

    public static Http2ClientScenario InUse { get; } = new(
        "grpc-channels-in-use",
        "Trap: many gRPC channels and HTTP/2 clients to one service, shared, kept by the program, or still read",
        "70 calls share one GrpcChannel, and 30 of them wait. 25 depots keep a channel each to one service, and 25 label " +
        "printers a client each over HTTP/2, all idle and in use. 25 more printers were dropped, but the program still " +
        "reads the event stream that each opened, so their connections serve a request, which a shared handler would need " +
        "as well. An http-client-misuse finding is a false positive.",
        shared: true);

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override bool HasAsyncMethods => true;

    public override string Problem => _shared ? "none" : "http-client-misuse";

    public override IReadOnlyList<string> TrapFor => _shared ? ["http-client-misuse"] : [];

    // No garbage collection may free the dropped channels before the dump, other than the scenario's own.
    public override IReadOnlyDictionary<string, string> ProcessEnvironment { get; } = new Dictionary<string, string>
    {
        ["DOTNET_GCgen0size"] = "0x10000000",
    };

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        .. (facts["droppedClients"]?.AsArray() ?? []).Select(origin => new ExpectedFinding(Problem, [Subject.Type(origin!["type"]!.GetValue<string>())])),
    ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        // Loopback requests must not go to a proxy that the machine's environment names.
        HttpClient.DefaultProxy = new System.Net.WebProxy();
        return _shared ? ArrangeInUse() : ArrangePerCall();
    }

    private static JsonObject ArrangePerCall()
    {
        TrackingServer tracking = TrackingServer.Start();
        TrackingServer customs = TrackingServer.Start();
        TrackingServer labels = TrackingServer.Start();
        Task.WaitAll([.. Enumerable.Range(0, Tracked).Select(i => new TrackingDesk(tracking.Address).WhereIsAsync(Parcel(i)))]);
        ScenarioContext.WaitUntilPoolIsQuiet();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        int collections = GC.CollectionCount(0);
        var desk = new CustomsDesk(customs.Address);
        Task.WaitAll(
        [
            .. Enumerable.Range(0, Cleared).Select(i => desk.ClearAsync(Parcel(i))),
            .. Enumerable.Range(0, Labels).Select(i => new LabelPrinter(labels.Address).PrintAsync(Parcel(i))),
        ]);
        InFlight.AddRange(Enumerable.Range(0, ClearedHeld).Select(_ => desk.ClearAsync(TrackingServer.Held)));
        ScenarioContext.WaitUntil(() => customs.HeldRequests == ClearedHeld, "every held call reached the service");
        ScenarioContext.WaitUntilPoolIsQuiet();
        if (GC.CollectionCount(0) != collections)
        {
            throw new InvalidOperationException("A garbage collection that the scenario did not start freed the dropped channels.");
        }

        return new JsonObject
        {
            ["droppedClients"] = new JsonArray(
                Dropped(tracking, typeof(GrpcChannel), Tracked, inUse: 0, method: null),
                Dropped(customs, typeof(GrpcChannel), Cleared, ClearedHeld, $"{typeof(CustomsDesk).FullName}.{nameof(CustomsDesk.ClearAsync)}"),
                Dropped(labels, typeof(HttpClient), Labels, inUse: 0, method: null)),

            // The calls that wait: those of the program, and not those of the gRPC library that they wait through.
            ["waitingCalls"] = new JsonArray(
                Waiting($"{typeof(CustomsDesk).FullName}.{nameof(CustomsDesk.ClearAsync)}", ClearedHeld),
                Waiting($"{typeof(TrackingServer).FullName}.FindAsync", ClearedHeld)),
        };
    }

    private static JsonObject ArrangeInUse()
    {
        TrackingServer shared = TrackingServer.Start();
        TrackingServer depots = TrackingServer.Start();
        TrackingServer labels = TrackingServer.Start();
        TrackingServer events = TrackingServer.Start();
        var client = new ParcelsClient(GrpcChannel.ForAddress(shared.Address));
        ParcelDepot.All.AddRange(Enumerable.Range(0, Depots).Select(i => new ParcelDepot(string.Create(CultureInfo.InvariantCulture, $"depot {i}"), depots.Address)));
        Kept.AddRange(Enumerable.Range(0, Printers).Select(_ => new LabelPrinter(labels.Address)));
        Task.WaitAll(
        [
            .. Enumerable.Range(0, SharedAnswered).Select(i => client.FindAsync(Parcel(i)).ResponseAsync),
            .. ParcelDepot.All.Select(static depot => depot.FindAsync(depot.Name)),
            .. Kept.Select(static printer => printer.PrintAsync("P-1")),
        ]);
        InFlight.AddRange(Enumerable.Range(0, SharedHeld).Select(_ => client.FindAsync(TrackingServer.Held).ResponseAsync));
        Watching.AddRange(Task.WhenAll(Enumerable.Range(0, Watched).Select(i => new LabelPrinter(events.Address).WatchAsync(Parcel(i)))).GetAwaiter().GetResult());
        ScenarioContext.WaitUntil(() => shared.HeldRequests == SharedHeld && events.HeldRequests == Watched, "every held call and event stream reached its service");
        ScenarioContext.WaitUntilPoolIsQuiet();
        GC.Collect();
        return new JsonObject
        {
            ["sharedOrigin"] = shared.Origin,
            ["sharedCalls"] = SharedAnswered + SharedHeld,
            ["depotsOrigin"] = depots.Origin,
            ["depots"] = Depots,
            ["labelsOrigin"] = labels.Origin,
            ["printers"] = Printers,
            ["eventsOrigin"] = events.Origin,
            ["watched"] = Watched,
            ["waitingCalls"] = new JsonArray(
                Waiting($"{typeof(TrackingServer).FullName}.FindAsync", SharedHeld),
                Waiting($"{typeof(TrackingServer).FullName}.WatchAsync", Watched)),
        };
    }

    private static JsonObject Waiting(string method, int calls) => AsyncLockScenario.WaitingCalls(method, calls, "the task of a TaskCompletionSource");

    private static JsonObject Dropped(TrackingServer server, Type type, int count, int inUse, string? method) => new()
    {
        ["origin"] = server.Origin,
        ["type"] = type.FullName,
        ["count"] = count,
        ["inUse"] = inUse,
        ["method"] = method,
    };

    private static string Parcel(int i) => string.Create(CultureInfo.InvariantCulture, $"P-{i:D4}");
}
