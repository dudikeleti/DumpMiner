// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DumpMiner.Corpus.Scenarios.Engines;

/// <summary>Asks parts that the program was shipped without, and trusts a setting to be a number.</summary>
internal static class PriceEngine
{
    private const string Library = "price-engine";

    private static decimal s_last;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Quote(int item) => s_last = PriceOf(item);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void QuoteItem(string item) => s_last = PriceOfItem(item);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void QuoteByExpression(int item)
    {
        Expression<Func<int>> quote = () => PriceOf(item);
        s_last = quote.Compile()();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Limit(object setting) => s_last = (int)setting;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void LoadPlugin(string name) => s_last = Assembly.Load(name).GetTypes().Length;

    [DllImport(Library)]
    private static extern int PriceOf(int item);

    [DllImport(Library, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int PriceOfItem(string item);
}
