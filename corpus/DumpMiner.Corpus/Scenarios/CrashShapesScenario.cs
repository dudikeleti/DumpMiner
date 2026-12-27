// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.CrashContract;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Every crash shape in one process, each held where it crashed, as in <see cref="CrashProgramsScenario"/>.</summary>
internal sealed class CrashShapesScenario : Scenario
{
    // Enough for the runtime to compile a method again with its profile, at the highest tier. Each run throws, so the
    // runs are far fewer than those of the crash programs.
    private const int WarmUpRounds = 5;
    private const int WarmUpRuns = 40;

    private readonly CrashBuild _build;
    private readonly bool _moves;

    private CrashShapesScenario(CrashBuild build, bool moves = false)
    {
        _build = build;
        _moves = moves;
    }

    public static CrashShapesScenario Debug { get; } = new(CrashBuild.Debug);

    public static CrashShapesScenario Release { get; } = new(CrashBuild.Release);

    public static CrashShapesScenario Optimized { get; } = new(CrashBuild.Optimized);

    public static CrashShapesScenario Hot { get; } = new(CrashBuild.Hot);

    /// <summary>The same with garbage collections between the crashes and the dump, as in a process whose other threads go on.</summary>
    public static IReadOnlyList<CrashShapesScenario> Moved { get; } =
        [.. new[] { CrashBuild.Debug, CrashBuild.Release, CrashBuild.Optimized, CrashBuild.Hot }.Select(static b => new CrashShapesScenario(b, moves: true))];

    public override string Name => $"crash-shapes-{_build.Name}{(_moves ? "-moved" : "")}";

    public override string Title => $"Statements of many shapes, each held where it crashed{(_moves ? ", and their objects moved since" : "")}: {_build.Title} (on demand)";

    public override string Description =>
        "Each shape of DumpMiner.CrashPrograms runs one statement on a thread of its own, which throws because a value in " +
        "it was null or zero, or for another reason, as a trap. An exception filter that never answers holds each exception " +
        "before anything catches it. The labels say what was null or zero in each. " +
        (_moves ? "A garbage collection after each crash moves its objects, and leaves old addresses where the method that crashed kept them. " : "") +
        _build.Description;

    public override string Problem => "exception-in-flight";

    public override bool OnDemand => true;

    public override bool HasAsyncMethods => true;

    public override IReadOnlyDictionary<string, string> ProcessEnvironment => _build.Environment;

    public override JsonObject Arrange(ScenarioContext context)
    {
        IReadOnlyList<CrashShape> shapes = _build.Catalog.CreateShapes();
        if (_build.WarmsUp)
        {
            WarmUp(shapes);
        }

        return new JsonObject
        {
            ["crashes"] = new JsonArray([.. shapes.Select(shape =>
            {
                (int threadId, Exception exception) = CrashHold.Run(shape.Name, shape.Run, shape.HeldAtThrow ? shape.Exception : null);
                if (_moves)
                {
                    GC.Collect(0, GCCollectionMode.Forced, blocking: true, compacting: true);
                }

                return (JsonNode)CrashFacts.Of(shape, threadId, exception);
            })]),
        };
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => CrashFacts.Findings(facts, Problem);

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) => CrashFacts.Comparisons(facts);

    /// <summary>Runs the shapes until the runtime has compiled them at the highest tier.</summary>
    private static void WarmUp(IReadOnlyList<CrashShape> shapes)
    {
        for (int round = 0; round < WarmUpRounds; round++)
        {
            foreach (CrashShape shape in shapes)
            {
                for (int run = 0; run < WarmUpRuns; run++)
                {
                    try
                    {
                        shape.Run();
                    }
                    catch (Exception)
                    {
                    }
                }
            }

            // The runtime compiles on a thread of its own, once no new method was called for a while.
            Thread.Sleep(300);
        }

        // The exceptions of these runs are no part of the crashes.
        GC.Collect();
    }
}
