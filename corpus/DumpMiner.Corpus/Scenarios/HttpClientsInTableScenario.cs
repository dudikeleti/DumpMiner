// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Integrations;
using DumpMiner.Corpus.Scenarios.Partners;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>HttpClients in a table from which no request ever gets one back, and a trap whose keys match.</summary>
internal sealed class HttpClientsInTableScenario : Scenario
{
    private const int Requests = 30;
    private const int NamedPartners = 60;
    private const int Partners = 3;
    private const string Field = "DumpMiner.Corpus.Scenarios.Partners.PartnerClients.";

    public static readonly HttpClientsInTableScenario Lost = new(
        "http-clients-lost-keys",
        "A table of HttpClients whose keys never match",
        "A shop keeps an HttpClient for each partner in PartnerClients.ByPartner. The key, a Partner, is a class without " +
        "Equals and is made for each request, so 30 requests to three partners at one address made 30 clients, each with " +
        "a handler and connections of its own that no later request uses.",
        trap: false);

    public static readonly HttpClientsInTableScenario Matching = new(
        "http-clients-by-name",
        "A table with one HttpClient for each of 60 partners (trap)",
        "The shop keeps an HttpClient for each partner's name in PartnerClients.ByName: 60 partners at one address sent " +
        "two requests each, with 60 clients. An http-client-misuse finding is a false positive.",
        trap: true);

    private readonly bool _trap;

    private HttpClientsInTableScenario(string name, string title, string description, bool trap)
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
        _trap ? [] : [new(Problem, [Subject.Field(Field + nameof(PartnerClients.ByPartner)), Subject.Type(typeof(Partner).FullName!)])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var server = LoopbackHttpServer.Start();
        for (int round = 0; _trap && round < 2; round++)
        {
            Task.WaitAll([.. Enumerable.Range(0, NamedPartners).Select(i => PartnerClients.GetInvoicesAsync(Name(i), server.Address))]);
        }

        Task.WaitAll([.. Enumerable.Range(0, _trap ? 0 : Requests).Select(i => PartnerClients.GetOrdersAsync(Name(i % Partners), server.Address))]);
        GC.Collect();
        return new JsonObject
        {
            ["origin"] = server.Origin,
            ["table"] = Field + (_trap ? nameof(PartnerClients.ByName) : nameof(PartnerClients.ByPartner)),
            ["clients"] = _trap ? PartnerClients.ByName.Count : PartnerClients.ByPartner.Count,
            ["partners"] = _trap ? NamedPartners : Partners,
        };

        static string Name(int number) => string.Create(CultureInfo.InvariantCulture, $"partner {number}");
    }
}
