// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Prices;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>A trap: collections that nothing is removed from, as the program puts new ones in their place instead.</summary>
internal sealed class ReplacedTablesScenario : Scenario
{
    private const int Products = 3_000;
    private const int Generation = 2_500;

    public override string Name => "replaced-tables";

    public override string Title => "Large tables that new ones replace (trap)";

    public override string Description =>
        "A shop's OfferBoard fills a new Dictionary of 3,000 offers of 8 KiB each at every refresh and puts it in the place " +
        "of the old one, and does the same with a List through Interlocked.Exchange. RecentOffers is a cache of two " +
        "generations of at most 2,500 offers: the full one becomes the old one, and the old one is dropped. Nothing is ever " +
        "removed from any of these four collections, but none of them only grows: a memory-growth finding is a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["memory-growth"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [.. facts["retainedBy"]!.AsArray().Select(static t => new ExpectedFinding("large-retention", [Subject.Field(t!.GetValue<string>())]))];

    public override JsonObject Arrange(ScenarioContext context)
    {
        // On a thread of its own, so that no stack is left that holds an offer.
        ScenarioContext.StartThread("Refresh", static () =>
        {
            RecentOffers recent = RecentOffers.Current = new RecentOffers(Generation);
            for (int refresh = 0; refresh < 3; refresh++)
            {
                OfferBoard.Current.Refresh(Products);
                OfferBoard.Current.RefreshNewest(Products);
            }

            for (int product = 0; product < 4 * Generation; product++)
            {
                recent.Get(product);
            }
        }).Join();
        GC.Collect();

        return new JsonObject
        {
            ["offerType"] = typeof(Offer).FullName,
            ["offers"] = OfferBoard.Current.Count,
            ["newest"] = OfferBoard.Current.Newest,
            ["young"] = RecentOffers.Current!.Young,
            ["old"] = RecentOffers.Current.Old,
            ["retainedBy"] = new JsonArray($"{typeof(OfferBoard).FullName}.{nameof(OfferBoard.Current)}", $"{typeof(RecentOffers).FullName}.{nameof(RecentOffers.Current)}"),
        };
    }
}
