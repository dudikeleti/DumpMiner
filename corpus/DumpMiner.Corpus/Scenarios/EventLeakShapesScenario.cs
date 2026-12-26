// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Closed views that events alone keep alive, although more than one object references each of them.</summary>
internal sealed class EventLeakShapesScenario : Scenario
{
    private const int Closed = 800;
    private const int Open = 200;

    private const string Namespace = "DumpMiner.Corpus.Scenarios.Editing.";
    private const string ThemeChanged = Namespace + "Theme.Changed";
    private const string FontsChanged = Namespace + "Fonts.Changed";

    private static readonly (Type Type, Func<int, Editing.View> Create, string[] Events, int HandlersInEach)[] Leaks =
    [
        (typeof(Editing.Tab), static _ => new Editing.Tab(), [ThemeChanged, FontsChanged], 1),
        (typeof(Editing.Ruler), static _ => new Editing.Ruler(), [ThemeChanged], 2),
        (typeof(Editing.Dialog), static _ => new Editing.Dialog(), [ThemeChanged], 1),
        (typeof(Editing.Preview), static number => new Editing.Preview($"document {number}"), [ThemeChanged, FontsChanged], 1),
        (typeof(Editing.Outline), static _ => new Editing.Outline(), [Namespace + "Workspace.Opened", Namespace + "Workspace.Closed"], 1),
    ];

    public override string Name => "event-leak-shapes";

    public override string Title => "Memory leaks through events, with several references to each object";

    public override string Description =>
        "An editor never unsubscribes the views it closes: 800 of each of five types are leaked, and 200 of each are open, " +
        "in Editor.Open. Each view has more than one reference, and all of them come from events. A Tab listens to two " +
        "static events. A Ruler keeps its handler in a field and subscribed it twice to one event. A Dialog has two " +
        "buttons that reference it and whose events it listens to, and they listen to the theme themselves. A Preview " +
        "listens to two events with lambdas. An Outline listens to two events of the singleton Workspace.Instance.";

    public override string Problem => "memory-leak";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        .. facts["leaks"]!.AsArray().Select(leak => new ExpectedFinding(
            Problem,
            [Subject.Type(leak!["type"]!.GetValue<string>()), .. leak["events"]!.AsArray().Select(static e => Subject.Field(e!.GetValue<string>()))])),
    ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        // On a thread that ends, so the stack that built them, full of their addresses, is not in the dump.
        ScenarioContext.StartThread("Editor", () =>
        {
            foreach (var leak in Leaks)
            {
                for (int i = 0; i < Closed + Open; i++)
                {
                    Editing.View view = leak.Create(i);
                    Editing.Editor.Open.Add(view);
                    if (i % ((Closed + Open) / Open) != 0)
                    {
                        view.Close();
                    }
                }
            }
        }).Join();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        return new JsonObject
        {
            ["openViews"] = Namespace + "Editor.Open",
            ["bytesOfEachAtLeast"] = Editing.View.BufferSize,
            ["leaks"] = new JsonArray(
            [
                .. Leaks.Select(static leak => new JsonObject
                {
                    ["type"] = leak.Type.FullName,
                    ["leaked"] = Closed,
                    ["inUse"] = Open,
                    ["events"] = new JsonArray([.. leak.Events.Select(static e => JsonValue.Create(e))]),
                    ["handlersInEachEvent"] = leak.HandlersInEach,
                }),
            ]),
        };
    }
}
