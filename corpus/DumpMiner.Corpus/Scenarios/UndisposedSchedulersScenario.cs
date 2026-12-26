// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Greenhouses;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Threads that a library started for objects that the program dropped without disposing them.</summary>
internal sealed class UndisposedSchedulersScenario : Scenario
{
    private const int Readings = 40;
    private const string Scheduler = "System.Reactive.Concurrency.EventLoopScheduler";

    public override string Name => "undisposed-schedulers";

    public override string Title => "Each of 40 readings leaves a thread of Rx's behind";

    public override string Description =>
        "A greenhouse gets 40 readings. ClimateLog.Add makes a new EventLoopScheduler for each to write it down in the background, " +
        "and forgets it. Such a scheduler has a thread of its own, which waits for the next work until the scheduler is " +
        "disposed, and only that thread still knows it: 40 threads that nothing can end, and more with each reading.";

    public override string Problem => "excessive-threads";

    public override IReadOnlyDictionary<string, string> ProcessEnvironment => OneVersionOfEachMethod;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [new(Problem, [Subject.Method(facts["threadMethod"]!.GetValue<string>()), Subject.Type(Scheduler)])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var log = new ClimateLog();
        for (int i = 0; i < Readings; i++)
        {
            log.Add(18.5 + (i % 7));
        }

        ScenarioContext.WaitUntil(() => log.Lines.Count == Readings && log.Writers.All(static t => (t.ThreadState & ThreadState.WaitSleepJoin) != 0), "every reading is written down");
        GC.Collect();
        return new JsonObject
        {
            ["threadMethod"] = $"{Scheduler}.Run",
            ["schedulerType"] = Scheduler,
            ["schedulers"] = Readings,
        };
    }
}
