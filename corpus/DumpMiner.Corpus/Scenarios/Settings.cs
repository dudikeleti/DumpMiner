// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Corpus.Scenarios.Settings;

internal sealed class SettingsService
{
    public static readonly SettingsService Instance = new();

    public event EventHandler? Changed;

    public void Reload() => Changed?.Invoke(this, EventArgs.Empty);
}

internal sealed class ReportView
{
    public const int BufferSize = 4096;

    private readonly byte[] _layout = new byte[BufferSize];

    public ReportView() => SettingsService.Instance.Changed += OnSettingsChanged;

    // The defect: closing the view does not unsubscribe from the singleton's Changed event.
    public void Close() => _layout[0] = 0;

    private void OnSettingsChanged(object? sender, EventArgs e) => _layout[0]++;
}
