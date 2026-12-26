// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace DumpMiner.Corpus;

/// <summary>
/// One part of the corpus, for a job that reads only that much of it: every <paramref name="Count"/>-th scenario or
/// series from the <paramref name="Index"/>-th on, on every framework that runs it.
/// </summary>
internal sealed record CorpusPart(int Index, int Count)
{
    public static CorpusPart Whole { get; } = new(1, 1);

    /// <summary>Reads k/n; null when it is anything else.</summary>
    public static CorpusPart? TryParse(string text) =>
        text.Split('/') is [var k, var n]
        && int.TryParse(k, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
        && int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out int count)
        && index >= 1 && index <= count
            ? new CorpusPart(index, count)
            : null;

    /// <summary>Whether the scenario or series at <paramref name="position"/>, from 0, belongs to this part.</summary>
    public bool Has(int position) => position % Count == Index - 1;
}
