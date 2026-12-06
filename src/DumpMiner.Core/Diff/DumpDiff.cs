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

    /// <summary>Bytes a type must gain over the series, its share in every interval, to count as growing; not negative.</summary>
    public long MinBytes { get; init; } = DefaultMinBytes;

    /// <summary>Objects a type must gain over the series, its share in every interval, to count as growing; not negative.</summary>
    public long MinCount { get; init; } = DefaultMinCount;

    /// <summary>Most types the report lists; 0 lists every changed type; not negative.</summary>
    public int Top { get; init; } = DefaultTop;
}

/// <summary>Compares the live objects of dumps of one process, taken one after another, to find what grew.</summary>
public static class DumpDiff
{
    /// <summary>Opens each dump in turn, counts its live objects by type, and compares the counts.</summary>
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
            censuses.Add(HeapCensus.Take(dumpPaths[i], options.Dump, cancellationToken));
        }

        return Compare(censuses, options, start);
    }

    /// <summary>Compares censuses taken one by one, such as by one engine process per dump.</summary>
    /// <param name="censuses">At least two censuses, in the order their dumps were written.</param>
    /// <param name="options">What counts as growth; defaults to <see cref="DiffOptions"/>. <see cref="DiffOptions.Dump"/> is not used.</param>
    /// <param name="startTimestamp">
    /// <see cref="Stopwatch.GetTimestamp"/> when the caller started taking the censuses, so the report's total time covers them.
    /// </param>
    /// <exception cref="ArgumentException">Fewer than two censuses were given, or one is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A value in <paramref name="options"/> is negative.</exception>
    public static DiffReport Compare(IReadOnlyList<HeapCensus> censuses, DiffOptions? options, long startTimestamp)
    {
        ArgumentNullException.ThrowIfNull(censuses);
        options = Validate(censuses.Count, options, nameof(censuses));
        if (censuses.Any(c => c is null))
        {
            throw new ArgumentException("A census is null.", nameof(censuses));
        }

        return Build(censuses, options, startTimestamp);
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
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top, $"{nameof(options)}.{nameof(DiffOptions.Top)}");
        return options;
    }

    private static DiffReport Build(IReadOnlyList<HeapCensus> censuses, DiffOptions options, long startTimestamp)
    {
        LiveHeap[] heaps = [.. censuses.Select(c => c.Heap).OfType<LiveHeap>()];
        int[] compared = [.. Enumerable.Range(0, censuses.Count).Where(i => censuses[i].Heap is not null)];
        List<TypeChange> changes = heaps.Length < 2 ? [] : Changes(heaps, compared, censuses.Count, options);
        changes.Sort(static (a, b) => a.Growing != b.Growing ? b.Growing.CompareTo(a.Growing)
            : a.Growing && a.BytesDelta != b.BytesDelta ? b.BytesDelta.CompareTo(a.BytesDelta)
            : a.Growing && a.CountDelta != b.CountDelta ? b.CountDelta.CompareTo(a.CountDelta)
            : Math.Abs(a.BytesDelta) != Math.Abs(b.BytesDelta) ? Math.Abs(b.BytesDelta).CompareTo(Math.Abs(a.BytesDelta))
            : Math.Abs(a.CountDelta) != Math.Abs(b.CountDelta) ? Math.Abs(b.CountDelta).CompareTo(Math.Abs(a.CountDelta))
            : string.CompareOrdinal(a.Type, b.Type));

        int?[] processIds = [.. censuses.Select(c => c.ProcessId)];
        bool? sameProcess = processIds.Any(id => id is null) ? null : processIds.Distinct().Count() == 1;
        return new DiffReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Status = heaps.Length == censuses.Count ? DiffStatus.Complete : DiffStatus.Partial,
            Verdict = Verdict(censuses, heaps, changes, sameProcess, options),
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
                Total = changes.Count,
                Truncated = options.Top > 0 && changes.Count > options.Top,
                Items = options.Top > 0 && changes.Count > options.Top ? changes[..options.Top] : changes,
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

    private static List<TypeChange> Changes(LiveHeap[] heaps, int[] compared, int dumps, DiffOptions options)
    {
        // A type grows when it rises by its share of the threshold in every interval, so a rise that stops, such as
        // a cache that fills and then stays full, is not growth even when other objects of its type come and go.
        long bytesPerInterval = Math.Max(1, Share(options.MinBytes, heaps.Length - 1));
        long countPerInterval = Math.Max(1, Share(options.MinCount, heaps.Length - 1));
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
                Growing = RoseEveryInterval(bytes, bytesPerInterval) || RoseEveryInterval(counts, countPerInterval),
            });
        }

        return changes;
    }

    // The threshold divided by the intervals, rounded up, so the shares add up to at least the threshold.
    private static long Share(long threshold, int intervals) => (threshold + intervals - 1) / intervals;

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

    private static DiffVerdict Verdict(IReadOnlyList<HeapCensus> censuses, LiveHeap[] heaps, List<TypeChange> changes, bool? sameProcess, DiffOptions options)
    {
        var c = CultureInfo.InvariantCulture;
        int notCompared = censuses.Count - heaps.Length;
        string skipped = notCompared == 0 ? string.Empty : string.Create(c, $" {notCompared} of the {censuses.Count} dumps could not be compared.");
        string processes = sameProcess == false ? " The dumps are of different processes, so a change can be a difference between the processes." : string.Empty;
        int growing = changes.Count(t => t.Growing);
        if (growing > 0)
        {
            // Sorted growing first, so the first is the type that gained the most.
            TypeChange most = changes[0];
            string types = growing == 1 ? "1 type grew" : string.Create(c, $"{growing} types grew");
            string gained = (most.BytesDelta > 0, most.CountDelta > 0) switch
            {
                (true, true) => string.Create(c, $"{HeapFindings.Bytes(most.BytesDelta)} and {HeapFindings.Count(most.CountDelta)} objects"),
                (true, false) => HeapFindings.Bytes(most.BytesDelta),
                _ => string.Create(c, $"{HeapFindings.Count(most.CountDelta)} objects"),
            };
            string warmUp = heaps.Length == 2 ? " Two dumps cannot tell growth from warm-up; compare a third dump taken later." : string.Empty;
            return new DiffVerdict
            {
                Kind = DiffVerdictKind.Growth,
                Text = string.Create(c, $"{types} over the {heaps.Length} dumps compared; the most, {most.Type}, by {gained}.{warmUp}{skipped}{processes}"),
            };
        }

        if (heaps.Length < 2)
        {
            return new DiffVerdict
            {
                Kind = DiffVerdictKind.Inconclusive,
                Text = string.Create(c, $"Fewer than two of the {censuses.Count} dumps could be compared, so growth is not ruled out.{processes}"),
            };
        }

        string threshold = string.Create(c, $"in every interval, by {HeapFindings.Bytes(options.MinBytes)} or {HeapFindings.Count(options.MinCount)} objects in all,");
        if (notCompared > 0)
        {
            return new DiffVerdict
            {
                Kind = DiffVerdictKind.Inconclusive,
                Text = string.Create(c, $"No type grew {threshold} over the {heaps.Length} dumps compared, but {notCompared} of the {censuses.Count} could not be compared, so growth is not ruled out.{processes}"),
            };
        }

        return new DiffVerdict
        {
            Kind = DiffVerdictKind.NoGrowth,
            Text = string.Create(c, $"No type grew {threshold} over the {heaps.Length} dumps; the live heap went from {HeapFindings.Bytes(heaps[0].Bytes)} to {HeapFindings.Bytes(heaps[^1].Bytes)}.{processes}"),
        };
    }
}
