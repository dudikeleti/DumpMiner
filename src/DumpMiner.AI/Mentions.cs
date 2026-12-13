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
    /// <summary>The hexadecimal numbers of <paramref name="text"/>, where each is, in the form <see cref="Addresses"/> returns.</summary>
    public static IEnumerable<(string Address, int Start, int Length)> AddressSpans(string text) =>
        HexNumber().Matches(text).Select(m => (NormalizeHex(m.Groups[1].ValueSpan), m.Index, m.Length));

    /// <summary>The thread IDs of <paramref name="text"/>, where each number is.</summary>
    public static IEnumerable<(long Id, int Start, int Length)> ThreadSpans(string text)
    {
        foreach (Match match in ThreadPhrase().Matches(text))
        {
            foreach (Capture number in match.Groups["n"].Captures)
            {
                if (long.TryParse(number.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out long id))
                {
                    yield return (id, number.Index, number.Length);
                }
            }
        }
    }

    /// <summary>The code names of <paramref name="text"/>, as <see cref="Names"/> finds them, with where each is.</summary>
    public static IEnumerable<(string Name, int Start)> NameSpans(string text)
    {
        foreach (Match match in DottedName().Matches(text))
        {
            if (CodeName(match.Value) is { } name)
            {
                yield return (name, match.Index + match.Length - name.Length);
            }
        }
    }

    /// <summary>The finding and evidence IDs of <paramref name="text"/>, with where each is.</summary>
    public static IEnumerable<(string Id, int Start)> ItemSpans(string text) =>
        ReportId().Matches(text).Where(m => m.Value[0] is 'E' or 'F').Select(m => (m.Value, m.Index));

    public static IEnumerable<string> Links(string text) => Link().Matches(text).Select(m => m.Value.TrimEnd('.', ',', ';', ':'));

    /// <summary>
    /// Dotted code names such as <c>Shop.Ledger.Transfer</c>, <c>Monitor.Enter</c> or <c>Shop.dll</c>. Abbreviations
    /// such as "e.g." and all-capital product names such as "ASP.NET" are not code names, and neither is a path into
    /// a result such as "O3.evidence.E1.root", which small models write to cite a part of one; a name after such a
    /// path, as in "O3.threads.Monitor.Enter", is.
    /// </summary>
    public static IEnumerable<string> Names(string text) =>
        DottedName().Matches(text)
            .Select(m => CodeName(m.Value))
            .OfType<string>();

    private static string? CodeName(string word)
    {
        int path = ResultPath().Match(word).Length;
        string name = path == 0 ? word : word[Math.Min(path + 1, word.Length)..];
        return name.Contains('.', StringComparison.Ordinal) && name.Split('.').Any(segment => segment.Length > 1 && !segment.All(char.IsUpper))
            ? name
            : null;
    }

    /// <summary>
    /// The counts, sizes and percentages a sentence states, such as "128,000 objects", "about 25 MiB" or "42%". A number
    /// without a unit counts from 10 up, since smaller ones are mostly prose ("2 locks"); a number in a name, an ID, a
    /// version, a date, an address, a link or a thread phrase is none of these.
    /// </summary>
    public static IEnumerable<Quantity> Quantities(string text)
    {
        string stated = ThreadPhrase().Replace(Link().Replace(text, " "), " ");
        foreach (Match match in StatedNumber().Matches(stated))
        {
            string digits = match.Groups["n"].Value;
            string fraction = match.Groups["f"].Value;
            double value = Parse(digits, fraction);
            Suffix suffix = SuffixOf(match.Groups["s"].Value);
            if (suffix.Kind == SuffixKind.None && fraction.Length == 0 && value < 10)
            {
                continue;
            }

            // A number is as precise as its last digit, and a round one such as "128,000" is rounded to its zeros.
            string integer = digits.Replace(",", "", StringComparison.Ordinal);
            double precision = fraction.Length > 0 ? Math.Pow(10, -fraction.Length)
                : value >= 1000 ? Math.Pow(10, integer.Length - integer.TrimEnd('0').Length)
                : 1;
            Bound bound = BoundBefore(stated.AsSpan(0, match.Index));
            Candidate[] candidates = [.. suffix.Factors.Select(factor =>
            {
                double tolerance = precision * factor;
                return new Candidate(value * factor, bound == Bound.About ? Math.Max(tolerance, value * factor / 10) : tolerance);
            })];
            yield return new Quantity(match.Value.Trim(), candidates, bound, suffix.Kind == SuffixKind.Percent);
        }
    }

    /// <summary>
    /// Every number in a text the model was given, with what a unit after it makes of it: "25 MiB" is 25 and its bytes,
    /// "42%" is 42. Versions and dates count, so a statement may repeat any number it read; digits inside a name, an ID
    /// or a hexadecimal number do not.
    /// </summary>
    public static IEnumerable<double> Numbers(string text)
    {
        foreach (Match match in AnyNumber().Matches(text))
        {
            double value = Parse(match.Groups["n"].Value, match.Groups["f"].Value);
            yield return value;
            if (SuffixOf(match.Groups["s"].Value) is { Kind: SuffixKind.Size or SuffixKind.Multiplier } suffix)
            {
                foreach (double factor in suffix.Factors)
                {
                    yield return value * factor;
                }
            }
        }
    }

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

    private static double Parse(string digits, string fraction) =>
        double.Parse($"{digits.Replace(",", "", StringComparison.Ordinal)}.{(fraction.Length > 0 ? fraction : "0")}", NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);

    // What a number after a unit means: a size in bytes is read both as powers of 1000 and of 1024, since "MB" is
    // written for both.
    private static Suffix SuffixOf(string suffix) => suffix.ToUpperInvariant() switch
    {
        "" or "%" or "PERCENT" => new Suffix(suffix.Length == 0 ? SuffixKind.None : SuffixKind.Percent, [1]),
        "K" or "THOUSAND" => new Suffix(SuffixKind.Multiplier, [1e3]),
        "M" or "MILLION" => new Suffix(SuffixKind.Multiplier, [1e6]),
        "BILLION" => new Suffix(SuffixKind.Multiplier, [1e9]),
        "B" or "BYTE" or "BYTES" => new Suffix(SuffixKind.Size, [1]),
        var unit => new Suffix(SuffixKind.Size, [Math.Pow(1000, Power(unit[0])), Math.Pow(1024, Power(unit[0]))]),
    };

    private static int Power(char prefix) => prefix switch
    {
        'K' => 1,
        'M' => 2,
        'G' => 3,
        _ => 4,
    };

    private static Bound BoundBefore(ReadOnlySpan<char> before)
    {
        ReadOnlySpan<char> tail = before[Math.Max(0, before.Length - 24)..];
        foreach (ValueMatch match in BoundWord().EnumerateMatches(tail))
        {
            string word = tail.Slice(match.Index, match.Length).Trim().ToString().ToLowerInvariant();
            return word switch
            {
                "over" or "above" or "exceeding" or "exceeds" or "beyond" or "more than" or "at least" => Bound.AtLeast,
                "under" or "below" or "less than" or "fewer than" or "up to" or "at most" => Bound.AtMost,
                _ => Bound.About,
            };
        }

        return Bound.Exact;
    }

    [GeneratedRegex(@"\b0[xX]([0-9a-fA-F]+)\b")]
    private static partial Regex HexNumber();

    // A list continues only with numbers that are not followed by a unit or a noun, so "thread 4 and 512 MB" and
    // "thread 4 and 3 other threads" each name one thread.
    [GeneratedRegex(@"\bthreads?\s+(?:ids?\s+)?#?(?<n>[0-9]{1,18})\b(?:\s*(?:,\s*(?:and|or)\b|,|and\b|or\b|&)\s*#?(?<n>[0-9]{1,18})\b(?!\s*(?:%|[kmg]i?b\b|bytes?\b|ms\b|s\b|seconds?\b|objects?\b|others?\b|more\b|frames?\b|locks?\b|[a-z]+\s+threads?\b)))*", RegexOptions.IgnoreCase)]
    private static partial Regex ThreadPhrase();

    [GeneratedRegex(@"\b(?:[a-z][a-z0-9+.-]*://|www\.)[^\s""'<>()\[\]`]+", RegexOptions.IgnoreCase)]
    private static partial Regex Link();

    // An observation, finding or evidence ID followed by the parts of its result that are no code name, as in
    // "O3.evidence.E1.root": properties, which are lowercase, nested IDs and indexes.
    [GeneratedRegex(@"^[OEF][1-9]\d*(?:\.(?:[a-z]\w*|[OEF][1-9]\d*|\d+))*")]
    private static partial Regex ResultPath();

    [GeneratedRegex(@"(?<![\w.`])[A-Za-z_][A-Za-z0-9_]*(?:`\d+)?(?:\.[A-Za-z_][A-Za-z0-9_]*(?:`\d+)?)+")]
    private static partial Regex DottedName();

    [GeneratedRegex(@"\b(?:[EF][1-9]\d*|DM\d{4})\b")]
    private static partial Regex ReportId();

    // A number that stands on its own: not inside a name or ID ("Int32", "O5", "net11.0"), a version, a date or a time,
    // and not one that a product name before it numbers (".NET 11", "Gen 2"); then, as one token or after one space,
    // a unit, a percent sign or a multiplier.
    [GeneratedRegex(@"(?<![\w.,#$/\\:+\-])(?<!(?:\.NET|C\#|HTTP|TLS|Windows|Ubuntu|macOS|[Gg]en|[Gg]eneration|[Vv]ersion|[Ss]tep|[Ll]ine)\s?)(?<n>[0-9]{1,3}(?:,[0-9]{3})+|[0-9]+)(?:\.(?<f>[0-9]+))?(?:\s?(?<s>%|percent\b|[KMGTkmgt]i?[Bb]\b|bytes?\b|B\b|thousand\b|million\b|billion\b|[kKM]\b))?(?![\w%-]|[.,:/][0-9])")]
    private static partial Regex StatedNumber();

    [GeneratedRegex(@"(?<![\w.,])(?<n>[0-9]{1,3}(?:,[0-9]{3})+|[0-9]+)(?:\.(?<f>[0-9]+))?(?:\s?(?<s>%|percent\b|[KMGTkmgt]i?[Bb]\b|bytes?\b|B\b|thousand\b|million\b|billion\b|[kKM]\b))?")]
    private static partial Regex AnyNumber();

    [GeneratedRegex(@"(?:~|\u2248|\b(?:about|around|roughly|approximately|approx\.?|nearly|almost|some|close\s+to|over|above|exceeding|exceeds|beyond|more\s+than|at\s+least|under|below|less\s+than|fewer\s+than|up\s+to|at\s+most))\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex BoundWord();

    private enum SuffixKind
    {
        None,
        Percent,
        Multiplier,
        Size,
    }

    private readonly record struct Suffix(SuffixKind Kind, double[] Factors);
}

/// <summary>A count, size or percentage that a statement states: the values it can mean, and how it bounds them.</summary>
/// <param name="Text">The number as written, with its unit.</param>
/// <param name="Candidates">What it can mean, in the units of the data: bytes for a size, the count, the percentage.</param>
/// <param name="Bound">Whether it is exact, approximate, or a lower or upper bound.</param>
/// <param name="IsPercentage">Whether it is a percentage, which may also be a share of a total.</param>
internal sealed record Quantity(string Text, IReadOnlyList<Candidate> Candidates, Bound Bound, bool IsPercentage);

/// <summary>One value a stated number can mean, and how far from it the data may be for the number to hold.</summary>
internal readonly record struct Candidate(double Value, double Tolerance);

/// <summary>How a statement bounds a number: "128,000", "about 128,000", "over 128,000", "up to 128,000".</summary>
internal enum Bound
{
    Exact,
    About,
    AtLeast,
    AtMost,
}
