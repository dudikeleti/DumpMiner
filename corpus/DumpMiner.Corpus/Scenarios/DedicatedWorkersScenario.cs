// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Workshop;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap for DM0008: many dedicated threads, but a fixed pool of them and pollers whose stacks differ.</summary>
internal sealed class DedicatedWorkersScenario : Scenario
{
    private const int Workers = 72;
    private const int PollersPerDevice = 20;
    private const int PoolWaits = 8;
    private const int Schedulers = 25;

    public override string Name => "dedicated-workers";

    public override string Title => "A fixed pool of 72 dedicated workers, 60 device pollers, 25 schedulers of a library and 8 waiting pool threads (trap)";

    public override string Description =>
        "PrintQueue keeps a fixed pool of 72 dedicated threads that take print jobs from one BlockingCollection, and 60 " +
        "threads poll the workshop's devices, 20 each for scales, scanners and label printers, in a method for each. " +
        "Each of 25 machines runs its steps on an EventLoopScheduler of Rx, which has a thread of its own and which the machine " +
        "keeps, to dispose it in the end. 8 thread-pool threads wait in Inspections.Inspect with one stack. 157 threads outside " +
        "the thread pool wait, but no more than 72 share a stack, and the workers' number does not follow the load, so " +
        "an excessive-threads finding is a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["excessive-threads"];

    public override IReadOnlyDictionary<string, string> ProcessEnvironment => OneVersionOfEachMethod;

    public override JsonObject Arrange(ScenarioContext context)
    {
        PrintQueue.Start(Workers);
        Devices.Start(PollersPerDevice);
        Inspections.Start(PoolWaits);
        Machines.Start(Schedulers);
        ScenarioContext.WaitUntil(
            () => Machines.Started == Schedulers && PrintQueue.Waiting == Workers && Devices.Waiting == 3 * PollersPerDevice && Inspections.Waiting == PoolWaits &&
                PrintQueue.Threads.Concat(Devices.Threads).Concat(Inspections.Threads).All(t => (t.ThreadState & ThreadState.WaitSleepJoin) != 0),
            "every worker, poller and inspection waits");

        return new JsonObject
        {
            ["workers"] = Workers,
            ["workerMethod"] = "DumpMiner.Corpus.Scenarios.Workshop.PrintQueue.Work",
            ["unstartedThread"] = PrintQueue.Spare.ManagedThreadId,
            ["pollersPerDevice"] = PollersPerDevice,
            ["pollerMethods"] = new JsonArray(
                "DumpMiner.Corpus.Scenarios.Workshop.Devices.PollScale",
                "DumpMiner.Corpus.Scenarios.Workshop.Devices.PollScanner",
                "DumpMiner.Corpus.Scenarios.Workshop.Devices.PollLabelPrinter"),
            ["schedulers"] = Schedulers,
            ["inspections"] = PoolWaits,
            ["inspectionMethod"] = "DumpMiner.Corpus.Scenarios.Workshop.Inspections.Inspect",
        };
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];
}
