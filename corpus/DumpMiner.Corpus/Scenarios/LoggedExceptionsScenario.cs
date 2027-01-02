// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Failures;
using DumpMiner.Corpus.Scenarios.Invoicing;
using DumpMiner.Corpus.Scenarios.Tolls;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Control case for what is said of an exception that was caught long ago.</summary>
internal sealed class LoggedExceptionsScenario : Scenario
{
    public override string Name => "logged-exceptions";

    public override string Title => "Exceptions in a log, with their inner exceptions and the stacks they came with (control)";

    public override string Description =>
        "FailureLog.Kept holds exceptions that were caught: the failure of a static constructor, an AggregateException of " +
        "three failed tasks, one that was thrown again with its stack, one that carries the stack of a service in another " +
        "language, one that went through methods that the program compiled as it ran, and one that nothing threw. The facts " +
        "are what each exception says of itself in the program. Nothing is wrong.";

    public override string Problem => "none";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        FailureLog.Try(static () => new TollBooth().Charge("van"));
        FailureLog.Try(static () => new InvoiceImport().Run(["A-1000,12.50", "A-1001,n/a", string.Empty]));
        FailureLog.Try(Relay.Forward);
#if !NETFRAMEWORK
        FailureLog.Try(Relay.Receive);
#endif
        FailureLog.Try(PriceRules.Quote);
        FailureLog.Kept.Add(new NotSupportedException("Nothing threw this."));
        return new JsonObject { ["exceptions"] = new JsonArray([.. FailureLog.Kept.Select(Told)]) };
    }

    private static JsonObject Told(Exception exception) => new()
    {
        ["type"] = exception.GetType().FullName,
        ["stackTrace"] = exception.StackTrace,
        ["innerExceptions"] = exception is AggregateException several ? several.InnerExceptions.Count : exception.InnerException is null ? 0 : 1,
        ["inner"] = exception.InnerException is { } inner ? Told(inner) : null,
    };
}
