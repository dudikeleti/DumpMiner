// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Invoicing;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>A thread waits for several tasks, three of them fail, and the process ends on the exception that holds the failures.</summary>
internal sealed class FailedTasksCrashScenario : Scenario
{
    public override string Name => "failed-tasks-crash";

    public override string Title => "Crash on an AggregateException of three failed tasks";

    public override string Description =>
        "The Importer thread imports the invoices of five offices at the same time and waits for all of them. Three fail: " +
        "InvoiceImport.Label reads the name of an invoice's payer, which is null, one office sent an amount that is no number, " +
        "and one sent nothing. Task.WaitAll throws an AggregateException that holds the three, and nothing catches it. The " +
        "first of them says what happened: one invoice of 241 has no payer.";

    public override string Problem => "unhandled-exception";

    public override DumpTrigger Trigger => DumpTrigger.Crash;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts)
    {
        ExpectedFinding crash = ThreadCrash.Expected(Problem, facts);
        return
        [
            new(crash.Problem, [.. crash.Subjects, ThreadCrash.Method(facts["cause"]!.AsObject())]),
            new(CrashFacts.MissingValueProblem, [Subject.Field(facts["field"]!.GetValue<string>())]),
        ];
    }

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) => [ThreadCrash.Tolerated(facts)];

    public override JsonObject Arrange(ScenarioContext context)
    {
        string complete = string.Join(";", Enumerable.Range(1000, 120).Select(static n => $"A-{n},12.50,Jansen"));
        string[] offices = [complete, "B-7001,8.00", complete, "C-7002,n/a,Smit", string.Empty];
        var import = new InvoiceImport();
        var facts = new JsonObject
        {
            ["exceptionType"] = typeof(AggregateException).FullName,
            ["throwingMethod"] = $"{typeof(InvoiceImport).FullName}.{nameof(InvoiceImport.Run)}",
            ["innerExceptions"] = 3,
            ["cause"] = new JsonObject
            {
                ["exceptionType"] = typeof(NullReferenceException).FullName,
                ["throwingMethod"] = $"{typeof(InvoiceImport).FullName}.Label",
            },
            ["field"] = $"{typeof(Invoice).FullName}.{nameof(Invoice.Payer)}",
        };
        return ThreadCrash.On(context, "Importer", () => import.Run(offices), facts);
    }
}
