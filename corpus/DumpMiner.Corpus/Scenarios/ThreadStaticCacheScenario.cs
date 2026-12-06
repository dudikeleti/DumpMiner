// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Printing;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Large retention by a [ThreadStatic] field, whose values on two threads hold the memory together.</summary>
internal sealed class ThreadStaticCacheScenario : Scenario
{
    private const int PagesPerSpooler = 48;
    private const int ExitedPages = 32;

    // Keeps the exited spooler's thread object, and so the runtime's record of that thread, in the dump.
    private static PrintSpooler? s_exited;

    public override string Name => "thread-static-cache";

    public override string Title => "Page buffers kept by a thread-static field of idle threads";

    public override string Description =>
        "Two print spooler threads each render 48 pages of 256 KiB of pixels and keep them, to render their next " +
        "job into, in a [ThreadStatic] array. The threads then wait for that job. The 24 MiB are held only by the " +
        "two threads' values of PrintSpooler.t_pages, 12 MiB each: no static field, handle or stack slot " +
        "references them. A third spooler printed 32 pages and exited: its value of the field no longer holds " +
        "anything. Each spooler's renderer also keeps its palette in a [ThreadStatic] field of the generic " +
        "PageRenderer<Rgba32>, and references it itself.";

    public override string Problem => "large-retention";

    public override JsonObject Arrange(ScenarioContext context)
    {
        s_exited = new PrintSpooler("Draft printer", ExitedPages, waitForNextJob: false);
        s_exited.Thread.Join();

        PrintSpooler[] spoolers = [new("Print spooler 1", PagesPerSpooler, waitForNextJob: true), new("Print spooler 2", PagesPerSpooler, waitForNextJob: true)];
        ScenarioContext.WaitUntil(
            () => spoolers.All(static s => s.Printed == PagesPerSpooler && (s.Thread.ThreadState & ThreadState.WaitSleepJoin) != 0),
            "both spoolers printed every page and wait");

        return new JsonObject
        {
            ["retainedBy"] = "DumpMiner.Corpus.Scenarios.Printing.PrintSpooler.t_pages",
            ["rootKind"] = "thread-static",
            ["threadIds"] = new JsonArray([.. spoolers.Select(static s => JsonValue.Create(s.Thread.ManagedThreadId))]),
            ["exitedThreadId"] = s_exited.Thread.ManagedThreadId,
            ["arrayType"] = typeof(Rgba32[]).FullName,
            ["arrayBytes"] = PrintSpooler.PageBytes,
            ["arrayCount"] = spoolers.Length * PagesPerSpooler,
        };
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Field(facts["retainedBy"]!.GetValue<string>())])];
}
