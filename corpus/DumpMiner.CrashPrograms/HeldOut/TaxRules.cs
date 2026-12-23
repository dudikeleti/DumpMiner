// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.TaxRules;

/// <summary>A method that returns null for what it does not know, called through an interface.</summary>
public sealed class TaxRulesProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.TaxRules";

    private readonly TaxBook _book = new();
    private string _country;

    public override string Name => "tax-rules";

    public override string Title => "There is no tax rule for a country, and the invoice reads the rate of the rule it was given.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Invoices.Tax", MissingValue.Null,
        ValueSource.Return(At + ".TaxBook.RuleFor").AsKey().Or(ValueSource.Return(At + ".ITaxBook.RuleFor")));

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Invoices.Gross", static () => Invoices.Gross(new TaxBook(), "XX", 100)),
        new(At + ".Invoices.Describe", static () => Invoices.Describe(new TaxBook(), "XX")),
        new(At + ".Invoices.RateOrZero", static () => Invoices.RateOrZero(new TaxBook(), "XX")),
        new(At + ".Invoices.Compare", static () => Invoices.Compare(new TaxBook(), "NL", "XX")),
        new(At + ".Invoices.Known", static () => Invoices.Known(new TaxBook(), ["NL", "XX"])),
        new(At + ".Invoices.Fallback", static () => Invoices.Fallback(new TaxBook(), "XX")),
        new(At + ".Invoices.Strict", static () => Try(static () => Invoices.Strict(new TaxBook(), "XX"))),
    ];

    public override void Arrange() => _country = "XX";

    public override void Repair() => _country = "NL";

    public override void RepairDecoys() => _book.Year = 2026;

    public override void Run() => Invoices.Tax(_book, _country, 100);

    private static void Try(Action run)
    {
        try
        {
            run();
        }
        catch (NotSupportedException)
        {
        }
    }
}

public sealed class TaxRule
{
    public int Rate { get; init; }

    public string Name { get; init; } = "VAT";
}

public interface ITaxBook
{
    TaxRule RuleFor(string country);
}

public sealed class TaxBook : ITaxBook
{
    public int Year { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public TaxRule RuleFor(string country) => country switch
    {
        "NL" => new TaxRule { Rate = 21 },
        "DE" => new TaxRule { Rate = 19 },
        _ => null,
    };
}

public static class Invoices
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Tax(ITaxBook book, string country, int net) => net * book.RuleFor(country).Rate / 100;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Gross(ITaxBook book, string country, int net)
    {
        TaxRule rule = book.RuleFor(country);
        int tax = net * rule.Rate;
        return net + (tax / 100);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Describe(ITaxBook book, string country)
    {
        string text = country + ": ";
        text += book.RuleFor(country)?.Name;
        return text;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int RateOrZero(ITaxBook book, string country)
    {
        TaxRule rule = book.RuleFor(country);
        return rule == null ? 0 : rule.Rate;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Compare(ITaxBook book, string left, string right)
    {
        TaxRule first = book.RuleFor(left);
        TaxRule second = book.RuleFor(right);
        return first != null && first.Rate > second.Rate;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Known(ITaxBook book, string[] countries)
    {
        int known = 0;
        foreach (string country in countries)
        {
            if (book.RuleFor(country) is { Rate: > 0 })
            {
                known++;
            }
        }

        return known;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Fallback(ITaxBook book, string country)
    {
        TaxRule rule = book.RuleFor(country);
        rule ??= new TaxRule { Rate = 5 };
        return rule.Rate;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Strict(ITaxBook book, string country)
    {
        TaxRule rule = book.RuleFor(country) ?? throw new NotSupportedException(country);
        return rule.Rate;
    }
}
