// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Planograms;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// A call through a function pointer that is null: the thread stops at address 0, where no frame can be unwound from any
/// code. On Linux the C library makes the call, on Windows the program does.
/// </summary>
internal sealed class NullCallbackScenario : Scenario
{
    public override string Name => "null-callback";

    public override string Title => "Crash on a call through a null function pointer";

    public override string Description =>
        "The ShelfPlanner thread sorts shelves in the order of a native function that an optional extension exports. No " +
        "extension is there, and ShelfSorter does not look at the result that says so, so its function pointer is null. On " +
        "Linux, ShelfSorter.Sort passes it to the C library's qsort, which calls address 0 (SIGSEGV); on Windows it calls " +
        "it itself (an access violation). The process ends.";

    public override string Problem => "fatal-error";

    public override DumpTrigger Trigger => DumpTrigger.Crash;

    // A macOS core records no crash, so the thread cannot be told apart there.
    public override bool RunsOnMacOS => false;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>()), Subject.Method(facts["caller"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        using var started = new ManualResetEventSlim();
        var proceed = new ManualResetEventSlim();
        int threadId = 0;
        ScenarioContext.StartThread("ShelfPlanner", () =>
        {
            threadId = Environment.CurrentManagedThreadId;
            var sorter = new ShelfSorter();
            started.Set();
            proceed.Wait();
            sorter.Sort([40, 12, 7]);
        });

        started.Wait();
        const string Sorter = "DumpMiner.Corpus.Scenarios.Planograms.ShelfSorter";
        var facts = new JsonObject
        {
            ["thread"] = new JsonObject { ["name"] = "ShelfPlanner", ["managedThreadId"] = threadId },
            ["caller"] = $"{Sorter}.Sort",
            ["nativeMethod"] = OperatingSystem.IsWindows() ? null : $"{Sorter}.QuickSort",
            // SIGSEGV on Linux; an access violation on Windows.
            ["signal"] = OperatingSystem.IsWindows() ? null : 11,
            ["exceptionCode"] = OperatingSystem.IsWindows() ? "0xc0000005" : null,
        };
        context.ReportFacts(facts);
        proceed.Set();
        Thread.Sleep(Timeout.Infinite);
        return facts;
    }
}
