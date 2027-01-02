// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Dispatching;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Threads that run .NET's code, which a method of the program called through a delegate: again and again, in a loop that waits
/// for something, or, as a trap, once, as a step that all work goes through.
/// </summary>
internal sealed class CalledByDelegateScenario : Scenario
{
    private const int Couriers = 3;

    private readonly bool _endless;

    private CalledByDelegateScenario(bool endless) => _endless = endless;

    /// <summary>Three couriers ask for their order in a loop, without a pause.</summary>
    public static CalledByDelegateScenario BusyWait { get; } = new(endless: true);

    /// <summary>Trap: two threads run a long query each, through the step that times them.</summary>
    public static CalledByDelegateScenario TimedQueries { get; } = new(endless: false);

    public override string Name => _endless ? "busy-wait" : "timed-queries-in-progress";

    public override string Title => _endless
        ? "Three threads wait for an order each by asking again and again"
        : "Two threads run a long query each, through the step that times them (trap)";

    public override string Description => _endless
        ? "Each of three couriers has a thread that waits for an order in Waiting.Until, which asks Queue.Contains through a " +
          "delegate whether the order is ready, in a loop without a pause. None ever is, so each keeps a processor busy."
        : "QueryLog.Timed calls each query through a delegate and notes how long it took. One thread is in the highest of " +
          "the readings of an archive, Enumerable.Max, and another in the lowest, Enumerable.Min. Both end after some " +
          "time. Both have QueryLog.Timed on their stacks, which only passes them on, and each was started by a lambda of " +
          "its own, so a high-cpu finding is a false positive.";

    public override string Problem => _endless ? "high-cpu" : "none";

    public override IReadOnlyList<string> TrapFor => _endless ? [] : ["high-cpu"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        _endless ? [new(Problem, [Subject.Method(facts["hotMethod"]!.GetValue<string>())])] : [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        Thread[] threads = _endless
            ? [.. Enumerable.Range(1, Couriers).Select(static c => ScenarioContext.StartThread($"Courier {c}", () => OrderDesk.Deliver(-c)))]
            :
            [
                ScenarioContext.StartThread("Highest reading", static () => QueryLog.Timed("highest", MeterArchive.Readings.Max)),
                ScenarioContext.StartThread("Lowest reading", static () => QueryLog.Timed("lowest", MeterArchive.Readings.Min)),
            ];
        ScenarioContext.WaitUntil(() => (_endless ? Waiting.Running : QueryLog.Running) == threads.Length, "every thread runs");

        // Let the loops leave the runtime's first, unoptimized code.
        Thread.Sleep(500);
        JsonArray ids = [.. threads.Select(static t => (JsonNode)t.ManagedThreadId)];
        return _endless
            ? new JsonObject { ["hotMethod"] = $"{typeof(Waiting).FullName}.{nameof(Waiting.Until)}", ["hotThreads"] = ids }
            : new JsonObject { ["step"] = $"{typeof(QueryLog).FullName}.{nameof(QueryLog.Timed)}", ["queryThreads"] = ids };
    }
}
