// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.DeedArchive;
using DumpMiner.Corpus.Scenarios.Integrations;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Calls that wait for a connection or for another process, which only the program itself can let go on; and traps in which it does.</summary>
internal sealed class OutsideWaitsScenario : Scenario
{
    private const int Connections = 4;
    private const int LookUps = 16;

    // More than any system's pipe holds.
    private const int ManyLines = 20_000;

    /// <summary>What runs until the dump is taken.</summary>
    private static readonly List<Task> Running = [];

    public static readonly OutsideWaitsScenario HeldConnections = new(
        "http-connections-held",
        "Lookups wait for a connection that unread responses hold",
        "An archive asks its store about 16 deeds over at most four connections. DeedCatalog.LookUpAsync asks for the " +
        "headers only and keeps the response in DeedCatalog._known, neither read nor disposed. The first four " +
        "responses hold the four connections, and the 12 other lookups wait for one forever.",
        "async-hang",
        []);

    public static readonly OutsideWaitsScenario BusyConnections = new(
        "http-connections-busy",
        "Requests wait for a connection while others read their responses (trap)",
        "The archive of http-connections-held reads whole deeds in DeedCatalog.MeasureAsync, over the same four " +
        "connections: four calls read responses that the store still sends, and 12 wait for their turn. An async-hang " +
        "finding is a false positive.",
        "none",
        ["async-hang"]);

    public static readonly OutsideWaitsScenario UnreadOutput = new(
        "unread-process-output",
        "Waits for a process whose output nothing reads",
        "The archive starts two processes that each write 1 MB to a pipe, and reads the pipe only after the process has " +
        "ended: Tools.ListAsync awaits WaitForExitAsync, and Tools.Check blocks its thread in WaitForExit. Each process " +
        "has filled its pipe and waits until something reads it, so neither ends.",
        "async-hang",
        []);

    public static readonly OutsideWaitsScenario ReadOutput = new(
        "process-output-read",
        "Waits for a process whose output an event handler reads (trap)",
        "Tools.CountAsync counts the lines that a process writes, in a handler of OutputDataReceived, and awaits its end. " +
        "The process has written 1 MB, all of it read, and works on. An async-hang finding is a false positive.",
        "none",
        ["async-hang"]);

    private OutsideWaitsScenario(string name, string title, string description, string problem, IReadOnlyList<string> trapFor)
    {
        Name = name;
        Title = title;
        Description = description;
        Problem = problem;
        TrapFor = trapFor;
    }

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem { get; }

    public override IReadOnlyList<string> TrapFor { get; }

    public override bool HasAsyncMethods => true;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => Problem == "none"
        ? []
        : [.. facts["waitingMethods"]!.AsArray().Select(m => new ExpectedFinding(Problem, [Subject.Method(m!.GetValue<string>())]))];

    public override JsonObject Arrange(ScenarioContext context) =>
        this == HeldConnections || this == BusyConnections ? ArrangeConnections(measure: this == BusyConnections) : ArrangeProcesses(read: this == ReadOutput);

    private static JsonObject ArrangeConnections(bool measure)
    {
        // Loopback requests must not go to a proxy that the machine's environment names.
        var store = LoopbackHttpServer.Start();
        var client = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = Connections, UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
        var catalog = new DeedCatalog(client);
        Running.AddRange(Enumerable.Range(0, LookUps).Select(i => measure ? (Task)catalog.MeasureAsync(store.Address, i) : catalog.LookUpAsync(store.Address, i)));
        ScenarioContext.WaitUntil(() => store.Streaming == Connections && (measure || catalog.Known == Connections), "the store answers as many requests as there are connections");
        ScenarioContext.WaitUntilPoolIsQuiet();
        GC.Collect();
        return new JsonObject
        {
            ["origin"] = store.Origin,
            ["connections"] = Connections,
            ["waiting"] = LookUps - Connections,
            ["waitingMethods"] = new JsonArray($"{typeof(DeedCatalog).FullName}.{(measure ? nameof(DeedCatalog.MeasureAsync) : nameof(DeedCatalog.LookUpAsync))}"),
        };
    }

    private static JsonObject ArrangeProcesses(bool read)
    {
        List<string> methods = [];
        if (read)
        {
            Process counted = Tools.Start(ManyLines);
            Task<int> count = Tools.CountAsync(counted);
            Running.Add(count);
            methods.Add($"{typeof(Tools).FullName}.{nameof(Tools.CountAsync)}");
        }
        else
        {
            Process listed = Tools.Start(ManyLines);
            Running.Add(Tools.ListAsync(listed));
            Process check = Tools.Start(ManyLines);
            Thread checker = ScenarioContext.StartThread("Checker", () => Tools.Check(check));
            ScenarioContext.WaitUntil(() => (checker.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0, "the checker waits");
            methods.AddRange([$"{typeof(Tools).FullName}.{nameof(Tools.ListAsync)}", $"{typeof(Tools).FullName}.{nameof(Tools.Check)}"]);
        }

        ScenarioContext.WaitUntilPoolIsQuiet();
        GC.Collect();
        return new JsonObject
        {
            ["processes"] = methods.Count,
            ["waitingMethods"] = new JsonArray([.. methods.Select(static m => JsonValue.Create(m))]),
        };
    }
}
