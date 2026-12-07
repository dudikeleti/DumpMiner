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

    private static readonly string Printing = typeof(PrintSpooler).Namespace!;

    public override string Name => "thread-static-cache";

    public override string Title => "Page buffers kept by a thread-static field of idle threads";

    public override string Description =>
        "Two print spooler threads each render 48 pages of 256 KiB of pixels and keep them, to render their next " +
        "job into, in a [ThreadStatic] array. The threads then wait for that job. The 24 MiB are held only by the " +
        "two threads' values of PrintSpooler.t_pages, 12 MiB each: no static field, handle or stack slot " +
        "references them. A third spooler printed 32 pages and exited: its value of the field no longer holds " +
        "anything. Each spooler's renderer also keeps its palette in a [ThreadStatic] field of the generic " +
        "PageRenderer<Rgba32>, and references it itself. Each thread also keeps values that only its " +
        "thread-static storage holds: the PrintJob<Rgba32> it reuses, held by that type's own [ThreadStatic] " +
        "field; the glyphs of the static class GlyphCache<Rgba32>, which has no object, so the dump cannot tell " +
        "their field; and the title and page count of its last job, in a [ThreadStatic] tuple, whose box holds " +
        "the title.";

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
            ["threadStaticValues"] = new JsonArray(
                Value($"{Printing}.PrintJob<{typeof(Rgba32).FullName}>.t_reusable", $"{Printing}.PrintJob<{typeof(Rgba32).FullName}>"),
                Value("(unknown type).(unknown field)", $"System.Collections.Generic.Dictionary<System.Char, {typeof(Rgba32).FullName}[]>"),
                Value($"{typeof(PrintSpooler).FullName}.t_lastJob", "System.ValueTuple<System.String, System.Int32>")),
        };

        // The root a thread's value gets, and the type of the value.
        static JsonObject Value(string root, string type) => new() { ["root"] = root, ["type"] = type };
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Field(facts["retainedBy"]!.GetValue<string>())])];
}
