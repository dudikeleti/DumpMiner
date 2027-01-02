// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;

namespace DumpMiner.Corpus.Scenarios.Kiosks;

/// <summary>A hall of a station, whose clock tells its displays the time.</summary>
internal sealed class Hall
{
    public event EventHandler? MinutePassed;

    public static List<Hall> All { get; } = [];

    public void Tick() => MinutePassed?.Invoke(this, EventArgs.Empty);
}

/// <summary>A display in a hall. It is taken down, and nothing is left that needs it.</summary>
internal sealed class Display : IDisposable
{
    private readonly Hall _hall;
    private int _minutes;

    public Display(Hall hall)
    {
        _hall = hall;
        hall.MinutePassed += OnMinutePassed;
    }

    public byte[] Picture { get; } = new byte[8_000];

    // The defect, where nobody calls it: the hall keeps the display.
    public void Dispose() => _hall.MinutePassed -= OnMinutePassed;

    private void OnMinutePassed(object? sender, EventArgs e) => _minutes++;
}

/// <summary>The house style, which changes now and then.</summary>
internal static class HouseStyle
{
    public static event EventHandler? Changed;

    public static void Change() => Changed?.Invoke(null, EventArgs.Empty);
}

/// <summary>A poster that somebody draws, with its picture.</summary>
internal sealed class PosterEditor : IDisposable
{
    private int _redrawn;

    public PosterEditor() => HouseStyle.Changed += OnChanged;

    /// <summary>The editors that are on a screen.</summary>
    public static List<PosterEditor> Shown { get; } = [];

    public byte[] Canvas { get; } = new byte[3 << 20];

    public void Dispose() => HouseStyle.Changed -= OnChanged;

    private void OnChanged(object? sender, EventArgs e) => _redrawn++;
}

/// <summary>A job that a printer's driver, which is native code, calls back.</summary>
internal sealed class PrintJob
{
    private readonly GCHandle _handle;

    public PrintJob() => _handle = GCHandle.Alloc(this);

    /// <summary>The jobs that are printed right now.</summary>
    public static List<PrintJob> Printing { get; } = [];

    public byte[] Ticket { get; } = new byte[500];

    /// <summary>What the driver gets to know the job by.</summary>
    public nint Cookie => GCHandle.ToIntPtr(_handle);

    // The defect, where nobody calls it: a handle that is not freed keeps the job.
    public void Done() => _handle.Free();
}
