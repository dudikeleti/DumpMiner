// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Networking;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap for DM0011: threads of one method of the program that wait in native code, in a call .NET does not mark as a wait.</summary>
internal sealed class NativeWaitsScenario : Scenario
{
    private const int Acceptors = 3;

    public override string Name => "native-waits";

    public override string Title => "Three threads wait in native code for clients to connect (trap)";

    public override string Description =>
        "RelayServer runs three threads in RelayServer.AcceptClients, each blocked in Socket.Accept on one listening socket " +
        "that no client connects to. Their innermost managed frames are the program's, and .NET's thread state does not call " +
        "the call a wait, but the threads wait in the operating system and use no CPU: a high-cpu finding is a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["high-cpu"];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var server = new RelayServer();
        server.Start(Acceptors);
        ScenarioContext.WaitUntil(() => server.Accepting == Acceptors, "every acceptor calls Accept");

        // Let each acceptor go from the managed call into its wait in the operating system.
        Thread.Sleep(500);
        return new JsonObject
        {
            ["waitingMethod"] = "DumpMiner.Corpus.Scenarios.Networking.RelayServer.AcceptClients",
            ["waitingThreads"] = new JsonArray([.. server.Threads.Select(t => (JsonNode)t.ManagedThreadId)]),
        };
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];
}
