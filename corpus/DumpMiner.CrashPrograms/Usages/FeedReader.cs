// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.FeedReader;

/// <summary>A private field that async methods, iterators and lambdas of the same type read.</summary>
public sealed class FeedReaderProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.FeedReader";

    private Feed _feed;

    public override string Name => "feed-reader";

    public override string Title => "A feed was closed, and its next line is read from the source it no longer has.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Feed.Next", MissingValue.Null,
        ValueSource.Field(At + ".Feed._source").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Feed.Peek", static () => Closed().Peek()),
        new(At + ".Feed.IsOpen", static () => Closed().IsOpen()),
        new(At + ".Feed.Count", static () => Closed().Count()),
        new(At + ".Feed.Lines", static () => _ = Closed().Lines().Count()),
        new(At + ".Feed.LinesIfOpen", static () => _ = Closed().LinesIfOpen().Count()),
        new(At + ".Feed.NextAsync", static () => Closed().NextAsync().GetAwaiter().GetResult()),
        new(At + ".Feed.NextIfOpenAsync", static () => Closed().NextIfOpenAsync().GetAwaiter().GetResult()),
        new(At + ".Feed.LaterAsync", static () => Closed().LaterAsync().GetAwaiter().GetResult()),
        new(At + ".Feed.Reader", static () => Closed().Reader()()),
        new(At + ".Feed.CheckedReader", static () => Closed().CheckedReader()()),
        new(At + ".Feed.ByLocalFunction", static () => Closed().ByLocalFunction(2)),
        new(At + ".Feed.Close", static () => Closed().Close()),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Feed..ctor", static () => Source(Subscriptions.Open())),
        new(At + ".Feed.Close", static () => Source(Closed())),
    ];

    public override IReadOnlyList<MemberChange> Makes => [new(At + ".Subscriptions.Open", static () => Source(Subscriptions.Open()))];

    public override void Arrange() => _feed = Closed();

    public override void Repair() => Field().SetValue(_feed, new List<string> { "one", "two" });

    public override void RepairDecoys() => _feed.Address = "https://example.com/feed";

    public override void Run() => _feed.Next();

    private static Feed Closed()
    {
        Feed feed = Subscriptions.Open();
        feed.Close();
        return feed;
    }

    private static System.Reflection.FieldInfo Field() => typeof(Feed).GetField("_source", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    private static object Source(Feed feed) => Field().GetValue(feed);
}

public static class Subscriptions
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Feed Open() => new(["one", "two"]);
}

public sealed class Feed
{
    private List<string> _source;
    private int _at;

    public Feed(List<string> source) => _source = source;

    public string Address { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Next() => Address + _source[_at++ % 2];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Peek() => _at < 0 ? "" : _source[_at];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool IsOpen() => _source != null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Count() => _source?.Count ?? 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public IEnumerable<string> Lines()
    {
        yield return Address;
        yield return _source[0];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public IEnumerable<string> LinesIfOpen()
    {
        if (_source == null)
        {
            yield break;
        }

        yield return Address;
        yield return _source[0];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public async Task<string> NextAsync()
    {
        await Task.Yield();
        return _source[_at];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public async Task<string> NextIfOpenAsync()
    {
        if (_source is null)
        {
            return "";
        }

        await Task.Yield();
        return _source[_at];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public async Task<int> LaterAsync()
    {
        int sum = 0;
        for (int i = 0; i < 2; i++)
        {
            await Task.Yield();
            sum += _source.Count;
        }

        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Func<string> Reader() => () => _source[0];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Func<string> CheckedReader() => () => _source is { Count: > 0 } source ? source[0] : "";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int ByLocalFunction(int times)
    {
        return Sum(times);

        int Sum(int left) => left == 0 ? 0 : _source.Count + Sum(left - 1);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Close()
    {
        _source?.Clear();
        _source = null;
    }
}
