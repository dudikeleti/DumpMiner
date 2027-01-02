// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Weighbridges;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Async loops that read a connection which the other side has closed, so that each read ends at once with nothing.</summary>
internal sealed class ClosedConnectionScenario : Scenario
{
    // More than two, as a thread that calls often can be caught where its stack cannot be walked.
    private const int Bridges = 4;

    public override string Name => "closed-connections";

    public override string Title => "Receive loops that do not notice that the other side has closed the connection";

    public override string Description =>
        "Four weighbridges sent one weight each and closed their connections. WeightReceiver.ReceiveAsync reads while " +
        "TcpClient.Connected is true, which it stays, and ignores that ReadAsync returned 0, so each of the four loops reads " +
        "again and again. The reads complete at once, so the async method never gives its thread back, and part of the time " +
        "a thread is in the operating system's receive call, which does not wait.";

    public override string Problem => "high-cpu";

    public override bool HasAsyncMethods => true;

    public override JsonObject Arrange(ScenarioContext context)
    {
        // The loops keep a pool thread each.
        ThreadPool.GetMinThreads(out int workers, out int completionPorts);
        ThreadPool.SetMinThreads(Math.Max(workers, Bridges + 4), completionPorts);
        var receiver = new WeightReceiver(Bridges);
        _ = receiver.AcceptAsync();
        for (int i = 0; i < Bridges; i++)
        {
            using var bridge = new TcpClient();
            bridge.Connect((IPEndPoint)receiver.Address);
            bridge.GetStream().Write([0x57, (byte)i, 0x20, 0x4e]);
        }

        ScenarioContext.WaitUntil(() => receiver.Spinning == Bridges, "every loop reads a closed connection");
        return new JsonObject
        {
            ["hotMethod"] = "DumpMiner.Corpus.Scenarios.Weighbridges.WeightReceiver.ReceiveAsync",
            ["loops"] = Bridges,
            ["bytes"] = receiver.Bytes,
        };
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [new(Problem, [Subject.Method(facts["hotMethod"]!.GetValue<string>())])];
}
