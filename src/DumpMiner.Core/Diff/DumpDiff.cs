// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Rules;

namespace DumpMiner.Diff;

/// <summary>What a diff compares and what counts as growth.</summary>
public sealed record DiffOptions
{
    /// <summary>The default of <see cref="MinBytes"/>: 1 MiB.</summary>
    public const long DefaultMinBytes = 1024 * 1024;

    /// <summary>The default of <see cref="MinCount"/>.</summary>
    public const long DefaultMinCount = 1000;

    /// <summary>The default of <see cref="Top"/>.</summary>
    public const int DefaultTop = 50;

    /// <summary>How to open each dump.</summary>
    public DumpOpenOptions Dump { get; init; } = new();

    /// <summary>
    /// Bytes a type or an owner must gain over the series, its share in every interval, to count as growing; not negative.
    /// </summary>
    public long MinBytes { get; init; } = DefaultMinBytes;

    /// <summary>
    /// Objects a type or an owner must gain over the series, its share in every interval, to count as growing; not negative.
    /// </summary>
    public long MinCount { get; init; } = DefaultMinCount;

    /// <summary>
    /// Changed types, and changed owners, to leave out first, each list in its own order, before those the report lists;
    /// not negative.
    /// </summary>
    public int Skip { get; init; }

    /// <summary>Most types, and most owners, the report lists; 0 lists every changed one; not negative.</summary>
    public int Top { get; init; } = DefaultTop;

    /// <summary>
    /// Whether to compare owners, what keeps the objects alive, as well as types. Measuring owners takes a second pass
    /// over each heap.
    /// </summary>
    public bool Owners { get; init; } = true;
}

/// <summary>
/// Compares the live objects of dumps of one process, taken one after another, to find what grew and what keeps it alive.
/// </summary>
public static class DumpDiff
{
    /// <summary>Opens each dump in turn, counts its live objects by type and by owner, and compares the counts.</summary>
    /// <param name="dumpPaths">At least two dumps, in the order they were written.</param>
    /// <param name="options">What counts as growth; defaults to <see cref="DiffOptions"/>.</param>
    /// <param name="opening">Called with the index of each dump before it is opened, to report progress.</param>
    /// <param name="cancellationToken">Cancels the diff.</param>
    /// <exception cref="ArgumentException">Fewer than two dumps were given.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A value in <paramref name="options"/> is negative.</exception>
    /// <exception cref="FileNotFoundException">A dump does not exist.</exception>
    /// <exception cref="InvalidDataException">A file is not a dump that can be read.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static DiffReport Compare(
        IReadOnlyList<string> dumpPaths,
        DiffOptions? options = null,
        Action<int>? opening = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dumpPaths);
        options = Validate(dumpPaths.Count, options, nameof(dumpPaths));
        long start = Stopwatch.GetTimestamp();
        List<HeapCensus> censuses = new(dumpPaths.Count);
        for (int i = 0; i < dumpPaths.Count; i++)
        {
            opening?.Invoke(i);
            censuses.Add(HeapCensus.Take(dumpPaths[i], options.Dump, options.Owners, cancellationToken));
        }

        return Compare(censuses, options, start);
    }

    /// <summary>Compares censuses taken one by one, such as by one engine process per dump.</summary>
    /// <param name="censuses">
    /// At least two censuses, in the order their dumps were written. Owners are compared when every census whose dump
    /// is compared measured them.
    /// </param>
    /// <param name="options">
    /// What counts as growth; defaults to <see cref="DiffOptions"/>. <see cref="DiffOptions.Dump"/> and
    /// <see cref="DiffOptions.Owners"/> are not used.
    /// </param>
    /// <param name="startTimestamp">
    /// <see cref="Stopwatch.GetTimestamp"/> when the caller started taking the censuses, so the report's total time covers them.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Fewer than two censuses were given, or one is null, or their owner signatures were computed by different
    /// versions, or the owners of one do not form a tree: a parent missing, a loop, or a chain deeper than an owner can be.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">A value in <paramref name="options"/> is negative.</exception>
    public static DiffReport Compare(IReadOnlyList<HeapCensus> censuses, DiffOptions? options, long startTimestamp)
    {
        ArgumentNullException.ThrowIfNull(censuses);
        options = Validate(censuses.Count, options, nameof(censuses));
        if (censuses.Any(c => c is null))
        {
            throw new ArgumentException("A census is null.", nameof(censuses));
        }

        OwnerCensus[] owners = [.. censuses.Select(c => c.Heap?.Owners).OfType<OwnerCensus>()];
        if (owners.Select(o => o.SignatureVersion).Distinct(StringComparer.Ordinal).Skip(1).Any())
        {
            throw new ArgumentException("The owner signatures of the censuses were computed by different versions, so they cannot be compared.", nameof(censuses));
        }

        foreach (OwnerCensus census in owners)
        {
            if (NotATree(census) is { } problem)
            {
                throw new ArgumentException($"The owners of a census do not form a tree: {problem}", nameof(censuses));
            }
        }

        return Build(censuses, options, startTimestamp);
    }

    // Every owner reaches a top-level owner through parents in the census, within the deepest chain an owner can have.
    private static string? NotATree(OwnerCensus census)
    {
        foreach ((string signature, OwnerTotal owner) in census.Items)
        {
            int depth = 1;
            for (string? parent = owner.Parent; parent is not null; parent = census.Items[parent].Parent)
            {
                if (!census.Items.ContainsKey(parent))
                {
                    return $"the parent {parent} of {signature} is missing.";
                }

                if (++depth > HeapOwners.MaxDepth)
                {
                    return $"the chain of {signature} loops or is deeper than {HeapOwners.MaxDepth} steps.";
                }
            }
        }

        return null;
    }

    private static DiffOptions Validate(int dumps, DiffOptions? options, string dumpsName)
    {
        if (dumps < 2)
        {
            throw new ArgumentException("A diff needs at least two dumps.", dumpsName);
        }

        options ??= new DiffOptions();
        ArgumentOutOfRangeException.ThrowIfNegative(options.MinBytes, $"{nameof(options)}.{nameof(DiffOptions.MinBytes)}");
        ArgumentOutOfRangeException.ThrowIfNegative(options.MinCount, $"{nameof(options)}.{nameof(DiffOptions.MinCount)}");
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip, $"{nameof(options)}.{nameof(DiffOptions.Skip)}");
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top, $"{nameof(options)}.{nameof(DiffOptions.Top)}");
        return options;
    }

    private static DiffReport Build(IReadOnlyList<HeapCensus> censuses, DiffOptions options, long startTimestamp)
    {
        LiveHeap[] heaps = [.. censuses.Select(c => c.Heap).OfType<LiveHeap>()];
        int[] compared = [.. Enumerable.Range(0, censuses.Count).Where(i => censuses[i].Heap is not null)];
        var growth = new GrowthRule(options, heaps.Length - 1);
        List<TypeChange> changes = heaps.Length < 2 ? [] : Changes(heaps, compared, censuses.Count, growth);
        changes.Sort(static (a, b) => Order((a.Growing, a.BytesDelta, a.CountDelta), (b.Growing, b.BytesDelta, b.CountDelta)) is not 0 and var order ? order
            : string.CompareOrdinal(a.Type, b.Type));

        // Owners compare only when every compared dump has them; one whose owners could not be measured says why.
        OwnerCensus[] owners = heaps.Length > 0 && heaps.All(h => h.Owners is not null) ? [.. heaps.Select(h => h.Owners!)] : [];
        List<OwnerChange>? ownerChanges = owners.Length == 0 ? null : owners.Length < 2 ? [] : OwnerChanges(owners, compared, censuses.Count, growth);
        ownerChanges?.Sort(static (a, b) => Order((a.Growing, a.BytesDelta, a.CountDelta), (b.Growing, b.BytesDelta, b.CountDelta)) is not 0 and var order ? order
            : a.Steps.Count != b.Steps.Count ? a.Steps.Count.CompareTo(b.Steps.Count)
            : string.CompareOrdinal(a.Signature, b.Signature));
        int ownersMissing = owners.Length == 0 ? heaps.Count(h => h.Owners is null) : 0;

        (List<TypeChange> typePage, ListPage types) = ListPage.Take(changes, options.Skip, options.Top);
        (List<OwnerChange> Items, ListPage Page)? ownerPage = ownerChanges is null ? null : ListPage.Take(ownerChanges, options.Skip, options.Top);

        int?[] processIds = [.. censuses.Select(c => c.ProcessId)];
        bool? sameProcess = processIds.Any(id => id is null) ? null : processIds.Distinct().Count() == 1;
        return new DiffReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Status = heaps.Length == censuses.Count ? DiffStatus.Complete : DiffStatus.Partial,
            Verdict = Verdict(censuses, heaps, changes, ownerChanges, heaps.Length > ownersMissing ? ownersMissing : 0, sameProcess, options),
            SameProcess = sameProcess,
            Thresholds = new DiffThresholds { MinBytes = options.MinBytes, MinCount = options.MinCount },
            Dumps =
            [
                .. censuses.Select(c => new DiffDump
                {
                    Dump = c.Dump,
                    ProcessId = c.ProcessId,
                    Compared = c.Heap is not null,
                    LiveObjects = c.Heap?.Objects,
                    LiveBytes = c.Heap?.Bytes,
                    UnscannedStacks = c.Heap?.UnscannedStacks,
                    ReasonCode = c.Reason,
                    Note = c.Note,
                }),
            ],
            Types = new TypeChanges
            {
                Total = types.Total,
                Skip = types.Skip,
                Truncated = types.Truncated,
                Items = typePage,
            },
            Owners = ownerPage is not (var ownerItems, var owned) ? null : new OwnerChanges
            {
                SignatureVersion = owners[0].SignatureVersion,
                Total = owned.Total,
                Skip = owned.Skip,
                Truncated = owned.Truncated,
                Items = ownerItems,
            },
            Timing = new DiffTiming { TotalMs = (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds, DumpMs = [.. censuses.Select(c => c.ElapsedMs)] },
        };
    }

    /// <summary>How a series of values moved from each one to the next.</summary>
    internal static Trend TrendOf(ReadOnlySpan<long> values)
    {
        bool rose = false, fell = false, stayed = false;
        for (int i = 1; i < values.Length; i++)
        {
            int step = values[i].CompareTo(values[i - 1]);
            rose |= step > 0;
            fell |= step < 0;
            stayed |= step == 0;
        }

        return (rose, fell, stayed) switch
        {
            (false, false, _) => Trend.Unchanged,
            (true, false, false) => Trend.Grew,
            (false, true, false) => Trend.Shrank,
            _ => Trend.Mixed,
        };
    }

    // Growing first, by bytes then objects gained; the rest by the size of the change in bytes, then in objects.
    private static int Order((bool Growing, long Bytes, long Count) a, (bool Growing, long Bytes, long Count) b) =>
        a.Growing != b.Growing ? b.Growing.CompareTo(a.Growing)
        : a.Growing && a.Bytes != b.Bytes ? b.Bytes.CompareTo(a.Bytes)
        : a.Growing && a.Count != b.Count ? b.Count.CompareTo(a.Count)
        : Math.Abs(a.Bytes) != Math.Abs(b.Bytes) ? Math.Abs(b.Bytes).CompareTo(Math.Abs(a.Bytes))
        : Math.Abs(b.Count).CompareTo(Math.Abs(a.Count));

    private static List<TypeChange> Changes(LiveHeap[] heaps, int[] compared, int dumps, GrowthRule growth)
    {
        List<TypeChange> changes = [];
        long[] counts = new long[heaps.Length];
        long[] bytes = new long[heaps.Length];
        foreach (string type in heaps.SelectMany(h => h.Types.Keys).Distinct(StringComparer.Ordinal))
        {
            for (int k = 0; k < heaps.Length; k++)
            {
                TypeTotal total = heaps[k].Types.GetValueOrDefault(type);
                counts[k] = total.Count;
                bytes[k] = total.Bytes;
            }

            Trend bytesTrend = TrendOf(bytes);
            Trend countTrend = TrendOf(counts);
            if (bytesTrend == Trend.Unchanged && countTrend == Trend.Unchanged)
            {
                continue;
            }

            changes.Add(new TypeChange
            {
                Type = type,
                Counts = PerDump(dumps, compared, counts),
                Bytes = PerDump(dumps, compared, bytes),
                CountDelta = counts[^1] - counts[0],
                BytesDelta = bytes[^1] - bytes[0],
                BytesTrend = bytesTrend,
                CountTrend = countTrend,
                Growing = growth.Grew(bytes, counts),
            });
        }

        return changes;
    }

    private static List<OwnerChange> OwnerChanges(OwnerCensus[] censuses, int[] compared, int dumps, GrowthRule growth)
    {
        List<OwnerChange> changes = [];
        long[] counts = new long[censuses.Length];
        long[] bytes = new long[censuses.Length];
        foreach (string signature in censuses.SelectMany(c => c.Items.Keys).Distinct(StringComparer.Ordinal))
        {
            for (int k = 0; k < censuses.Length; k++)
            {
                OwnerTotal? total = censuses[k].Items.GetValueOrDefault(signature);
                counts[k] = total?.RetainedCount ?? 0;
                bytes[k] = total?.RetainedBytes ?? 0;
            }

            Trend bytesTrend = TrendOf(bytes);
            Trend countTrend = TrendOf(counts);
            if (bytesTrend == Trend.Unchanged && countTrend == Trend.Unchanged)
            {
                continue;
            }

            OwnerCensus first = censuses.First(c => c.Items.ContainsKey(signature));
            OwnerTotal owner = first.Items[signature];
            changes.Add(new OwnerChange
            {
                Signature = signature,
                Parent = owner.Parent,
                Root = owner.Root,
                Steps = Steps(first, signature),
                Counts = PerDump(dumps, compared, counts),
                Bytes = PerDump(dumps, compared, bytes),
                CountDelta = counts[^1] - counts[0],
                BytesDelta = bytes[^1] - bytes[0],
                BytesTrend = bytesTrend,
                CountTrend = countTrend,
                Growing = growth.Grew(bytes, counts),
            });
        }

        return changes;
    }

    // An owner's chain: the last step of each owner from the top-level one down to it.
    private static List<OwnerStep> Steps(OwnerCensus census, string signature)
    {
        List<OwnerStep> steps = [];
        for (string? current = signature; current is not null; current = census.Items[current].Parent)
        {
            steps.Add(census.Items[current].Step);
        }

        steps.Reverse();
        return steps;
    }

    // One value per dump, null for the dumps that were not compared.
    private static long?[] PerDump(int dumps, int[] compared, long[] values)
    {
        long?[] perDump = new long?[dumps];
        for (int k = 0; k < compared.Length; k++)
        {
            perDump[compared[k]] = values[k];
        }

        return perDump;
    }

    // The verdict, with its sizes rounded, and again with them exact for a viewer that shows sizes as SOS prints them.
    private static DiffVerdict Verdict(IReadOnlyList<HeapCensus> censuses, LiveHeap[] heaps, List<TypeChange> types, List<OwnerChange>? owners, int ownersMissing, bool? sameProcess, DiffOptions options)
    {
        DiffVerdict verdict = Verdict(censuses, heaps, types, owners, ownersMissing, sameProcess, options, HeapFindings.Bytes);
        string exact = Verdict(censuses, heaps, types, owners, ownersMissing, sameProcess, options, ExactBytes).Text;
        return verdict with { ExactText = exact == verdict.Text ? null : exact };
    }

    private static string ExactBytes(long value) => string.Create(CultureInfo.InvariantCulture, $"{HeapFindings.Count(value)} bytes");

    private static DiffVerdict Verdict(IReadOnlyList<HeapCensus> censuses, LiveHeap[] heaps, List<TypeChange> types, List<OwnerChange>? owners, int ownersMissing, bool? sameProcess, DiffOptions options, Func<long, string> size)
    {
        var c = CultureInfo.InvariantCulture;
        int notCompared = censuses.Count - heaps.Length;
        string skipped = notCompared == 0 ? string.Empty : string.Create(c, $" {notCompared} of the {censuses.Count} dumps could not be compared.");
        string processes = sameProcess == false ? " The dumps are of different processes, so a change can be a difference between the processes." : string.Empty;
        string noOwners = ownersMissing == 0 ? string.Empty : string.Create(c, $" Owners were not compared: they could not be measured in {ownersMissing} of the {heaps.Length} dumps compared.");
        int growingTypes = types.Count(t => t.Growing);
        OwnerChains? ownerChains = owners is null ? null : new OwnerChains(owners);
        IReadOnlyList<OwnerChange> chains = ownerChains?.Tops ?? [];
        string what = owners is null ? "type" : "type or owner";
        if (growingTypes > 0 || chains.Count > 0)
        {
            // Sorted growing first, so the first type and the first chain are those that gained the most. The owner comes
            // first when one grew: what keeps the growth alive is what a fix changes, while the type that grew the most is
            // often only what the owner holds, such as byte arrays.
            string topType = growingTypes == 0 ? string.Empty : string.Create(c, $"the most, {types[0].Type}, by {Gained(types[0].BytesDelta, types[0].CountDelta, size)}.");
            OwnerChange? chain = chains.Count == 0 ? null : chains[0];

            // The chain is named whole, from its root down to where the objects accumulate, so that what holds them (such
            // as the subscribers of an event, which hold the byte arrays) is in the verdict and not only its top or its end.
            IReadOnlyList<OwnerStep> path = ownerChains is null || chain is null ? [] : ownerChains.EndOf(chain).Steps;
            string root = chain is null ? string.Empty : $"{(chain.Root.Kind == RootKind.Multiple ? string.Empty : "the ")}{RootNames.Text(chain.Root.Kind, chain.Root.Name)}";
            // How much of the live heap's growth the chain's gain is, so that its figure is not read as one more sum of types.
            string? share = chain is null ? null : HeapShare(chain.BytesDelta, heaps[^1].Bytes - heaps[0].Bytes);
            string kept = chain is null ? string.Empty : chains.Count == 1
                ? string.Create(c, $"{root} kept more and more objects alive over the {heaps.Length} dumps compared: {Gained(chain.BytesDelta, chain.CountDelta, size)} more{(share is null ? string.Empty : $", {share}")}.")
                : string.Create(c, $"{chains.Count} chains of references kept more and more objects alive over the {heaps.Length} dumps compared; the one that gained the most, {Gained(chain.BytesDelta, chain.CountDelta, size)} more{(share is null ? string.Empty : $" ({share})")}, starts at {root}.");
            string steps = chain is null ? string.Empty : $" The chain, each holding the next: {OwnerChains.Describe(path, shown: 6)}.";

            // The types that grew on that chain are named in its order, each with its gain, so that they read as what the
            // chain holds (the subscribers, then their buffers), not the largest first as if it were a cause of its own.
            List<TypeChange> onChain = [.. types.Where(t => t.Growing && path.Any(s => s.Type == t.Type)).OrderBy(t => path.Select(s => s.Type).ToList().IndexOf(t.Type))];
            // When the objects the chain gained are exactly those of the types that grew, the verdict says so, so that its count
            // (such as 12,000) is read as these types' objects together and not as a figure of its own.
            string its = chains.Count == 1 ? "its" : "that";
            string listed = And(onChain.Select(t => $"{t.Type} ({Rose(t.BytesDelta, t.CountDelta, size)})"));
            string grewTypes = onChain.Count == growingTypes && growingTypes is > 0 and <= 4
                ? chain is not null && chain.CountDelta > 0 && onChain.All(t => t.CountDelta > 0) && onChain.Sum(t => t.CountDelta) == chain.CountDelta
                    ? string.Create(c, $"The {HeapFindings.Count(chain.CountDelta)} objects {(chains.Count == 1 ? "it" : "that chain")} gained are of the {(growingTypes == 1 ? "one type that grew, on" : string.Create(c, $"{growingTypes} types that grew, all on"))} {its} chain of references: {listed}.")
                    : string.Create(c, $"{Many(growingTypes, "type")} grew, {(growingTypes == 1 ? "on" : "all of them on")} {its} chain of references: {listed}.")
                : string.Create(c, $"{Many(growingTypes, "type")} grew{(onChain.Count == 0 ? string.Empty : string.Create(c, $", {onChain.Count} of them on {its} chain"))}; {topType}");
            string text = (growingTypes, chains.Count) switch
            {
                (0, _) => $"No type grew, but {kept}{steps}",
                (_, 0) => string.Create(c, $"{Many(growingTypes, "type")} grew over the {heaps.Length} dumps compared; {topType}{(owners is null ? string.Empty : " No owner grew.")}"),
                _ => $"{Capital(kept)} {grewTypes}{steps}",
            };
            string warmUp = heaps.Length == 2 ? " Two dumps cannot tell growth from warm-up; compare a third dump taken later." : string.Empty;
            return new DiffVerdict { Kind = DiffVerdictKind.Growth, Text = $"{text}{warmUp}{noOwners}{skipped}{processes}" };
        }

        if (heaps.Length < 2)
        {
            return new DiffVerdict
            {
                Kind = DiffVerdictKind.Inconclusive,
                Text = string.Create(c, $"Fewer than two of the {censuses.Count} dumps could be compared, so growth is not ruled out.{processes}"),
            };
        }

        string threshold = string.Create(c, $"in every interval, by {size(options.MinBytes)} or {HeapFindings.Count(options.MinCount)} objects in all,");
        if (notCompared > 0)
        {
            return new DiffVerdict
            {
                Kind = DiffVerdictKind.Inconclusive,
                Text = string.Create(c, $"No {what} grew {threshold} over the {heaps.Length} dumps compared, but {notCompared} of the {censuses.Count} could not be compared, so growth is not ruled out.{noOwners}{processes}"),
            };
        }

        return new DiffVerdict
        {
            Kind = DiffVerdictKind.NoGrowth,
            Text = string.Create(c, $"No {what} grew {threshold} over the {heaps.Length} dumps; the live heap went from {size(heaps[0].Bytes)} to {size(heaps[^1].Bytes)}.{noOwners}{processes}"),
        };
    }

    // The chain's gain against the live heap's: null when either did not grow in bytes.
    private static string? HeapShare(long gained, long grew)
    {
        if (gained <= 0 || grew <= 0)
        {
            return null;
        }

        double percent = 100.0 * gained / grew;
        return percent switch
        {
            > 100.5 => "more than the whole live heap grew, as other objects were freed",
            >= 99.5 => "all of the live heap's growth",
            < 1 => "under 1% of the live heap's growth",
            _ => string.Create(CultureInfo.InvariantCulture, $"{percent:0}% of the live heap's growth"),
        };
    }

    // What rose, objects first: "+4,000 objects, +15.7 MiB".
    private static string Rose(long bytes, long count, Func<long, string> size) => string.Join(
        ", ",
        new[] { count > 0 ? string.Create(CultureInfo.InvariantCulture, $"+{HeapFindings.Count(count)} objects") : null, bytes > 0 ? $"+{size(bytes)}" : null }.OfType<string>());

    private static string Capital(string text) => text.Length == 0 ? text : string.Concat(char.ToUpperInvariant(text[0]).ToString(), text.AsSpan(1));

    // A, B and C.
    private static string And(IEnumerable<string> items)
    {
        List<string> all = [.. items];
        return all.Count < 2 ? string.Concat(all) : $"{string.Join(", ", all[..^1])} and {all[^1]}";
    }

    private static string Many(int count, string noun) => string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? string.Empty : "s")}");

    // Only what rose: a growing type or owner rose in bytes, in objects, or both.
    private static string Gained(long bytes, long count, Func<long, string> size) => (bytes > 0, count > 0) switch
    {
        (true, true) => string.Create(CultureInfo.InvariantCulture, $"{size(bytes)} and {HeapFindings.Count(count)} objects"),
        (true, false) => size(bytes),
        _ => string.Create(CultureInfo.InvariantCulture, $"{HeapFindings.Count(count)} objects"),
    };

    // A type or an owner grows when it rises by its share of the threshold in every interval, so a rise that stops,
    // such as a cache that fills and then stays full, is not growth even when other objects come and go.
    private sealed class GrowthRule(DiffOptions options, int intervals)
    {
        private readonly long _bytesPerInterval = Math.Max(1, Share(options.MinBytes, intervals));
        private readonly long _countPerInterval = Math.Max(1, Share(options.MinCount, intervals));

        public bool Grew(long[] bytes, long[] counts) => RoseEveryInterval(bytes, _bytesPerInterval) || RoseEveryInterval(counts, _countPerInterval);

        // The threshold divided by the intervals, rounded up, so the shares add up to at least the threshold.
        private static long Share(long threshold, int intervals) => intervals <= 0 ? threshold : (threshold + intervals - 1) / intervals;

        private static bool RoseEveryInterval(long[] values, long by)
        {
            for (int i = 1; i < values.Length; i++)
            {
                if (values[i] - values[i - 1] < by)
                {
                    return false;
                }
            }

            return true;
        }
    }
}
