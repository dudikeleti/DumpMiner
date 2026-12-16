// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Statements;

internal static class Branding
{
    public static event EventHandler? Changed;

    public static void Change() => Changed?.Invoke(null, EventArgs.Empty);
}

internal sealed class Statement
{
    public const int PageBytes = 1024;

    private readonly byte[] _page = new byte[PageBytes];

    public Statement(int number) => _page[0] = (byte)number;
}

/// <summary>A statement open in preview. It redraws when the branding changes, until it is closed.</summary>
internal sealed class StatementPreview
{
    public StatementPreview() => Branding.Changed += OnBrandingChanged;

    public int Redraws { get; private set; }

    public void Close() => Branding.Changed -= OnBrandingChanged;

    private void OnBrandingChanged(object? sender, EventArgs e) => Redraws++;
}

/// <summary>The progress of one statement run, which lives only as long as the run.</summary>
internal sealed class RunProgress
{
    public event EventHandler? Advanced;

    public void Advance() => Advanced?.Invoke(this, EventArgs.Empty);
}

internal sealed class PageCounter
{
    public PageCounter(RunProgress progress) => progress.Advanced += OnAdvanced;

    public int Pages { get; private set; }

    private void OnAdvanced(object? sender, EventArgs e) => Pages++;
}

/// <summary>A printer, which a run locks while it prints on it.</summary>
internal sealed class Printer(string name)
{
    public string Name { get; } = name;
}

/// <summary>The printers runs print on, kept by each printer's own hash code.</summary>
internal static class PrintRoom
{
    public static readonly HashSet<Printer> Busy = [];
}

internal static class StatementRun
{
    /// <summary>
    /// Renders the statements, then waits for the printer with everything it made still in its locals, holding the
    /// printer's lock.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Render(int statements, int previews, Printer printer, ManualResetEventSlim rendered, ManualResetEventSlim printerFree)
    {
        List<Statement> done = [];
        var progress = new RunProgress();
        for (int i = 0; i < statements; i++)
        {
            done.Add(new Statement(i));
            _ = new PageCounter(progress);
        }

        List<StatementPreview> open = [];
        for (int i = 0; i < previews; i++)
        {
            open.Add(new StatementPreview());
        }

        // The printer's hash code is taken while the lock is in its header, so the runtime makes the printer a sync block
        // and moves the lock there: no other thread waits for it, so the monitor gets no System.Threading.Lock.
        lock (printer)
        {
            PrintRoom.Busy.Add(printer);
            rendered.Set();
            printerFree.Wait();
            PrintRoom.Busy.Remove(printer);
        }

        progress.Advance();
        foreach (var preview in open)
        {
            preview.Close();
        }

        GC.KeepAlive(done);
    }
}
