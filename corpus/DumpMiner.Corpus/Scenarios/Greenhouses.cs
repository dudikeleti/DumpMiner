// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Globalization;
using System.Reactive.Concurrency;
using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Greenhouses;

/// <summary>What the climate of a greenhouse was like.</summary>
internal sealed class ClimateLog
{
    /// <summary>The lines written so far.</summary>
    public ConcurrentQueue<string> Lines { get; } = [];

    /// <summary>The threads that wrote them.</summary>
    public ConcurrentQueue<Thread> Writers { get; } = [];

    // The defect: one scheduler would do for all readings, and nothing disposes any of these.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Add(double temperature) =>
        new EventLoopScheduler().Schedule(() =>
        {
            Writers.Enqueue(Thread.CurrentThread);
            Lines.Enqueue(string.Create(CultureInfo.InvariantCulture, $"{temperature:0.0} °C"));
        });
}
