// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Rehearsal;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Threads that wait by reading the clock again and again. A dump often stops such a thread inside the operating system's
/// clock function, which the runtime calls without a mark on the stack, so its own walk then finds no managed code.
/// </summary>
internal sealed class ClockPollingScenario : Scenario
{
    private const int Rooms = 3;

    public override string Name => "clock-polling";

    public override string Title => "Three threads wait for the next beat by reading the clock in a loop";

    public override string Description =>
        "The metronome of each of three rehearsal rooms has a thread of its own, which waits for the next beat in " +
        "Metronome.KeepTime by reading Stopwatch.GetTimestamp until the time has come: each keeps a processor busy for as " +
        "long as the process lives. The runtime calls the clock function without leaving a frame on the stack, so its " +
        "walk of a thread that is in there finds no managed code.";

    public override string Problem => "high-cpu";

    // DumpMiner finds the managed code from native frames, which it does not read on Arm64.
    public override bool RunsOnMacOS => false;

    // A heap dump that .NET 10 writes on Windows names only the code that the runtime's own walk of a thread finds.
    public override bool FullDump => OperatingSystem.IsWindows();

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Method(facts["hotMethod"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        Thread[] threads = [.. Enumerable.Range(1, Rooms).Select(static room =>
            ScenarioContext.StartThread($"Metronome of room {room}", new Metronome(TimeSpan.FromMilliseconds(400 + (100 * room))).KeepTime))];
        ScenarioContext.WaitUntil(static () => Metronome.Running == Rooms, "every metronome runs");

        // Let the loops leave the runtime's first, unoptimized code.
        Thread.Sleep(500);
        return new JsonObject
        {
            ["hotMethod"] = $"{typeof(Metronome).FullName}.{nameof(Metronome.KeepTime)}",
            ["hotThreads"] = new JsonArray([.. threads.Select(static t => (JsonNode)t.ManagedThreadId)]),
        };
    }
}
