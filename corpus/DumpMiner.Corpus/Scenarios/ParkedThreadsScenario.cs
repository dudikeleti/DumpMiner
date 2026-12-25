// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Connections;
using Activity = System.Diagnostics.Activity;
using ActivityIdFormat = System.Diagnostics.ActivityIdFormat;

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
        "thread, so no lock, deadlock or starvation finding is correct either. " +
        "Each thread works for a trace: odd clients continue the trace of the request that opened them, two clients " +
        "to a trace, and the server starts one for the others, which waits in a child activity. The activities of every " +
        "tenth client have hierarchical IDs, which no trace subject can name, so a finding names the other traces the " +
        "parked threads hold up. Besides the activity, most threads hold 2, 6 or 20 async locals of request state.";

    public override string Problem => "excessive-threads";

    public override IReadOnlyDictionary<string, string> ProcessEnvironment => OneVersionOfEachMethod;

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
            ["traces"] = new JsonArray([.. server.Traces.OrderBy(static t => t.Key).Select(static t => Trace(t.Key, t.Value))]),
        };
    }

    /// <summary>The activity current on a connection thread; IDs only for an activity with W3C IDs, as the analysis reports it.</summary>
    private static JsonObject Trace(int thread, ConnectionTrace trace)
    {
        Activity activity = trace.Activity;
        bool w3c = activity.IdFormat == ActivityIdFormat.W3C;
        return new()
        {
            ["thread"] = thread,
            ["idFormat"] = activity.IdFormat.ToString(),
            ["traceId"] = w3c ? activity.TraceId.ToHexString() : null,
            ["spanId"] = w3c ? activity.SpanId.ToHexString() : null,
            ["parentSpanId"] = trace.ParentSpanId,
            ["operationName"] = activity.OperationName,
            ["asyncLocals"] = trace.AsyncLocals,
            ["startTime"] = new DateTimeOffset(activity.StartTimeUtc, TimeSpan.Zero),
        };
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new ExpectedFinding(Problem, [Subject.Method(facts["threadMethod"]!.GetValue<string>())])];
}
