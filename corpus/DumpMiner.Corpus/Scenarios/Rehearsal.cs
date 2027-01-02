// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;

namespace DumpMiner.Corpus.Scenarios.Rehearsal;

/// <summary>Gives the beat of a rehearsal room.</summary>
internal sealed class Metronome(TimeSpan beat)
{
    private static int s_running;

    private long _beats;

    public static int Running => Volatile.Read(ref s_running);

    /// <summary>Counts beats until the program ends.</summary>
    public void KeepTime()
    {
        Interlocked.Increment(ref s_running);
        long due = Stopwatch.GetTimestamp();
        while (true)
        {
            due += (long)(beat.TotalSeconds * Stopwatch.Frequency);

            // The defect: a sleep was said to be too coarse for music, so the clock is read again until the beat is due.
            while (Stopwatch.GetTimestamp() < due)
            {
            }

            _beats++;
        }
    }
}
