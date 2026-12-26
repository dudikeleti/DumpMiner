// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Studio;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Work that is over, or that nothing knows of any more, and that a time-out or a thread keeps; and a trap in which it all goes on.</summary>
internal sealed class DroppedWorkScenario : Scenario
{
    private const int Clips = 500;
    private const int RunningClips = 40;
    private const int Cameras = 12;
    private const int Reconnections = 4;

    private const string ClipsRunning = "DumpMiner.Corpus.Scenarios.Studio.Clip.Running";
    private const string Sessions = "DumpMiner.Corpus.Scenarios.Studio.ControlRoom.Sessions";

    /// <summary>Time-outs that nothing disposed.</summary>
    public static readonly DroppedWorkScenario TimeOuts = new(
        "dropped-time-outs",
        "Time-outs of finished work that nothing disposed",
        "A studio fetches 500 clips, each with a CancellationTokenSource whose time-out of six hours aborts it and a buffer " +
        "of 80,000 bytes. 460 have come and left Clip.Running, but nothing disposed their sources: the timer of each " +
        "time-out keeps the source, the callback and the clip with its buffer for six hours.",
        "timer-leak",
        Clips,
        Clips - RunningClips,
        sessions: 0,
        replacedSessions: 0);

    /// <summary>Threads of sessions that others took the place of.</summary>
    public static readonly DroppedWorkScenario Workers = new(
        "dropped-workers",
        "Sessions that were replaced, whose threads still listen",
        "A studio keeps a session for each of its 12 cameras in ControlRoom.Sessions, and each session has a thread that " +
        "listens to the camera. ControlRoom.Connect ran five times for each camera, and puts the new session in the place " +
        "of the old one without closing it: 48 sessions are kept only by their own threads, which wait for events that " +
        "never come.",
        "timer-leak",
        clips: 0,
        completed: 0,
        Cameras * (Reconnections + 1),
        Cameras * Reconnections);

    /// <summary>Nothing is over.</summary>
    public static readonly DroppedWorkScenario InUse = new(
        "work-in-progress",
        "Time-outs and threads of work that goes on (trap)",
        "The studio of dropped-time-outs and dropped-workers with nothing dropped: 500 clips are on their way, in " +
        "Clip.Running, each with a time-out, and 60 cameras have a session each, with a thread. A timer-leak finding is a " +
        "false positive.",
        "none",
        Clips,
        completed: 0,
        Cameras * (Reconnections + 1),
        replacedSessions: 0);

    private readonly int _clips;
    private readonly int _completed;
    private readonly int _sessions;
    private readonly int _replacedSessions;

    private DroppedWorkScenario(string name, string title, string description, string problem, int clips, int completed, int sessions, int replacedSessions)
    {
        Name = name;
        Title = title;
        Description = description;
        Problem = problem;
        _clips = clips;
        _completed = completed;
        _sessions = sessions;
        _replacedSessions = replacedSessions;
    }

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem { get; }

    public override IReadOnlyList<string> TrapFor => Problem == "none" ? ["timer-leak"] : [];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        _completed > 0 ? [new(Problem, [Subject.Type("System.Threading.CancellationTokenSource"), Subject.Method($"{typeof(Clip).FullName}.Abort")])]
        : _replacedSessions > 0 ? [new(Problem, [Subject.Type(typeof(CameraSession).FullName!), Subject.Field(Sessions)])]
        : [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        // On a thread that ends, so its stack is not in the dump.
        ScenarioContext.StartThread("Studio", () =>
        {
            for (int i = 0; i < _clips; i++)
            {
                Clip.Fetch();
            }

            for (int i = _clips - 1; i >= _clips - _completed; i--)
            {
                Clip.Complete(i);
            }

            for (int i = 0; i < _sessions; i++)
            {
                ControlRoom.Connect(_replacedSessions > 0 ? i % Cameras : i);
            }
        }).Join();
        ScenarioContext.WaitUntil(() => CameraSession.Listening == _sessions, "every session listens");
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        return new JsonObject
        {
            ["clipType"] = typeof(Clip).FullName,
            ["runningClips"] = ClipsRunning,
            ["clips"] = _clips,
            ["completedClips"] = _completed,
            ["sessionType"] = typeof(CameraSession).FullName,
            ["sessions"] = Sessions,
            ["threads"] = _sessions,
            ["replacedSessions"] = _replacedSessions,
        };
    }
}
