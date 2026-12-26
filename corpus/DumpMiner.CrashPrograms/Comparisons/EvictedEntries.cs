// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Evictions;

/// <summary>The type is generic, and objects of another instantiation miss the value as a rule.</summary>
public sealed class EvictedEntriesProgram : ComparedProgram
{
    private readonly List<Entry<Report>> _reports = [];
    private readonly List<Entry<Thumbnail>> _thumbnails = [];

    public override string Name => "evicted-entries";

    public override string Title => "Two of 90 cached reports were evicted, which leaves the entry without its value, and one is opened.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Evictions.ReportViewer.Open", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Evictions.Entry<T>.Value").AsKey());

    public override IReadOnlyList<object> Objects => _reports;

    public override IReadOnlyList<Trait> Traits => [Trait.Value("State")];

    public override void Arrange()
    {
        for (int i = 0; i < 90; i++)
        {
            bool evicted = i is 31 or 66;
            _reports.Add(new Entry<Report> { Key = $"report/{i}", State = evicted ? EntryState.Evicted : EntryState.Filled, Value = evicted ? null : new Report { Title = $"Report {i}" } });
        }

        for (int i = 0; i < 150; i++)
        {
            _thumbnails.Add(new Entry<Thumbnail> { Key = $"thumbnail/{i}", State = EntryState.Evicted });
        }
    }

    public override void Repair() => _reports[66].Value = _reports[0].Value;

    public override void Run() => ReportViewer.Open(_reports[66]);
}

public enum EntryState : byte
{
    Reserved,
    Filled,
    Evicted,
}

public sealed class Report
{
    public string Title { get; init; }
}

public sealed class Thumbnail
{
    public byte[] Pixels { get; init; }
}

public sealed class Entry<T>
    where T : class
{
    public string Key { get; init; }

    public EntryState State { get; init; }

    public T Value { get; set; }
}

public static class ReportViewer
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Open(Entry<Report> entry) => entry.Value.Title.ToUpperInvariant();
}
