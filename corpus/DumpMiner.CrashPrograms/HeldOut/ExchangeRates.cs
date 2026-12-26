// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Exchange;

/// <summary>The missing value is a zero, and the objects that have it share the flags of an enum.</summary>
public sealed class ExchangeRatesProgram : ComparedProgram
{
    private readonly List<Quote> _quotes = [];

    public override string Name => "exchange-rates";

    public override string Title => "Quotes that are both delayed and suspended have a rate of zero, and an amount is divided by one.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.DivideByZero, "DumpMiner.CrashPrograms.Exchange.Converter.Convert", MissingValue.Zero,
        ValueSource.Field("DumpMiner.CrashPrograms.Exchange.Quote.Rate").AsKey());

    public override IReadOnlyList<object> Objects => _quotes;

    public override IReadOnlyList<Trait> Traits => [Trait.Value("State")];

    public override void Arrange()
    {
        for (int i = 0; i < 900; i++)
        {
            bool suspended = i % 64 == 5;
            _quotes.Add(new Quote
            {
                Pair = $"C{i % 300}/EUR",
                State = suspended ? QuoteStates.Delayed | QuoteStates.Suspended : i % 7 == 0 ? QuoteStates.Delayed : QuoteStates.Live,
                Rate = suspended ? 0 : 1_000 + (i * 17 % 5_003),
                Sequence = i,
            });
        }
    }

    public override void Repair() => _quotes[133].Rate = 1_000;

    public override void Run() => Converter.Convert(_quotes[133], 500_000);
}

[Flags]
public enum QuoteStates
{
    None = 0,
    Live = 1,
    Delayed = 2,
    Suspended = 4,
}

public sealed class Quote
{
    public string Pair { get; init; }

    public QuoteStates State { get; init; }

    public long Rate { get; set; }

    public long Sequence { get; init; }
}

public static class Converter
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long Convert(Quote quote, long amount) => amount * 1_000 / quote.Rate;
}
