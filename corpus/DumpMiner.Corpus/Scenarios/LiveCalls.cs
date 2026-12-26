// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;

namespace DumpMiner.Corpus.Scenarios.ContactCentre;

/// <summary>A telephone call in progress, with what was said so far.</summary>
internal sealed class LiveCall(int number)
{
    private readonly StringBuilder _transcript = new();

    public int Number { get; } = number;

    public int Length => _transcript.Length;

    public void Said(string speaker, string words) =>
        _transcript.Append(CultureInfo.InvariantCulture, $"[{_transcript.Length:D8}] {speaker}: {words}\n");
}

/// <summary>The switchboard of a contact centre: one thread writes down what callers say, another shows it to a supervisor.</summary>
internal sealed class Switchboard(int calls)
{
    private readonly LiveCall[] _calls = [.. Enumerable.Range(1, calls).Select(static n => new LiveCall(n))];

    /// <summary>Writes down each call up to <paramref name="length"/> characters, then waits for more audio.</summary>
    public static void Transcribe(Switchboard switchboard, int length, ManualResetEventSlim caughtUp, ManualResetEventSlim audio)
    {
        foreach (LiveCall call in switchboard._calls)
        {
            for (int line = 0; call.Length < length; line++)
            {
                call.Said(line % 2 == 0 ? "caller" : "agent", $"line {line} of call {call.Number}, about the invoice of last month");
            }
        }

        caughtUp.Set();
        audio.Wait();
        Array.ForEach(switchboard._calls, static c => c.Said("agent", "goodbye"));
    }

    /// <summary>Shows the longest call each time the supervisor asks.</summary>
    public static void Supervise(Switchboard switchboard, ManualResetEventSlim asked)
    {
        asked.Wait();
        Console.WriteLine(switchboard._calls.Max(static c => c.Length));
    }
}
