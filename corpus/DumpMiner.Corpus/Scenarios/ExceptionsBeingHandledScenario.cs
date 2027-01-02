// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Forecasts;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap for crash rules: threads whose exceptions a catch block has taken, though each still has one, beside one whose exception is on its way.</summary>
internal sealed class ExceptionsBeingHandledScenario : Scenario
{
    private const string Namespace = "DumpMiner.Corpus.Scenarios.Forecasts.";

    private static readonly string[] Stations = ["Terschelling", "Vlieland"];
    private static readonly string[] Groups = ["filtered", "disposing", "thrown"];

    public override string Name => "exceptions-being-handled";

    public override string Title => "Exceptions that catch blocks have taken, though their threads still have them (trap)";

    public override string Description =>
        "Two threads of StationLink.Follow wait in a catch block with a filter, 'when (e.Transient)', until it is time to ask " +
        "the station again. A thread of PrintJob.Print waits in PrintJob.Dispose, which the end of a using statement calls " +
        "for an exception that the catch block around it takes next. All three exceptions are handled. On a fourth thread, " +
        "MapDownload.Fetch called itself from its catch block to try the next mirror, which failed too: that exception is on " +
        "its way to MapDownload.Run, whose filter runs, though the catch block that called Fetch is on the stack as well. The " +
        "process did not crash, and an unhandled-exception finding is a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["unhandled-exception"];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var waiting = new CountdownEvent(Stations.Length);
        var ending = new ManualResetEventSlim();
        var reporting = new ManualResetEventSlim();
        var never = new ManualResetEventSlim();
        int[] links = [.. Stations.Select(s => ScenarioContext.StartThread($"Link {s}", () => StationLink.Follow(s, waiting, never)).ManagedThreadId)];
        int printer = ScenarioContext.StartThread("Printer", () => PrintJob.Print("", ending, never)).ManagedThreadId;
        int maps = ScenarioContext.StartThread("Maps", () => MapDownload.Run(["mirror-1", "mirror-2"], reporting, never)).ManagedThreadId;
        waiting.Wait();
        ending.Wait();
        reporting.Wait();
        return new JsonObject
        {
            ["exceptionType"] = Namespace + nameof(StationException),
            ["filtered"] = Handled(links, "StationLink.Ask", "StationLink.Follow"),
            ["disposing"] = Handled([printer], "PrintJob.Write", "PrintJob.Print"),
            ["thrown"] = Handled([maps], "MapDownload.Download", "MapDownload.Fetch"),
        };
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [.. Groups.Select(name => new ExpectedFinding(
            "exception-in-flight",
            [
                .. facts[name]!["managedThreadIds"]!.AsArray().Select(static t => Subject.Thread(t!.GetValue<int>())),
                Subject.Type(facts["exceptionType"]!.GetValue<string>()),
            ]))];

    private static JsonObject Handled(int[] threads, string throwing, string handling) => new()
    {
        ["managedThreadIds"] = new JsonArray([.. threads.Select(static t => (JsonNode)t)]),
        ["throwingMethod"] = Namespace + throwing,
        ["handlingMethod"] = Namespace + handling,
    };
}
