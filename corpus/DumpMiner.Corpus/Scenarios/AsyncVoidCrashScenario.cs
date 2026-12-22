// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>An async void handler throws after its first await, and the process crashes on a thread-pool thread.</summary>
internal sealed class AsyncVoidCrashScenario : Scenario
{
    public override string Name => "async-void-crash";

    public override string Title => "Crash on an exception in an async void handler";

    public override string Description =>
        "ShipmentNotifier.OnShipped is an async void event handler that throws InvalidOperationException after " +
        "its first await. With no task to carry the exception, the runtime rethrows it on a thread-pool thread, " +
        "nothing catches it there, and the process terminates. The crashing thread's stack shows only the thread " +
        "pool; OnShipped appears only in the exception's own stack trace.";

    public override bool HasAsyncMethods => true;

    public override string Problem => "unhandled-exception";

    public override DumpTrigger Trigger => DumpTrigger.Crash;

    // The crashing thread is whichever pool thread runs the rethrow, so it is not known before the crash.
    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Type(facts["exceptionType"]!.GetValue<string>()), Subject.Method(facts["throwingMethod"]!.GetValue<string>())])];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [new("exception-in-flight", [Subject.Type(facts["exceptionType"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var facts = new JsonObject
        {
            ["exceptionType"] = typeof(InvalidOperationException).FullName,
            ["throwingMethod"] = "DumpMiner.Corpus.Scenarios.Notifications.ShipmentNotifier.OnShipped",
        };
        context.ReportFacts(facts);
        Notifications.ShipmentNotifier.OnShipped("A-1002");
        Thread.Sleep(Timeout.Infinite);
        return facts;
    }
}
