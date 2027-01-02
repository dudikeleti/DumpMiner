// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Tolls;

/// <summary>What each class of vehicle pays.</summary>
internal static class TollTable
{
    private const string Prices = "car=4.50;van=6.20;truck=n/a";

    private static readonly Dictionary<string, decimal> s_prices;

    // The defect: one price that is no number, and every later use of the table fails with it.
    static TollTable() => s_prices = Read(Prices);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal PriceOf(string vehicle) => s_prices[vehicle];

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Dictionary<string, decimal> Read(string table)
    {
        var prices = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (string row in table.Split(';'))
        {
            string[] parts = row.Split('=');
            prices.Add(parts[0], decimal.Parse(parts[1], CultureInfo.InvariantCulture));
        }

        return prices;
    }
}

/// <summary>A booth on a toll road.</summary>
internal sealed class TollBooth
{
    private decimal _taken;

    /// <summary>Tries the table before the first vehicle comes, and opens without it; what went wrong, or null.</summary>
    public static Exception? Open()
    {
        try
        {
            _ = TollTable.PriceOf("car");
            return null;
        }
        catch (TypeInitializationException e)
        {
            return e;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Charge(string vehicle) => _taken += TollTable.PriceOf(vehicle);
}
