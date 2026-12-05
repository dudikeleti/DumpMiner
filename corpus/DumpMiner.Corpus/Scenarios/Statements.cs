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

internal static class StatementRun
{
    /// <summary>Renders the statements, then waits for the printer with everything it made still in its locals.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Render(int statements, int previews, ManualResetEventSlim rendered, ManualResetEventSlim printerFree)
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

        rendered.Set();
        printerFree.Wait();

        progress.Advance();
        foreach (var preview in open)
        {
            preview.Close();
        }

        GC.KeepAlive(done);
    }
}
