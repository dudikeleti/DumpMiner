// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Ingest;

internal static class QuantityParser
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Parse(string text) => int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
}

/// <summary>Imports stock counts and finds the bad lines by parsing them and catching the failure, as code that validates with exceptions does.</summary>
internal static class StockImport
{
    /// <summary>The errors of the first bad lines, kept for the import report; the others are dropped.</summary>
    public static readonly List<FormatException> FirstErrors = [];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Run(IEnumerable<string> lines, int keptErrors)
    {
        int total = 0;
        foreach (string line in lines)
        {
            try
            {
                total += QuantityParser.Parse(line);
            }
            catch (FormatException ex)
            {
                if (FirstErrors.Count < keptErrors)
                {
                    FirstErrors.Add(ex);
                }
            }
        }

        return total;
    }

    /// <summary>Parses a line, and if it cannot, backs off inside the handler until it is told to resume.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int ParseOrBackOff(string line, CountdownEvent backingOff, ManualResetEventSlim resume)
    {
        try
        {
            return QuantityParser.Parse(line);
        }
        catch (FormatException)
        {
            backingOff.Signal();
            resume.Wait();
            return 0;
        }
    }
}

/// <summary>Imports price lines and reports each bad one as an error of the line, with the parser's exception inside it.</summary>
internal static class PriceList
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal Read(string line, int number)
    {
        try
        {
            return Imports.PriceParser.Parse(line);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"Line {number} has no price."), ex);
        }
    }

    /// <summary>Sums the prices it can read and skips the lines it cannot.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal Import(IEnumerable<string> lines)
    {
        decimal total = 0;
        int number = 0;
        foreach (string line in lines)
        {
            try
            {
                total += Read(line, ++number);
            }
            catch (InvalidDataException)
            {
            }
        }

        return total;
    }
}

/// <summary>Refreshes quotes from a source that times out, and counts the failed refreshes by reading each task's exception.</summary>
internal static class QuoteFeed
{
    public static int Failed { get; private set; }

    public static async Task<decimal> RefreshAsync(int symbol)
    {
        await Task.CompletedTask;
        throw new TimeoutException(string.Create(CultureInfo.InvariantCulture, $"No quote for symbol {symbol} in time."));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void RefreshAll(int symbols)
    {
        for (int symbol = 0; symbol < symbols; symbol++)
        {
            if (RefreshAsync(symbol).Exception is { } error)
            {
                Failed += error.InnerExceptions.Count;
            }
        }
    }
}

/// <summary>The most recent errors of a service, for its status page: a bounded log that drops the oldest.</summary>
internal static class ErrorLog
{
    public const int Capacity = 3_000;

    public static readonly Queue<Exception> Recent = new(Capacity);

    public static int Evicted { get; private set; }

    public static void Record(Exception error)
    {
        if (Recent.Count == Capacity)
        {
            Recent.Dequeue();
            Evicted++;
        }

        Recent.Enqueue(error);
    }
}

internal static class OrderFeed
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int ParseQuantity(string text) => int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);

    /// <summary>Takes the orders it can parse and logs the error of each one it cannot.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Ingest(IEnumerable<string> lines)
    {
        int total = 0;
        foreach (string line in lines)
        {
            try
            {
                total += ParseQuantity(line);
            }
            catch (FormatException ex)
            {
                ErrorLog.Record(ex);
            }
        }

        return total;
    }
}

internal static class FieldParsers
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int ParseInt(string text) => int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal ParseDecimal(string text) => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static DateTime ParseDate(string text) => DateTime.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Guid ParseId(string text) => Guid.Parse(text);
}

/// <summary>Imports settings rows whose fields of every kind can be malformed, and skips the fields it cannot parse.</summary>
internal static class SettingsImport
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Run(int rows)
    {
        int skipped = 0;
        for (int row = 0; row < rows; row++)
        {
            // Each row has a count too large for an int, and a malformed count, amount, date and id.
            skipped += Skips(() => FieldParsers.ParseInt("99999999999"));
            skipped += Skips(() => FieldParsers.ParseInt("twelve"));
            skipped += Skips(() => FieldParsers.ParseDecimal("12,50 EUR"));
            skipped += Skips(() => FieldParsers.ParseDate("31/12/2026"));
            skipped += Skips(() => FieldParsers.ParseId("not-an-id"));
        }

        return skipped;
    }

    private static int Skips(Action parse)
    {
        try
        {
            parse();
            return 0;
        }
        catch (FormatException)
        {
            return 1;
        }
        catch (OverflowException)
        {
            return 1;
        }
    }
}

/// <summary>Checks rows and describes each problem as an exception that it returns instead of throwing.</summary>
internal static class RowValidator
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static InvalidDataException Validate(int row) =>
        new($"Row {row.ToString(CultureInfo.InvariantCulture)} has no customer.");
}
