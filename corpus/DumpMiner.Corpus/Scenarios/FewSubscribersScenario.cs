// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Kiosks;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Leaks through events with few subscribers each, and through GC handles; and a trap in which all of it is in use.</summary>
internal sealed class FewSubscribersScenario : Scenario
{
    private const int Halls = 12;
    private const int DisplaysOfEach = 20;
    private const int Editors = 14;
    private const int Jobs = 1_500;
    private const string Namespace = "DumpMiner.Corpus.Scenarios.Kiosks.";

    public static readonly FewSubscribersScenario Leaked = new(
        "few-subscribers-leak",
        "Memory leaks through events with few subscribers and through GC handles",
        "A station's 12 halls each have an event with 20 displays that were taken down and never unsubscribed, 240 in all. " +
        "The static event HouseStyle.Changed has only 14 subscribers, closed editors with a canvas of 3 MiB each, most of the " +
        "heap. And 1,500 print jobs, long printed, each have a GC handle for a driver's callback that nothing freed.",
        inUse: false);

    public static readonly FewSubscribersScenario InUse = new(
        "few-subscribers-in-use",
        "The same events and handles, of displays, editors and jobs in use (trap)",
        "The station of few-subscribers-leak while all of it is used: the displays' halls are the only ones that know them and " +
        "show the time on 5 displays each, the 14 editors are in PosterEditor.Shown, the list of those on a screen, " +
        "and the 1,500 jobs in PrintJob.Printing, those being printed. A memory-leak finding is a false positive.",
        inUse: true);

    private readonly bool _inUse;

    private FewSubscribersScenario(string name, string title, string description, bool inUse)
    {
        Name = name;
        Title = title;
        Description = description;
        _inUse = inUse;
    }

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => _inUse ? "none" : "memory-leak";

    public override IReadOnlyList<string> TrapFor => _inUse ? ["memory-leak"] : [];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => _inUse
        ? []
        :
        [
            new(Problem, [Subject.Type(Namespace + "Display"), Subject.Field(Namespace + "Hall.MinutePassed")]),
            new(Problem, [Subject.Type(Namespace + "PosterEditor"), Subject.Field(Namespace + "HouseStyle.Changed")]),
            new(Problem, [Subject.Type(Namespace + "PrintJob")]),
        ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        int displays = _inUse ? DisplaysOfEach / 4 : DisplaysOfEach;
        ScenarioContext.StartThread("Station", () =>
        {
            for (int i = 0; i < Halls; i++)
            {
                var hall = new Hall();
                Hall.All.Add(hall);
                for (int j = 0; j < displays; j++)
                {
                    _ = new Display(hall);
                }
            }

            for (int i = 0; i < Editors; i++)
            {
                var editor = new PosterEditor();
                if (_inUse)
                {
                    PosterEditor.Shown.Add(editor);
                }
            }

            for (int i = 0; i < Jobs; i++)
            {
                var job = new PrintJob();
                if (_inUse)
                {
                    PrintJob.Printing.Add(job);
                }
            }
        }).Join();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return new JsonObject
        {
            ["halls"] = Halls,
            ["displays"] = Halls * displays,
            ["editors"] = Editors,
            ["jobs"] = Jobs,
        };
    }
}
