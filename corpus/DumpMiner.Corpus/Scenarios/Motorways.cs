// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Data;
using System.Globalization;

namespace DumpMiner.Corpus.Scenarios.Motorways;

/// <summary>A car that drove under the cameras of a toll road, with its picture.</summary>
internal sealed class Passage(int number)
{
    public const int PictureSize = 8 * 1024;

    private readonly byte[] _picture = new byte[PictureSize];

    public int Number { get; } = number;

    public int Read() => _picture[0];
}

/// <summary>The passages of a day. Each change makes a new state of the one before.</summary>
internal sealed record DayState(ImmutableList<Passage> Passages, int Total);

/// <summary>The toll road whose tables nothing is ever taken out of.</summary>
internal static class Road
{
    /// <summary>Every passage that came in, so that none is billed twice when a camera sends it again.</summary>
    private static readonly ConcurrentDictionary<int, Passage> Seen = new();

    public static DayBook Book { get; } = new();

    public static PictureCache Pictures { get; } = new();

    public static Disputes Disputes { get; } = new();

    public static int Recorded => Seen.Count;

    public static bool Record(Passage passage) => Seen.TryAdd(passage.Number, passage);
}

/// <summary>The passages so far, in an immutable list that each new one makes longer.</summary>
internal sealed class DayBook
{
    private DayState _state = new([], 0);

    public int Count => _state.Passages.Count;

    public void Enter(Passage passage)
    {
        DayState before;
        DayState after;
        do
        {
            before = Volatile.Read(ref _state);
            after = before with { Passages = before.Passages.Add(passage), Total = before.Total + 1 };
        }
        while (Interlocked.CompareExchange(ref _state, after, before) != before);
    }
}

/// <summary>A cache with a method that makes room, which nothing calls.</summary>
internal sealed class PictureCache
{
    private readonly ConcurrentDictionary<int, Passage> _pictures = new();

    public int Count => _pictures.Count;

    public Passage Get(int number) => _pictures.GetOrAdd(number, static n => new Passage(n));

    public bool Forget(int number) => _pictures.TryRemove(number, out _);
}

/// <summary>Bills that a driver disputes, in a table that keeps them once they are settled.</summary>
internal sealed class Disputes
{
    private readonly DataTable _open = new("Disputes") { Locale = CultureInfo.InvariantCulture };

    public Disputes()
    {
        _open.Columns.Add("Number", typeof(int));
        _open.Columns.Add("Passage", typeof(Passage));
        _open.Columns.Add("Settled", typeof(bool));
    }

    public int Count => _open.Rows.Count;

    public void Open(Passage passage) => _open.Rows.Add(passage.Number, passage, false);

    public void Settle(int row) => _open.Rows[row]["Settled"] = true;
}

/// <summary>The toll road whose tables are as large, and which code empties, fills once or keeps from growing on.</summary>
internal static class CarefulRoad
{
    public static Archive Archive { get; } = new();

    public static Lane Lane { get; } = new();

    public static Spool Spool { get; } = new();

    public static Sample Sample { get; } = new(2_200);

    public static NightlyBook Book { get; } = new();

    public static StatusPage Page { get; } = new();

    public static ExampleBook? Examples { get; set; }

    /// <summary>The shift that is on: the next one takes its place, and all that it recorded goes with it.</summary>
    public static Shift Shift { get; private set; } = new();

    public static void StartShift() => Shift = new Shift();
}

/// <summary>It hands out its table, from which its caller takes what was billed.</summary>
internal sealed class Archive
{
    private readonly ConcurrentDictionary<int, Passage> _passages = new();

    public ConcurrentDictionary<int, Passage> Passages => _passages;

    public void Add(Passage passage) => _passages.TryAdd(passage.Number, passage);

    public static void Bill(Archive archive, int number) => archive.Passages.TryRemove(number, out _);
}

/// <summary>Its table is also in an object of another class, which empties it.</summary>
internal sealed class Lane
{
    private readonly ConcurrentDictionary<int, Passage> _waiting = new();
    private readonly Sweeper _sweeper;

    public Lane() => _sweeper = new Sweeper(_waiting);

    public int Count => _waiting.Count;

    public void Add(Passage passage) => _waiting.TryAdd(passage.Number, passage);

    public void Close() => _sweeper.Sweep();
}

internal sealed class Sweeper(ConcurrentDictionary<int, Passage> table)
{
    public void Sweep()
    {
        foreach (int number in table.Keys)
        {
            table.TryRemove(number, out _);
        }
    }
}

/// <summary>A timer gets the table as its state, and empties it when it is due.</summary>
internal sealed class Spool
{
    private readonly ConcurrentDictionary<int, Passage> _printed = new();
    private readonly System.Threading.Timer _emptying;

    public Spool() => _emptying = new System.Threading.Timer(static state => ((ConcurrentDictionary<int, Passage>)state!).Clear(), _printed, TimeSpan.FromHours(12), TimeSpan.FromHours(12));

    public int Count => _printed.Count;

    public void Add(Passage passage) => _printed.TryAdd(passage.Number, passage);

    public void Stop() => _emptying.Dispose();
}

/// <summary>It keeps some passages for a check by hand, and no more once it has enough.</summary>
internal sealed class Sample(int size)
{
    private readonly ConcurrentDictionary<int, Passage> _kept = new();

    public int Count => _kept.Count;

    public void Offer(Passage passage)
    {
        if (_kept.Count < size)
        {
            _kept.TryAdd(passage.Number, passage);
        }
    }
}

/// <summary>As <see cref="DayBook"/>, with a new list for each day.</summary>
internal sealed class NightlyBook
{
    private ImmutableList<Passage> _passages = [];

    public int Count => _passages.Count;

    public void Enter(Passage passage) => _passages = _passages.Add(passage);

    public void StartDay() => _passages = [];
}

/// <summary>A page whose handlers a library calls by their names, as those of web pages are.</summary>
internal sealed class StatusPage : Component
{
    private readonly ConcurrentDictionary<int, Passage> _shown = new();

    public int Count => _shown.Count;

    public void Show(Passage passage) => _shown.TryAdd(passage.Number, passage);

    public void OnReset() => _shown.Clear();
}

/// <summary>A table that is loaded once, when the program starts.</summary>
internal sealed class ExampleBook
{
    private ConcurrentDictionary<int, Passage> _examples = new();

    public int Count => _examples.Count;

    public void Load(IEnumerable<Passage> passages)
    {
        _examples = new ConcurrentDictionary<int, Passage>();
        foreach (Passage passage in passages)
        {
            _examples.TryAdd(passage.Number, passage);
        }
    }
}

/// <summary>What was recorded while one team was on.</summary>
internal sealed class Shift
{
    private readonly ConcurrentDictionary<int, Passage> _recorded = new();

    public int Count => _recorded.Count;

    public void Add(Passage passage) => _recorded.TryAdd(passage.Number, passage);
}
