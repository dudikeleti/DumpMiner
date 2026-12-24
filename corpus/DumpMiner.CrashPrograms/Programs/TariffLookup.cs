// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Tariffs;

/// <summary>A lookup left its <c>out</c> variable null and nothing checked whether it found anything.</summary>
public sealed class TariffLookupProgram : CrashProgram
{
    private const string Method = "DumpMiner.CrashPrograms.Tariffs.TariffTable.Quote";

    private TariffTable _table;

    public override string Name => "tariff-lookup";

    public override string Title => "A parcel goes to a country without a tariff, and the lookup's result is used without asking whether there was one.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, Method, MissingValue.Null,
        ValueSource.Local("tariff", Method).Or(ValueSource.Return("System.Collections.Generic.Dictionary<TKey, TValue>.TryGetValue")).AsKey());

    public override void Arrange() => _table = new TariffTable("NL", "BE", "DE", "FR");

    public override void Repair() => _table.Add("IS");

    public override void Run()
    {
        _table.Quote("DE", 3);
        _table.Quote("IS", 2);
    }
}

public sealed class Tariff
{
    public decimal Base;
    public decimal PerKilo;
}

public sealed class TariffTable
{
    private readonly Dictionary<string, Tariff> _byCountry = [];

    public TariffTable(params string[] countries)
    {
        foreach (string country in countries)
        {
            Add(country);
        }
    }

    public void Add(string country) => _byCountry[country] = new Tariff { Base = 4, PerKilo = 1.5m };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public decimal Quote(string country, int kilos)
    {
        _byCountry.TryGetValue(country, out Tariff tariff);
        return tariff.Base + (tariff.PerKilo * kilos);
    }
}
