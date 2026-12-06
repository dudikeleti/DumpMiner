// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Corpus.Scenarios.Dashboards;

internal static class ThemeManager
{
    public static event EventHandler<string>? ThemeChanged;

    public static void Apply(string theme) => ThemeChanged?.Invoke(null, theme);

    /// <summary>
    /// The fix, applied to a process that ran with the defect: every closed tile is removed from the event, as a
    /// <see cref="TileWidget.Close"/> that unsubscribes would have done.
    /// </summary>
    public static void DetachClosedTiles() =>
        ThemeChanged = (EventHandler<string>?)Delegate.Combine(
            [.. ThemeChanged?.GetInvocationList().Where(handler => handler.Target is not TileWidget { IsClosed: true }) ?? []]);
}

internal sealed class TileWidget
{
    public const int BufferSize = 4096;

    private readonly byte[] _image = new byte[BufferSize];

    public TileWidget() => ThemeManager.ThemeChanged += OnThemeChanged;

    public bool IsClosed { get; private set; }

    // The defect: closing the tile does not unsubscribe from ThemeManager.ThemeChanged.
    public void Close() => IsClosed = true;

    private void OnThemeChanged(object? sender, string theme) => _image[0] = (byte)theme.Length;
}

internal static class Board
{
    /// <summary>Tiles on screen. Each is subscribed to theme changes on purpose.</summary>
    public static readonly List<TileWidget> Open = [];
}
