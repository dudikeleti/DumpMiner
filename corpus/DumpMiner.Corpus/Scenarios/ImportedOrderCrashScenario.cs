// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// A crash as programs in production have it: a release build, and a null in one of many objects, which has something in
/// common with the others that are without the value. The crash program is one of those of <see cref="CrashProgramsScenario.Compared"/>.
/// </summary>
internal sealed class ImportedOrderCrashScenario : Scenario
{
    public override string Name => "imported-order-crash";

    public override string Title => "Crash on an order without a customer, one of three among 420";

    public override string Description =>
        "A program greets the customer of an order and reads the customer's name without a null check. The order has no " +
        "customer, so it throws NullReferenceException, and nothing catches it. Three of the program's 420 orders have no " +
        "customer. All three were imported, and so were five of the others.";

    public override string Problem => "unhandled-exception";

    public override DumpTrigger Trigger => DumpTrigger.Crash;

    public override JsonObject Arrange(ScenarioContext context) => new CrashProgramScenario(
        CrashBuild.Release,
        CrashBuild.Release.Catalog.CreateCompared().Single(static p => p.Name == "late-import")).Arrange(context);

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts)
    {
        ExpectedFinding crash = new(Problem, [.. ThreadAndType(facts), Subject.Method(facts["throwingMethod"]!.GetValue<string>())]);
        return ComparisonIsExpected ? [crash, Comparison(facts)] : [crash];
    }

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts)
    {
        ExpectedFinding thrown = new("exception-in-flight", ThreadAndType(facts));
        return ComparisonIsExpected ? [thrown] : [thrown, Comparison(facts)];
    }

    // An analysis reads the registers of x64 only, so it cannot always tell elsewhere which value was null.
    private static bool ComparisonIsExpected => RuntimeInformation.ProcessArchitecture == Architecture.X64;

    private static ExpectedFinding Comparison(JsonObject facts)
    {
        ExpectedFinding comparison = CrashFacts.Comparisons(facts).Single();
        return comparison with { Subjects = [.. comparison.Subjects, Subject.Type(facts["crashes"]![0]!["comparison"]!["type"]!.GetValue<string>())] };
    }

    private static Subject[] ThreadAndType(JsonObject facts) =>
        [Subject.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>()), Subject.Type(facts["exceptionType"]!.GetValue<string>())];
}
