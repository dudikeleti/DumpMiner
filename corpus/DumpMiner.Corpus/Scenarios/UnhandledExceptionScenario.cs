// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>A worker thread dereferences a missing customer and the process crashes.</summary>
internal sealed class UnhandledExceptionScenario : Scenario
{
    public override string Name => "unhandled-exception";

    public override string Title => "Crash on an unhandled NullReferenceException";

    public override string Description =>
        "The OrderProcessor thread applies an order whose customer is missing. OrderService.Apply reads " +
        "the customer's tier without a null check, throws NullReferenceException, and nothing catches it, " +
        "so the runtime terminates the process and writes a crash dump.";

    public override string Problem => "unhandled-exception";

    public override DumpTrigger Trigger => DumpTrigger.Crash;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts)
    {
        ExpectedFinding crash = new(Problem, [.. ThreadAndType(facts), Subject.Method(facts["throwingMethod"]!.GetValue<string>())]);
        return CrashFacts.ValueIsNamed ? [crash, MissingCustomer()] : [crash];
    }

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts)
    {
        ExpectedFinding thrown = new("exception-in-flight", ThreadAndType(facts));
        return CrashFacts.ValueIsNamed ? [thrown] : [thrown, MissingCustomer()];
    }

    // The order without a customer is made here.
    private static ExpectedFinding MissingCustomer() => new(
        CrashFacts.MissingValueProblem,
        [
            Subject.Field($"{typeof(Orders.Order).FullName}.{nameof(Orders.Order.Customer)}"),
            Subject.Method($"{typeof(UnhandledExceptionScenario).FullName}.{nameof(Arrange)}"),
        ]);

    public override JsonObject Arrange(ScenarioContext context)
    {
        using var started = new ManualResetEventSlim();
        var proceed = new ManualResetEventSlim();
        int threadId = 0;

        ScenarioContext.StartThread("OrderProcessor", () =>
        {
            threadId = Environment.CurrentManagedThreadId;
            started.Set();
            proceed.Wait();
            new Orders.OrderService().Apply(new Orders.Order("A-1001", Customer: null));
        });

        started.Wait();
        var facts = new JsonObject
        {
            ["exceptionType"] = "System.NullReferenceException",
            ["throwingMethod"] = "DumpMiner.Corpus.Scenarios.Orders.OrderService.Apply",
            ["thread"] = new JsonObject { ["name"] = "OrderProcessor", ["managedThreadId"] = threadId },
        };
        context.ReportFacts(facts);
        proceed.Set();
        Thread.Sleep(Timeout.Infinite);
        return facts;
    }

    private static Subject[] ThreadAndType(JsonObject facts) =>
        [Subject.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>()), Subject.Type(facts["exceptionType"]!.GetValue<string>())];
}
