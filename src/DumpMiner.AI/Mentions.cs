// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.RegularExpressions;

namespace DumpMiner.AI;

/// <summary>
/// Finds the dump-specific details a sentence mentions: addresses, threads, code names and report IDs. The same
/// rules read the model's statements and the content it was given, so both sides are compared like for like.
/// </summary>
internal static partial class Mentions
{
    /// <summary>Hexadecimal numbers such as addresses, lower-cased and without leading zeros.</summary>
    public static IEnumerable<string> Addresses(string text) =>
        HexNumber().Matches(text).Select(m => NormalizeHex(m.Groups[1].ValueSpan));

    /// <summary>Thread numbers in phrases such as "thread 4", "threads 4, 5 and 9" or "OS thread #1234".</summary>
    public static IEnumerable<long> Threads(string text)
    {
        foreach (Match match in ThreadPhrase().Matches(text))
        {
            foreach (Capture number in match.Groups["n"].Captures)
            {
                if (long.TryParse(number.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out long id))
                {
                    yield return id;
                }
            }
        }
    }

    /// <summary>Web and file links, which a statement may only repeat from what it cites.</summary>
    public static IEnumerable<string> Links(string text) => Link().Matches(text).Select(m => m.Value.TrimEnd('.', ',', ';', ':'));

    /// <summary>
    /// Dotted code names such as <c>Shop.Ledger.Transfer</c>, <c>Monitor.Enter</c> or <c>Shop.dll</c>. Abbreviations
    /// such as "e.g." and all-capital product names such as "ASP.NET" are not code names.
    /// </summary>
    public static IEnumerable<string> Names(string text) =>
        DottedName().Matches(text)
            .Select(m => m.Value)
            .Where(name => name.Split('.').Any(segment => segment.Length > 1 && !segment.All(char.IsUpper)));

    /// <summary>Finding, evidence and rule IDs such as <c>F1</c>, <c>E12</c> and <c>DM0001</c>.</summary>
    public static IEnumerable<string> Ids(string text) => ReportId().Matches(text).Select(m => m.Value);

    /// <summary>Converts a hexadecimal number to the form <see cref="Addresses"/> returns.</summary>
    public static string NormalizeHex(ReadOnlySpan<char> digits)
    {
        ReadOnlySpan<char> significant = digits.TrimStart('0');
        return significant.IsEmpty ? "0x0" : string.Create(significant.Length + 2, significant, static (buffer, value) =>
        {
            buffer[0] = '0';
            buffer[1] = 'x';
            value.ToLowerInvariant(buffer[2..]);
        });
    }

    [GeneratedRegex(@"\b0[xX]([0-9a-fA-F]+)\b")]
    private static partial Regex HexNumber();

    // A list continues only with numbers that are not followed by a unit or a noun, so "thread 4 and 512 MB" and
    // "thread 4 and 3 other threads" each name one thread.
    [GeneratedRegex(@"\bthreads?\s+(?:ids?\s+)?#?(?<n>[0-9]{1,18})\b(?:\s*(?:,\s*(?:and|or)\b|,|and\b|or\b|&)\s*#?(?<n>[0-9]{1,18})\b(?!\s*(?:%|[kmg]i?b\b|bytes?\b|ms\b|s\b|seconds?\b|objects?\b|others?\b|more\b|frames?\b|locks?\b|[a-z]+\s+threads?\b)))*", RegexOptions.IgnoreCase)]
    private static partial Regex ThreadPhrase();

    [GeneratedRegex(@"\b(?:[a-z][a-z0-9+.-]*://|www\.)[^\s""'<>()\[\]`]+", RegexOptions.IgnoreCase)]
    private static partial Regex Link();

    [GeneratedRegex(@"(?<![\w.`])[A-Za-z_][A-Za-z0-9_]*(?:`\d+)?(?:\.[A-Za-z_][A-Za-z0-9_]*(?:`\d+)?)+")]
    private static partial Regex DottedName();

    [GeneratedRegex(@"\b(?:[EF][1-9]\d*|DM\d{4})\b")]
    private static partial Regex ReportId();
}
