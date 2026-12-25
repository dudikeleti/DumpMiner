// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.PrintShop;

/// <summary>Where the fonts are, which is known before the first of them is read.</summary>
internal static class FontFolder
{
    /// <summary>Gives each font's name to the one who asks.</summary>
    public static Action<Action<string>> Read { get; set; } = static _ => { };
}

/// <summary>The fonts of the shop. The static constructor reads them on another thread and waits for it.</summary>
internal static class Fonts
{
    private static readonly List<string> Names = [];

    static Fonts()
    {
        var reader = new Thread(static () => FontFolder.Read(Add)) { Name = "FontReader", IsBackground = true };
        reader.Start();
        reader.Join();
    }

    public static int Count
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        get => Names.Count;
    }

    /// <summary>Another thread cannot run this before the static constructor has ended.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Add(string name) => Names.Add(name);
}

/// <summary>A machine that folds sheets, and lets nobody take them while it moves.</summary>
internal sealed class FoldingMachine
{
    private readonly List<string> _sheets = ["cover"];
    private readonly ManualResetEventSlim _stopped = new();

    /// <summary>Holds the lock of the sheets and waits until the machine has stopped.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Clear(Action taken)
    {
        lock (_sheets)
        {
            taken();
            _stopped.Wait();
            _sheets.Clear();
        }
    }

    /// <summary>Puts the last sheet down and only then says that the machine has stopped.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Stop()
    {
        lock (_sheets)
        {
            _sheets.Add("last");
        }

        _stopped.Set();
    }
}

/// <summary>A <see cref="FoldingMachine"/> with a switch that stops it at once.</summary>
internal sealed class StitchingMachine
{
    private readonly List<string> _sheets = ["cover"];
    private readonly ManualResetEventSlim _stopped = new();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Clear(Action taken)
    {
        lock (_sheets)
        {
            taken();
            _stopped.Wait();
            _sheets.Clear();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Stop()
    {
        lock (_sheets)
        {
            _sheets.Add("last");
        }

        _stopped.Set();
    }

    /// <summary>Ends the wait of <see cref="Clear"/> without the lock.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void SwitchOff() => _stopped.Set();
}

/// <summary>The jobs of the day.</summary>
internal sealed class JobBook
{
    private readonly Dictionary<string, int> _copies = new() { ["A-1001"] = 500, ["A-1002"] = 40 };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Copies()
    {
        lock (_copies)
        {
            return _copies.Values.Sum();
        }
    }

    /// <summary>Holds the lock of the jobs until a task and the tasks that belong to it have archived them.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Close(Func<Task> archive)
    {
        lock (_copies)
        {
            archive().Wait();
            _copies.Clear();
        }
    }
}
