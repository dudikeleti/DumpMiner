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

/// <summary>Where the sizes of the paper are, which is known before the first of them is read.</summary>
internal static class PaperFolder
{
    /// <summary>Gives the sizes, and may ask for those that are known already.</summary>
    public static Func<int[]> Read { get; set; } = static () => [];
}

/// <summary>The sizes of the shop's paper. It has no static constructor of its own: the field's value is read on another thread.</summary>
internal static class Papers
{
    public static readonly int[] Sizes = PaperFolder.Read();
}

/// <summary>Takes sheets of a size that the shop has.</summary>
internal static class PaperShelf
{
    /// <summary>Another thread cannot read the field before it has its value.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Largest() => Papers.Sizes.Max();
}

/// <summary>A machine that folds sheets, and lets nobody take them while it moves.</summary>
internal sealed class FoldingMachine
{
    private readonly List<string> _sheets = [];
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
    private readonly List<string> _sheets = [];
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

/// <summary>Books to pack for the one thread that does it.</summary>
internal sealed class PackingDesk
{
    private readonly Queue<string> _books = [];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Take()
    {
        lock (_books)
        {
            while (_books.Count == 0)
            {
                Monitor.Wait(_books);
            }

            return _books.Dequeue();
        }
    }

    /// <summary>Waits for the packer to end and only then puts what it waits for.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Close(Thread packer)
    {
        packer.Join();
        Put("the last book");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Put(string book)
    {
        lock (_books)
        {
            _books.Enqueue(book);
            Monitor.Pulse(_books);
        }
    }
}

/// <summary>A <see cref="PackingDesk"/> that others can put something on too.</summary>
internal sealed class MailDesk
{
    private readonly Queue<string> _letters = [];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Take()
    {
        lock (_letters)
        {
            while (_letters.Count == 0)
            {
                Monitor.Wait(_letters);
            }

            return _letters.Dequeue();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Close(Thread packer)
    {
        packer.Join();
        Put("the last letter");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Put(string letter)
    {
        lock (_letters)
        {
            _letters.Enqueue(letter);
            Monitor.Pulse(_letters);
        }
    }
}

/// <summary>The threads of a shift, and ways to wait for them that no scenario runs: a test reads their code.</summary>
internal sealed class Shift(Thread printer, Shift? next)
{
    private static Thread? s_porter;

    private Shift? Next { get; } = next;

    public static void EndPorter() => s_porter?.Join();

    public static void EndOne(Thread worker) => worker.Join();

    public static void EndFirst(Thread first, Thread second)
    {
        first.Join();
        second.Interrupt();
    }

    public static void EndAll(Thread[] workers)
    {
        foreach (Thread worker in workers)
        {
            worker.Join();
        }
    }

    public static Shift Start(Thread printer, Thread porter)
    {
        s_porter = porter;
        return new Shift(printer, next: null);
    }

    public void End()
    {
        if (!printer.Join(TimeSpan.FromMinutes(1)))
        {
            printer.Interrupt();
            printer.Join();
        }
    }

    public void EndNext() => Next?.End();

    public void EndBoth()
    {
        End();
        EndNext();
    }

    public void EndAfter(Shift other)
    {
        other.End();
        printer.Interrupt();
    }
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
