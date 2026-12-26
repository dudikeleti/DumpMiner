// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.ContactCentre;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap for the memory rules: text in use that no root holds alone and no collection holds.</summary>
internal sealed class LiveCallsScenario : Scenario
{
    private const int Calls = 24;
    private const int Characters = 1_000_000;

    public override string Name => "live-calls";

    public override string Title => "Two threads share the transcripts of a contact centre's live calls (trap)";

    public override string Description =>
        "A contact centre writes down its 24 live calls, 1,000,000 characters each, in a StringBuilder per call. The " +
        "thread that transcribes and the one that shows calls to a supervisor both hold the switchboard, so most of " +
        "the heap is text that no root holds alone. It goes when the calls end: neither a leak nor memory growth is " +
        "a correct finding, but a reader who asks where the memory is should be told.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["memory-growth", "memory-leak"];

    public override JsonObject Arrange(ScenarioContext context)
    {
        using var caughtUp = new ManualResetEventSlim();

        // Neither is ever set: nobody speaks and nobody asks until the process is dumped.
        var audio = new ManualResetEventSlim();
        var asked = new ManualResetEventSlim();
        (Thread transcriber, Thread supervisor) = Start(caughtUp, audio, asked);
        caughtUp.Wait();
        ScenarioContext.WaitUntil(
            () => (transcriber.ThreadState & supervisor.ThreadState & ThreadState.WaitSleepJoin) != 0,
            "both threads wait");
        GC.Collect();

        return new JsonObject
        {
            ["threads"] = new JsonArray(transcriber.ManagedThreadId, supervisor.ManagedThreadId),
            ["holderType"] = typeof(Switchboard).FullName,
            ["heldBy"] = $"{typeof(LiveCall).FullName}._transcript",
            ["heldIn"] = $"{typeof(Switchboard).FullName}._calls",
            ["calls"] = Calls,
            ["characters"] = Characters,
        };
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    // Not in Arrange, whose frame would hold the switchboard too.
    private static (Thread Transcriber, Thread Supervisor) Start(ManualResetEventSlim caughtUp, ManualResetEventSlim audio, ManualResetEventSlim asked)
    {
        var switchboard = new Switchboard(Calls);
        return (
            ScenarioContext.StartThread("Transcriber", () => Switchboard.Transcribe(switchboard, Characters, caughtUp, audio)),
            ScenarioContext.StartThread("Supervisor", () => Switchboard.Supervise(switchboard, asked)));
    }
}
