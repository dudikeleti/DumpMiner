// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Forecasts;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>A worker's catch block logs an exception and throws it again, and the process crashes.</summary>
internal sealed class RethrownExceptionScenario : Scenario
{
    public override string Name => "rethrown-exception";

    public override string Title => "Crash on an exception that a catch block throws again";

    public override string Description =>
        "The Publisher thread publishes a forecast that names no station. ForecastPublisher.Publish throws a StationException, " +
        "ForecastPublisher.Run catches it, writes how far it came and throws it again, and nothing else catches it, so the " +
        "runtime terminates the process. The thread is in the catch block that caught the exception, but that is not where " +
        "it ended.";

    public override string Problem => "unhandled-exception";

    public override DumpTrigger Trigger => DumpTrigger.Crash;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [.. ThreadAndType(facts), Subject.Method(facts["throwingMethod"]!.GetValue<string>())])];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) => [new("exception-in-flight", ThreadAndType(facts))];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var publisher = new ForecastPublisher();
        publisher.Add("Terschelling: showers");
        publisher.Add("Vlieland: wind from the west");
        Thread thread = ScenarioContext.StartThread("Publisher", publisher.Run);
        var facts = new JsonObject
        {
            ["exceptionType"] = "DumpMiner.Corpus.Scenarios.Forecasts.StationException",
            ["throwingMethod"] = "DumpMiner.Corpus.Scenarios.Forecasts.ForecastPublisher.Publish",
            ["rethrowingMethod"] = "DumpMiner.Corpus.Scenarios.Forecasts.ForecastPublisher.Run",
            ["thread"] = new JsonObject { ["name"] = "Publisher", ["managedThreadId"] = thread.ManagedThreadId },
        };
        context.ReportFacts(facts);
        publisher.Add("showers");
        Thread.Sleep(Timeout.Infinite);
        return facts;
    }

    private static Subject[] ThreadAndType(JsonObject facts) =>
        [Subject.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>()), Subject.Type(facts["exceptionType"]!.GetValue<string>())];
}
