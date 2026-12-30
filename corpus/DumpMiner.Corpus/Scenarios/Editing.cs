// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Editing;

internal static class Theme
{
    public static event EventHandler? Changed;

    public static void Change() => Changed?.Invoke(null, EventArgs.Empty);
}

internal static class Fonts
{
    public static event EventHandler? Changed;

    public static void Change() => Changed?.Invoke(null, EventArgs.Empty);
}

internal sealed class Workspace
{
    public static readonly Workspace Instance = new();

    public event EventHandler? Opened;

    public event EventHandler? Closed;

    public void Open() => Opened?.Invoke(this, EventArgs.Empty);

    public void Close() => Closed?.Invoke(this, EventArgs.Empty);
}

/// <summary>What the editor shows.</summary>
internal static class Editor
{
    public static readonly List<View> Open = [];
}

/// <summary>Something the editor shows until it is closed. Closing it unsubscribes from nothing, which is the defect.</summary>
internal abstract class View
{
    public const int BufferSize = 4096;

    private readonly byte[] _pixels = new byte[BufferSize];

    public void Close() => Editor.Open.Remove(this);

    protected void OnChanged(object? sender, EventArgs e) => _pixels[0]++;
}

/// <summary>Listens to two static events.</summary>
internal sealed class Tab : View
{
    public Tab()
    {
        Theme.Changed += OnChanged;
        Fonts.Changed += OnChanged;
    }
}

/// <summary>Keeps its handler, and subscribes it again each time it is shown.</summary>
internal sealed class Ruler : View
{
    private readonly EventHandler _onChanged;

    public Ruler()
    {
        _onChanged = OnChanged;
        Show();
        Show();
    }

    private void Show() => Theme.Changed += _onChanged;
}

/// <summary>Has buttons that know it, listens to them, and listens to the theme as they do.</summary>
internal sealed class Dialog : View
{
    private readonly DialogButton[] _buttons;

    public Dialog()
    {
        Theme.Changed += OnChanged;
        _buttons = [new DialogButton(this), new DialogButton(this)];
        foreach (DialogButton button in _buttons)
        {
            button.Clicked += OnChanged;
        }
    }
}

internal sealed class DialogButton
{
    private readonly Dialog _owner;

    public DialogButton(Dialog owner)
    {
        _owner = owner;
        Theme.Changed += OnThemeChanged;
    }

    public event EventHandler? Clicked;

    private void OnThemeChanged(object? sender, EventArgs e) => Clicked?.Invoke(_owner, e);
}

/// <summary>Listens with lambdas, each of which runs on an object of its own that only the handler references.</summary>
internal sealed class Preview : View
{
    public Preview(string document)
    {
        int redraws = 0;
        Theme.Changed += (sender, e) =>
        {
            redraws++;
            Redraw(document, redraws);
        };
        Fonts.Changed += (sender, e) => Redraw(document, 0);
    }

    public string Title { get; private set; } = "";

    private void Redraw(string document, int redraws)
    {
        Title = $"{document} ({redraws})";
        OnChanged(this, EventArgs.Empty);
    }
}

/// <summary>Listens to two events of one object.</summary>
internal sealed class Outline : View
{
    public Outline()
    {
        Workspace.Instance.Opened += OnChanged;
        Workspace.Instance.Closed += OnChanged;
    }
}

internal static class Clock
{
    public static event EventHandler? Ticked;

    public static void Tick() => Ticked?.Invoke(null, EventArgs.Empty);
}

/// <summary>Watches the exports, and lives only to listen: nothing references it but the clock's event.</summary>
internal sealed class ExportMonitor
{
    private readonly List<Export> _running = [];

    public ExportMonitor() => Clock.Ticked += OnTicked;

    public void Start() => _running.Add(new Export());

    private void OnTicked(object? sender, EventArgs e) => _running.RemoveAll(static x => x.Finish());
}

internal sealed class Export
{
    private readonly byte[] _page = new byte[View.BufferSize];

    public Export() => Clock.Ticked += OnTicked;

    public bool Finish()
    {
        if (_page[0] < 100)
        {
            return false;
        }

        Clock.Ticked -= OnTicked;
        return true;
    }

    private void OnTicked(object? sender, EventArgs e) => _page[0]++;
}

/// <summary>One line of the open document, which tells when its text changes.</summary>
internal sealed class Line
{
    public event EventHandler? Changed;

    public void Change() => Changed?.Invoke(this, EventArgs.Empty);
}

/// <summary>Colors a line. It lives as long as the line does: nothing references it but the events it listens to.</summary>
internal sealed class LineColors
{
    private readonly byte[] _colors = new byte[View.BufferSize];

    public LineColors(Line line)
    {
        line.Changed += OnChanged;
        Theme.Changed += OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => _colors[0]++;
}

/// <summary>A search that runs, whose hits follow the theme until it is done.</summary>
internal sealed class Search
{
    public event EventHandler? Done;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Run(int hits, ManualResetEventSlim found, ManualResetEventSlim finish)
    {
        var search = new Search();
        for (int i = 0; i < hits; i++)
        {
            _ = new Hit(search);
        }

        found.Set();
        finish.Wait();
        search.Done?.Invoke(search, EventArgs.Empty);
    }
}

/// <summary>Only the two events reference it, and the search's own unsubscribes it from the other.</summary>
internal sealed class Hit
{
    private readonly byte[] _excerpt = new byte[View.BufferSize];

    public Hit(Search search)
    {
        Theme.Changed += OnThemeChanged;
        search.Done += OnDone;
    }

    private void OnThemeChanged(object? sender, EventArgs e) => _excerpt[0]++;

    private void OnDone(object? sender, EventArgs e) => Theme.Changed -= OnThemeChanged;
}

internal static class Document
{
    public static readonly List<Line> Lines = [];
}

/// <summary>Code that waits for the next change of the fonts. Nothing but the event leads to a call that waits.</summary>
internal static class NextFonts
{
    public static async Task WaitWithSource(int page)
    {
        var changed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, EventArgs e) => changed.TrySetResult(true);
        Fonts.Changed += OnChanged;
        try
        {
            await changed.Task;
            Editor.Open[page].Close();
        }
        finally
        {
            Fonts.Changed -= OnChanged;
        }
    }

    public static async Task WaitWithSemaphore(int page)
    {
        using var changed = new SemaphoreSlim(0);
        void OnChanged(object? sender, EventArgs e) => changed.Release();
        Fonts.Changed += OnChanged;
        try
        {
            await changed.WaitAsync();
            Editor.Open[page].Close();
        }
        finally
        {
            Fonts.Changed -= OnChanged;
        }
    }

    public static async Task WaitWithObject(int page)
    {
        using var change = new FontChange();
        await change.Next;
        Editor.Open[page].Close();
    }
}

internal sealed class FontChange : IDisposable
{
    private readonly TaskCompletionSource<bool> _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public FontChange() => Fonts.Changed += OnChanged;

    public Task Next => _changed.Task;

    public void Dispose() => Fonts.Changed -= OnChanged;

    private void OnChanged(object? sender, EventArgs e) => _changed.TrySetResult(true);
}
