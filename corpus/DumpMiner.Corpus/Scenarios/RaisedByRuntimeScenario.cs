// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Engines;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// The runtime itself raises the exception that ends the process, while a method calls it as native code, so no
/// <c>throw</c> of the program or of the libraries is on the stack.
/// </summary>
internal sealed class RaisedByRuntimeScenario : Scenario
{
    private readonly Action _crash;
    private readonly Type _exception;
    private readonly string _method;

    private RaisedByRuntimeScenario(string name, string title, string description, Type exception, string method, Action crash)
    {
        Name = name;
        Title = title;
        Description = description + " Nothing catches it. The thread ends the process in a call to native code, which did not fail: the call is how the runtime was reached.";
        _exception = exception;
        _method = method;
        _crash = crash;
    }

    public static RaisedByRuntimeScenario MissingLibrary { get; } = new(
        "missing-library-crash",
        "Crash on a call to a native library that is not there",
        "PriceEngine.Quote calls a function of a library that the program was shipped without, and the runtime raises a DllNotFoundException.",
        typeof(DllNotFoundException),
        "PriceOf",
        static () => PriceEngine.Quote(3));

    public static RaisedByRuntimeScenario MissingLibraryForText { get; } = new(
        "missing-library-text-crash",
        "Crash on a call that passes text to a native library that is not there",
        "As missing-library-crash, for a function that takes a string: the runtime looks for the library while it prepares the code that converts the text.",
        typeof(DllNotFoundException),
        "PriceOfItem",
        static () => PriceEngine.QuoteItem("espresso"));

    public static RaisedByRuntimeScenario MissingLibraryInExpression { get; } = new(
        "missing-library-expression-crash",
        "Crash on a call that a compiled expression makes to a native library that is not there",
        "As missing-library-crash, with the call in an expression that the program compiled: a method that no assembly has.",
        typeof(DllNotFoundException),
        "PriceOf",
        static () => PriceEngine.QuoteByExpression(3));

    public static RaisedByRuntimeScenario WrongCast { get; } = new(
        "wrong-cast-crash",
        "Crash on a value of another type than the code expects",
        "PriceEngine.Limit unboxes a setting as an int, and the setting is a string, so the runtime raises an InvalidCastException.",
        typeof(InvalidCastException),
        "Limit",
        static () => PriceEngine.Limit("12"));

    public static RaisedByRuntimeScenario MissingAssembly { get; } = new(
        "missing-assembly-crash",
        "Crash on an assembly that is not there",
        "PriceEngine.LoadPlugin loads an assembly that the program was shipped without, and the runtime raises a FileNotFoundException.",
        typeof(FileNotFoundException),
        "LoadPlugin",
        static () => PriceEngine.LoadPlugin("Pricing.Discounts"));

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => "unhandled-exception";

    public override DumpTrigger Trigger => DumpTrigger.Crash;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [ThreadCrash.Expected(Problem, facts)];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) => [ThreadCrash.Tolerated(facts)];

    public override JsonObject Arrange(ScenarioContext context) => ThreadCrash.On(context, "PriceDesk", _crash, new JsonObject
    {
        ["exceptionType"] = _exception.FullName,
        ["throwingMethod"] = $"{typeof(PriceEngine).FullName}.{_method}",
    });
}
