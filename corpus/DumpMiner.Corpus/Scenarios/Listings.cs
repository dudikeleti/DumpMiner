// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace DumpMiner.Corpus.Scenarios.Listings;

/// <summary>Checks the titles of the listings sellers publish.</summary>
internal static class ListingValidator
{
    /// <summary>Words, each followed by at most one space.</summary>
    public const string TitlePattern = @"^(\w+\s?)*$";

    private static Regex _titleWords = new(TitlePattern);
    private static int _validating;

    /// <summary>The titles whose check started.</summary>
    public static int Validating => Volatile.Read(ref _validating);

    /// <summary>The regular expression the titles are checked with, as the scenario builds it.</summary>
    public static Regex TitleWords => _titleWords;

    public static void Configure(RegexOptions options) => _titleWords = new Regex(TitlePattern, options);

    // The defect: the nested quantifiers let the engine split a run of letters into words in exponentially many ways,
    // and without a timeout it tries them all when the title ends with a character that no split matches.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool HasValidTitle(string title)
    {
        Interlocked.Increment(ref _validating);
        return _titleWords.IsMatch(title);
    }
}

/// <summary>Publishes listings: each request checks its listing's title first.</summary>
internal static class ListingService
{
    private static int _published;

    /// <summary>The requests that finished.</summary>
    public static int Published => Volatile.Read(ref _published);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Publish(string title)
    {
        if (ListingValidator.HasValidTitle(title))
        {
            Interlocked.Increment(ref _published);
        }
    }
}

/// <summary>Imports a supplier's product feed and counts the SKUs it mentions.</summary>
internal static class FeedImport
{
    /// <summary>
    /// A SKU: the prefix, then groups of digits joined by hyphens. The repeated group nests a quantifier, but each of
    /// its repetitions must end with a hyphen that no digit matches, so the text splits into groups one way only and
    /// a match takes one pass.
    /// </summary>
    public const string SkuPattern = @"\bSKU-(?:\d+-)*\d+\b";

    /// <summary>The feeds the import reads, one after another.</summary>
    public const int Feeds = 1_000_000;

    private static readonly Regex Skus = new(SkuPattern);
    private static int _scanning;

    /// <summary>The imports that started.</summary>
    public static int Scanning => Volatile.Read(ref _scanning);

    /// <summary>A feed of about <paramref name="lines"/> product lines, each with one SKU.</summary>
    public static string BuildFeed(int lines)
    {
        var feed = new StringBuilder(lines * 64);
        for (int i = 0; i < lines; i++)
        {
            feed.Append("Stainless steel kitchen knife, item SKU-12-").Append((i % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture))
                .Append(", in stock\n");
        }

        return feed.ToString();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long CountSkus(string feed)
    {
        Interlocked.Increment(ref _scanning);
        long skus = 0;
        for (int i = 0; i < Feeds; i++)
        {
            skus += Skus.Count(feed);
        }

        return skus;
    }
}
