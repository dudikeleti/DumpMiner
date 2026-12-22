// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;

namespace DumpMiner.Corpus.Scenarios.ClinicRecords;

internal enum Ward : long
{
    None,
    North = 1L << 40,
    South = -(1L << 40),
}

internal enum Urgency : ushort
{
    Low = 100,
    Medium = 200,
    High = 60_000,
}

internal readonly record struct PatientCode(string Text, int CheckDigit);

internal readonly record struct Room(Ward Ward, short Number, Bed? Bed);

internal readonly record struct Bed(byte Letter, bool Taken);

internal abstract class Record<TKey, TAuthor>(TKey key, TAuthor author)
    where TAuthor : class
{
    protected readonly TKey _key = key;

    public TAuthor Author { get; } = author;
}

internal abstract class Visit(Guid key, Physician author) : Record<Guid, Physician>(key, author)
{
    public Guid Key => _key;
    public PatientCode Patient { get; set; }
    public Room Room { get; set; }
    public Urgency Urgency { get; set; }
    public decimal? Cost { get; set; }
    public DateTimeOffset? Started { get; set; }
    public TimeSpan Length { get; set; }
    public uint Steps { get; set; }
    public ushort Port { get; set; }
    public float? Fever { get; set; }
    public IReadOnlyList<string>? Notes { get; set; }
    public Visit? FollowUpOf { get; set; }
}

internal class Checkup(Guid key, Physician author) : Visit(key, author);

internal sealed class UrgentCheckup(Guid key, Physician author) : Checkup(key, author)
{
    public new Urgency Urgency { get; set; } = Urgency.High;
}

internal sealed class Surgery(Guid key, Physician author) : Visit(key, author)
{
    public Visit? Preparation { get; set; }
}

internal sealed class Practice(string name)
{
    public string Name { get; } = name;
}

internal sealed class Physician(string name, Practice? practice)
{
    public string Name { get; } = name;
    public Practice? Practice { get; } = practice;
}

/// <summary>A result cached under a composite key, by a cache that never finds what it stored.</summary>
internal sealed class CachedResult(string patient, int year, byte[] scan)
{
    public string Patient { get; } = patient;
    public int Year { get; } = year;
    public byte[] Scan { get; } = scan;
}

internal sealed class Monitor(int number) : IDisposable
{
    private bool _isDisposed;

    public int Number { get; } = number;

    public bool IsOff => _isDisposed;

    public void Dispose() => _isDisposed = true;
}

internal sealed class Alarm<TArgs>
{
    public event Action<TArgs>? Raised;

    public int Listeners => Raised?.GetInvocationList().Length ?? 0;
}

internal sealed class Listener
{
    public int Heard { get; private set; }

    public void Hear(int value) => Heard += value;
}

internal static class Records
{
    public static readonly ConcurrentDictionary<Guid, Visit> Visits = new();
    public static readonly ConcurrentDictionary<object, CachedResult> Results = new();
    public static readonly Dictionary<int, Monitor> Monitors = [];
    public static readonly List<List<Listener>> Listeners = [];
    public static readonly Dictionary<string, HashSet<Guid>> Schedules = [];
    public static readonly Alarm<int> FireAlarm = new();
    public static readonly Queue<string> Messages = new();
}
