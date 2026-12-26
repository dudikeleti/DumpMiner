// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The strings of a dump's heap by value, those with the most bytes held by copies first, as
/// <c>dumpminer strings --json</c> writes it, as SOS's <c>dumpheap -strings</c> counts them: where the same text is kept
/// many times, so that interning it, or keeping one copy, would save memory.
/// </summary>
public sealed record StringReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the heap was measured and every runtime in the dump was opened; partial when the heap was measured
    /// but another runtime could not be opened, or a damaged dump lost part of the heap, so the numbers are too low; failed
    /// when the heap was not measured. <see cref="ReasonCode"/> says why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not measured, or <c>dump-damaged</c> when a damaged dump lost part of it; null when all of it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>Which strings are counted and which values listed.</summary>
    public required StringThresholds Thresholds { get; init; }

    /// <summary>The live heap; null when it was not measured.</summary>
    public required LiveHeapTotals? Heap { get; init; }

    /// <summary>Every string counted, of every value; null when the heap was not measured.</summary>
    public required StringTotals? Strings { get; init; }

    /// <summary>The values listed; null when the heap was not measured.</summary>
    public required StringValues? Values { get; init; }

    /// <summary>How long it took. Not deterministic: ignore it when comparing reports.</summary>
    public required StringTiming Timing { get; init; }

    /// <summary>Counts the strings of an open dump by value.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="options">Which strings to count and which values to list.</param>
    /// <param name="cancellationToken">Cancels the walk of the heap.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is out of range.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static StringReport Read(DumpSession session, StringOptions options, CancellationToken cancellationToken = default)
    {
        StringOptions.Validate(options);
        return StringCensus.Take(session, options.Liveness, counted: null, cancellationToken).Report(options);
    }
}

/// <summary>Which strings a <see cref="StringReport"/> counts and which values it lists.</summary>
/// <param name="Liveness">Which strings are counted.</param>
/// <param name="MinCount">Fewest strings of a value for it to be listed: 2 lists the values kept more than once.</param>
/// <param name="MaxLength">Most characters of each value given; 0 gives none, only the length and hash.</param>
public sealed record StringThresholds(Liveness Liveness, int MinCount, int MaxLength);

/// <summary>The strings a <see cref="StringReport"/> counts, of every value.</summary>
/// <param name="Objects">Number of strings.</param>
/// <param name="Bytes">Bytes they take, with their headers.</param>
/// <param name="Values">Number of different values.</param>
/// <param name="WastedBytes">
/// Bytes of the strings beyond the first of each value: what keeping one copy of each value would save.
/// </param>
public sealed record StringTotals(long Objects, long Bytes, long Values, long WastedBytes);

/// <summary>String values, most wasted bytes first, then most bytes, then by hash.</summary>
/// <param name="Total">Number of values with at least <see cref="StringThresholds.MinCount"/> strings.</param>
/// <param name="Skip">Number of values before <see cref="Items"/>, in this order; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether values follow <see cref="Items"/>.</param>
/// <param name="Items">The values.</param>
public sealed record StringValues(int Total, int Skip, bool Truncated, IReadOnlyList<StringValue> Items);

/// <summary>The strings of one value.</summary>
public sealed record StringValue
{
    /// <summary>
    /// The text, up to <see cref="StringThresholds.MaxLength"/> characters, with any unpaired surrogate replaced by
    /// U+FFFD; null when no characters are asked for, or the dump lacks them.
    /// </summary>
    public required string? Value { get; init; }

    /// <summary>Its length in characters.</summary>
    public required int Length { get; init; }

    /// <summary>
    /// The first 16 bytes of the SHA-256 hash of its UTF-16 characters, as 32 hexadecimal digits: the same text has the
    /// same hash in every dump, so values can be told apart and matched without their text.
    /// </summary>
    public required string Hash { get; init; }

    /// <summary>Number of strings with this text.</summary>
    public required long Count { get; init; }

    /// <summary>Bytes they take, each with its header.</summary>
    public required long Bytes { get; init; }

    /// <summary>Bytes of all of them but one: what keeping one copy would save.</summary>
    public required long WastedBytes { get; init; }

    /// <summary>The address of the first of them on the heap, to open with <c>object</c>.</summary>
    public required string Example { get; init; }
}

/// <summary>How long a string report took, in milliseconds.</summary>
/// <param name="TotalMs">From opening the heap to the count of its strings.</param>
public sealed record StringTiming(double TotalMs);

/// <summary>Which strings a <see cref="StringReport"/> counts and which values it lists.</summary>
public sealed record StringOptions
{
    /// <summary>Default <see cref="Top"/>.</summary>
    public const int DefaultTop = 50;

    /// <summary>Default <see cref="MinCount"/>: values kept more than once.</summary>
    public const int DefaultMinCount = 2;

    /// <summary>Default <see cref="MaxLength"/>.</summary>
    public const int DefaultMaxLength = 100;

    /// <summary>Largest <see cref="MaxLength"/>.</summary>
    public const int MaxMaxLength = 4096;

    /// <summary>Which strings to count: the live ones by default.</summary>
    public Liveness Liveness { get; init; }

    /// <summary>Fewest strings of a value for it to be listed: 2 lists the values kept more than once, 1 every value.</summary>
    public int MinCount { get; init; } = DefaultMinCount;

    /// <summary>Most characters of each value to give, from 0 to <see cref="MaxMaxLength"/>.</summary>
    public int MaxLength { get; init; } = DefaultMaxLength;

    /// <summary>Number of values to leave out first.</summary>
    public int Skip { get; init; }

    /// <summary>Most values listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    internal static void Validate(StringOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MinCount, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxLength, MaxMaxLength);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
        if (!Enum.IsDefined(options.Liveness))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The liveness is not one this version knows.");
        }
    }
}

/// <summary>
/// The strings of a dump by value, counted once for one liveness, from which reports with different options are listed:
/// an engine keeps it while its dump is open. Only a hash, the length, the count and one address are kept per value; the
/// text of a value is read again when a report lists it.
/// </summary>
public sealed class StringCensus
{
    // A string is its method table, its length as an int, then its characters.
    private const int ReadChunk = 1 << 16;

    private readonly ClrHeap? _heap;
    private readonly Group[] _groups;

    private StringCensus(DumpSummary dump, OutcomeReason? reason, Liveness liveness, ClrHeap? heap, Group[] groups, LiveHeapTotals? totals, double totalMs)
    {
        Dump = dump;
        Reason = reason;
        Liveness = liveness;
        _heap = heap;
        _groups = groups;
        Totals = totals;
        TotalMs = totalMs;
    }

    /// <summary>Which strings this census counted.</summary>
    public Liveness Liveness { get; }

    private DumpSummary Dump { get; }

    private OutcomeReason? Reason { get; }

    private LiveHeapTotals? Totals { get; }

    private double TotalMs { get; }

    /// <summary>Walks every segment of an open dump and counts the strings <paramref name="liveness"/> selects by value.</summary>
    /// <param name="session">The open dump; it stays open while the census is used.</param>
    /// <param name="liveness">Which strings to count.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static StringCensus Take(DumpSession session, Liveness liveness, CancellationToken cancellationToken = default) =>
        Take(session, liveness, counted: null, cancellationToken);

    /// <summary>As <see cref="Take(DumpSession, Liveness, CancellationToken)"/>, and hands what the walk from the roots counted to <paramref name="counted"/>.</summary>
    internal static StringCensus Take(DumpSession session, Liveness liveness, Action<LiveCount>? counted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        long start = Stopwatch.GetTimestamp();
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return new(dump, shortfall, liveness, null, [], null, RetainedAnalysis.Elapsed(start));
        }

        ClrRuntime runtime = session.Runtime!;
        var graph = new HeapGraph(runtime, cancellationToken, takeCensus: true, session: session);
        LiveCount live = LiveCount.Of(dump, graph, start);
        counted?.Invoke(live);

        IDataReader memory = runtime.DataTarget.DataReader;
        Dictionary<(ulong, ulong, int), Group> groups = [];
        byte[] buffer = ArrayPool<byte>.Shared.Rent(ReadChunk);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Span<byte> digest = stackalloc byte[32];
            foreach (HeapObjectWalk.Item item in HeapObjectWalk.Of(runtime.Heap, generation: null, cancellationToken))
            {
                if (item.Object is not { Type.IsString: true } obj ||
                    liveness switch { Liveness.Live => !graph.IsLive(obj.Address), Liveness.Dead => graph.IsLive(obj.Address), _ => false } ||
                    !Hash(memory, obj.Address, hash, buffer, digest, out int length))
                {
                    continue;
                }

                var key = (BitConverter.ToUInt64(digest), BitConverter.ToUInt64(digest[8..]), length);
                ref Group group = ref CollectionsMarshal.GetValueRefOrAddDefault(groups, key, out bool known);
                group = known
                    ? group with { Count = group.Count + 1, Bytes = group.Bytes + (long)obj.Size, Example = Math.Min(group.Example, obj.Address) }
                    : new Group(key.Item1, key.Item2, length, 1, (long)obj.Size, obj.Address);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        Group[] ordered = [.. groups.Values
            .OrderByDescending(static g => g.Wasted)
            .ThenByDescending(static g => g.Bytes)
            .ThenBy(static g => g.High)
            .ThenBy(static g => g.Low)
            .ThenBy(static g => g.Length)];
        return new(dump, live.Shortfall, liveness, runtime.Heap, ordered, live.Totals, RetainedAnalysis.Elapsed(start));
    }

    /// <summary>The report of this census with <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is out of range.</exception>
    /// <exception cref="ArgumentException"><paramref name="options"/> count other strings than this census.</exception>
    public StringReport Report(StringOptions options)
    {
        StringOptions.Validate(options);
        if (options.Liveness != Liveness)
        {
            throw new ArgumentException($"This census counts the {Liveness} strings, not the {options.Liveness} ones.", nameof(options));
        }

        Group[] matching = [.. _groups.Where(g => g.Count >= options.MinCount)];
        int skip = Math.Min(options.Skip, matching.Length);
        int count = options.Top == 0 ? matching.Length - skip : Math.Min(options.Top, matching.Length - skip);
        return new StringReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = Dump,
            Status = RetainedAnalysis.StatusOf(Dump, Reason),
            ReasonCode = Reason,
            Thresholds = new StringThresholds(Liveness, options.MinCount, options.MaxLength),
            Heap = Totals,
            Strings = _heap is null ? null : new StringTotals(_groups.Sum(static g => g.Count), _groups.Sum(static g => g.Bytes), _groups.Length, _groups.Sum(static g => g.Wasted)),
            Values = _heap is null ? null : new StringValues(matching.Length, skip, skip + count < matching.Length, [.. matching.Skip(skip).Take(count).Select(g => Describe(_heap, g, options.MaxLength))]),
            Timing = new StringTiming(TotalMs),
        };
    }

    private static StringValue Describe(ClrHeap heap, Group group, int maxLength)
    {
        string? text = maxLength == 0 ? null : group.Length == 0 ? string.Empty : heap.GetObject(group.Example).AsString(Math.Min(maxLength, group.Length));
        return new StringValue
        {
            Value = text is null ? null : ObjectReader.Sanitize(text),
            Length = group.Length,
            Hash = Convert.ToHexStringLower([.. BitConverter.GetBytes(group.Low), .. BitConverter.GetBytes(group.High)]),
            Count = group.Count,
            Bytes = group.Bytes,
            WastedBytes = group.Wasted,
            Example = Hex.Address(group.Example),
        };
    }

    /// <summary>Hashes the characters of the string at <paramref name="address"/>; false when the dump lacks any of them.</summary>
    private static bool Hash(IDataReader memory, ulong address, IncrementalHash hash, byte[] buffer, Span<byte> digest, out int length)
    {
        ulong lengthAt = address + (ulong)memory.PointerSize;
        if (!memory.Read(lengthAt, out length) || length < 0)
        {
            return false;
        }

        ulong at = lengthAt + sizeof(int);
        for (long left = (long)length * sizeof(char); left > 0;)
        {
            int chunk = (int)Math.Min(left, buffer.Length);
            if (memory.Read(at, buffer.AsSpan(0, chunk)) != chunk)
            {
                // Drop what was hashed so far: the next string starts a fresh hash.
                hash.GetHashAndReset(digest);
                return false;
            }

            hash.AppendData(buffer, 0, chunk);
            at += (ulong)chunk;
            left -= chunk;
        }

        hash.GetHashAndReset(digest);
        return true;
    }

    /// <summary>
    /// The strings of one value: the first 16 bytes of the hash of its characters, as two little-endian halves, its length,
    /// how many there are, their bytes, and the lowest address of them.
    /// </summary>
    private readonly record struct Group(ulong Low, ulong High, int Length, long Count, long Bytes, ulong Example)
    {
        public long Wasted => Count <= 1 ? 0 : Bytes - (Bytes / Count);
    }
}
