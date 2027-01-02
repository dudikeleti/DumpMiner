// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Tolls;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>A static constructor failed, the program went on, and the next use of its type ends the process.</summary>
internal sealed class StaticConstructorCrashScenario : Scenario
{
    public override string Name => "static-constructor-crash";

    public override string Title => "Crash on the second use of a type whose static constructor failed";

    public override string Description =>
        "TollTable's static constructor reads a price that is no number, and TollTable.Read throws a FormatException. " +
        "TollBooth.Open catches the TypeInitializationException that wraps it and opens the booth without the prices. The " +
        "TollCollector thread then charges a van, and .NET throws the same TypeInitializationException again, which nothing " +
        "catches. The reason is the inner exception, whose stack .NET 11 keeps only as text.";

    public override string Problem => "unhandled-exception";

    public override DumpTrigger Trigger => DumpTrigger.Crash;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [ThreadCrash.Expected(Problem, facts)];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) => [ThreadCrash.Tolerated(facts)];

    public override JsonObject Arrange(ScenarioContext context)
    {
        Exception cause = TollBooth.Open()!.InnerException!;
        var facts = new JsonObject
        {
            ["exceptionType"] = typeof(TypeInitializationException).FullName,
            ["throwingMethod"] = $"{typeof(TollTable).FullName}.{nameof(TollTable.PriceOf)}",
            ["cause"] = new JsonObject
            {
                ["exceptionType"] = cause.GetType().FullName,
                ["throwingMethod"] = $"{typeof(TollTable).FullName}.Read",
                ["stackTrace"] = cause.StackTrace,
            },
        };
        return ThreadCrash.On(context, "TollCollector", static () => new TollBooth().Charge("van"), facts);
    }
}
