// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Net.Http;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Integrations;
using DumpMiner.Corpus.Scenarios.Notices;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>HttpClients that something still holds and that served one request each, and a trap whose clients are used again.</summary>
internal sealed class HttpClientsUsedOnceScenario : Scenario
{
    private const int Clients = 60;
    private const string Namespace = "DumpMiner.Corpus.Scenarios.Notices.";

    // How long the clients stay idle, and how long the trap's are in use: a connection counts as used once when it has
    // been idle for more than a second and for more than twice the time it was used.
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan InUse = TimeSpan.FromSeconds(4);

    public static readonly HttpClientsUsedOnceScenario Once = new(
        "http-clients-used-once",
        "An HttpClient for each notice, all of them still in use",
        "A shop sends each of 60 notices to its customers with an HttpClient of the notice's own, and keeps the notices in " +
        "Notice.Sent. So all 60 clients are in use, none was disposed or dropped, and each has a connection to the same " +
        "address that served one request; 59 of them have been idle since, while the last one was sent.",
        trap: false);

    public static readonly HttpClientsUsedOnceScenario Again = new(
        "http-clients-used-again",
        "An HttpClient for each of 60 shops, each used again and again (trap)",
        "A head office simulates 60 shops, each with an HttpClient of its own in ShopLine.Open, which asks for new prices " +
        "over the same connection every few seconds. An http-client-misuse finding is a false positive.",
        trap: true);

    private readonly bool _trap;

    private HttpClientsUsedOnceScenario(string name, string title, string description, bool trap)
    {
        Name = name;
        Title = title;
        Description = description;
        _trap = trap;
    }

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => _trap ? "none" : "http-client-misuse";

    public override IReadOnlyList<string> TrapFor => _trap ? ["http-client-misuse"] : [];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        _trap ? [] : [new(Problem, [Subject.Type(typeof(HttpClient).FullName!), Subject.Field(Namespace + "Notice._http")])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var server = LoopbackHttpServer.Start();
        if (_trap)
        {
            ShopLine.Open.AddRange(Enumerable.Range(1, Clients).Select(static shop => new ShopLine(shop)));
            Task.WaitAll([.. ShopLine.Open.Select(line => line.AskAsync(server.Address))]);
            Thread.Sleep(InUse);
            Task.WaitAll([.. ShopLine.Open.Select(line => line.AskAsync(server.Address))]);
        }
        else
        {
            Task.WaitAll([.. Enumerable.Range(1, Clients - 1).Select(customer => new Notice(customer).SendAsync(server.Address))]);
        }

        // One more request is what shows that the others are long over: a dump doesn't say when it was written.
        Thread.Sleep(Idle);
        (_trap ? ShopLine.Open[0].AskAsync(server.Address) : new Notice(Clients).SendAsync(server.Address)).Wait();
        GC.Collect();
        return new JsonObject
        {
            ["origin"] = server.Origin,
            ["clients"] = Clients,
            ["connections"] = server.Connections,
            ["keptIn"] = Namespace + (_trap ? "ShopLine.Open" : "Notice.Sent"),
        };
    }
}
