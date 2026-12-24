// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.LoanOffers;

/// <summary>A record with a number that may be missing, which code makes, copies and compares.</summary>
public sealed class LoanOffersProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.LoanOffers";

    private Offer _offer;

    public override string Name => "loan-offers";

    public override string Title => "A bank named no rate in its offer, and the interest is computed with it.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.InvalidOperation, At + ".Interest.PerYear", MissingValue.Null,
        ValueSource.Field(At + ".Offer.Rate").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Interest.PerMonth", static () => Interest.PerMonth(Desk.Ask("a"))),
        new(At + ".Interest.OrZero", static () => Interest.OrZero(Desk.Ask("a"))),
        new(At + ".Interest.IfNamed", static () => Interest.IfNamed(Desk.Ask("a"))),
        new(At + ".Interest.Lowest", static () => Interest.Lowest([Desk.Ask("a"), Desk.Ask("b")])),
        new(At + ".Interest.Cast", static () => Interest.Cast(Desk.Ask("a"))),
        new(At + ".Desk.Match", static () => Desk.Match("a", Desk.Ask("b"))),
        new(At + ".Offer..ctor", static () => _ = Desk.Renew(Desk.Ask("a"), 4)),
        new(At + ".Offer.Equals", static () => _ = Desk.Ask("a").Equals(Desk.Ask("a"))),
        new(At + ".Offer.GetHashCode", static () => _ = Desk.Ask("a").GetHashCode()),
        new(At + ".Offer.PrintMembers", static () => _ = Desk.Ask("a").ToString()),
        new(At + ".Offer.Deconstruct", static () => _ = Desk.Ask("a") is var (_, rate, _) && rate is null),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Offer..ctor", static () => Desk.Quote("a", 3).Rate),
        new(At + ".Desk.Withdraw", static () => Desk.Withdraw(Desk.Quote("a", 3)).Rate),
        new(At + ".Desk.Renew", static () => Desk.Renew(Desk.Ask("a"), 4).Rate),
    ];

    public override IReadOnlyList<MemberChange> Makes =>
    [
        new(At + ".Desk.Ask", static () => Desk.Ask("a").Rate),
        new(At + ".Desk.Quote", static () => Desk.Quote("a", 3).Rate),
        new(At + ".Desk.Match", static () => Desk.Match("a", Desk.Quote("b", 3)).Rate),
        new(At + ".Desk.CostOfNew", static () => Cost(static () => Desk.CostOfNew("a"))),
        new(At + ".Desk.AskAll", static () => Desk.AskAll(["a"])[0].Rate),
        new(At + ".Offer.<Clone>$", static () => (Desk.Quote("a", 3) with { Years = 1 }).Rate),
    ];

    public override void Arrange() => _offer = Desk.Ask("north");

    public override void Repair() => _offer = Desk.Renew(_offer, 5);

    public override bool RepairWritesTheValue => false;

    public override void Run() => Interest.PerYear(_offer, 1_000);

    private static object Cost(Func<decimal> cost)
    {
        try
        {
            return cost();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}

public sealed record Offer(string Bank, decimal? Rate, int Years = 10);

public static class Desk
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Offer Ask(string bank) => new(bank, null);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Offer Quote(string bank, decimal rate) => new(bank, rate, Years: 5);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Offer Match(string bank, Offer other) => new(bank, other.Rate.Value - 0.1m);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal CostOfNew(string bank)
    {
        var offer = new Offer(bank, null, 20);
        return Interest.PerYear(offer, 100) * offer.Years;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static List<Offer> AskAll(string[] banks)
    {
        List<Offer> offers = [];
        foreach (string bank in banks)
        {
            offers.Add(new Offer(bank, null));
        }

        return offers;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Offer Withdraw(Offer offer) => offer with { Rate = null };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Offer Renew(Offer offer, decimal rate) => offer with { Rate = rate, Years = offer.Years + 1 };
}

public static class Interest
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal PerYear(Offer offer, decimal loan) => loan * offer.Rate.Value / 100;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal PerMonth(Offer offer) => offer.Rate.Value / 12;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal OrZero(Offer offer) => offer.Rate ?? 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal IfNamed(Offer offer) => offer.Rate is { } rate ? rate : -1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal Lowest(Offer[] offers) => offers.Min(static o => o.Rate.Value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Cast(Offer offer) => (int)(decimal)offer.Rate;
}
