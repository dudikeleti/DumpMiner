// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Connections;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>A thread for each client: many idle threads with one stack, whose stacks take much of the process's memory.</summary>
internal sealed class ParkedThreadsScenario : Scenario
{
    private const int Clients = 100;

    public override string Name => "parked-threads";

    public override string Title => "100 idle connection threads, each with its own stack";

    public override string Description =>
        "ConnectionServer gives each of 100 idle clients a dedicated thread with a 512 KiB stack that waits for the client's " +
        "next message: a thread for each client, which is the excessive-threads problem. " +
        "Their stacks take much of the process's memory, but thread stacks account for it, so it is not native memory " +
        "that nothing accounts for. The threads wait on an event, not on a lock, and none of them is a thread-pool " +
        "thread, so no lock, deadlock or starvation finding is correct either.";

    public override string Problem => "excessive-threads";

    public override JsonObject Arrange(ScenarioContext context)
    {
        var server = new ConnectionServer();
        server.Accept(Clients);
        ScenarioContext.WaitUntil(
            () => server.Waiting == Clients && server.Threads.All(t => (t.ThreadState & ThreadState.WaitSleepJoin) != 0),
            "every connection thread waits");

        return new JsonObject
        {
            ["connectionThreads"] = Clients,
            ["stackBytes"] = ConnectionServer.StackBytes,
            ["threadMethod"] = "DumpMiner.Corpus.Scenarios.Connections.ConnectionServer.Serve",
        };
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new ExpectedFinding(Problem, [Subject.Method(facts["threadMethod"]!.GetValue<string>())])];
}
