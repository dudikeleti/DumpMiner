// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.CrashContract;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Every crash program in one process: each crashes on a thread of its own, and an exception filter holds the exception
/// where nothing has caught it, with the crashing stack below it as in a crash dump. One dump of all the programs
/// takes the place of a crash dump of each, which <see cref="CrashProgramScenario"/> makes.
/// </summary>
internal sealed class CrashProgramsScenario : Scenario
{
    // Enough for the runtime to compile what the program runs again with its profile, at the highest tier.
    private const int WarmUpRounds = 6;
    private const int WarmUpRuns = 200;

    private static readonly List<CrashProgram> Started = [];

    private static IEnumerable<CrashBuild> Builds => [CrashBuild.Debug, CrashBuild.Release, CrashBuild.Optimized, CrashBuild.Hot];

    private readonly CrashBuild _build;
    private readonly Func<IReadOnlyList<CrashProgram>> _programs;
    private readonly string _title;

    private CrashProgramsScenario(CrashBuild build)
        : this(build, "crash-programs-", "Crash programs", build.Catalog.CreatePrograms)
    {
    }

    private CrashProgramsScenario(CrashBuild build, string prefix, string title, Func<IReadOnlyList<CrashProgram>> programs)
    {
        _build = build;
        _programs = programs;
        _title = title;
        Name = prefix + build.Name;
    }

    public static CrashProgramsScenario Debug { get; } = new(CrashBuild.Debug);

    public static CrashProgramsScenario Release { get; } = new(CrashBuild.Release);

    public static CrashProgramsScenario Optimized { get; } = new(CrashBuild.Optimized);

    public static CrashProgramsScenario Hot { get; } = new(CrashBuild.Hot);

    /// <summary>The programs whose crashing object is one of many, in the same four builds.</summary>
    public static IReadOnlyList<CrashProgramsScenario> Compared { get; } =
        [.. Builds.Select(static b => new CrashProgramsScenario(b, "crash-comparisons-", "Crash programs whose object is one of many", b.Catalog.CreateCompared))];

    /// <summary>The programs with more code that uses the missing value, in the same four builds.</summary>
    public static IReadOnlyList<CrashProgramsScenario> Usages { get; } =
        [.. Builds.Select(static b => new CrashProgramsScenario(b, "crash-usages-", "Crash programs with more code that uses the value", b.Catalog.CreateUsages))];

    public override string Name { get; }

    public override string Title => $"{_title}, each held where it crashed: {_build.Title} (on demand)";

    public override string Description =>
        "Each program of DumpMiner.CrashPrograms runs on a thread of its own and throws because one value was null or zero, " +
        "or for another reason, as a trap. An exception filter that never answers holds each exception before anything " +
        $"catches it. The labels say what was null or zero in each. {_build.Description}";

    public override string Problem => "exception-in-flight";

    // A CI job of its own reads these dumps, which show other analyses nothing that the other dumps do not.
    public override bool OnDemand => true;

    public override bool HasAsyncMethods => true;

    public override IReadOnlyDictionary<string, string> ProcessEnvironment => _build.Environment;

    public override JsonObject Arrange(ScenarioContext context)
    {
        if (_build.WarmsUp)
        {
            WarmUp();
        }

        JsonArray crashes = [];
        foreach (CrashProgram program in _programs())
        {
            JsonObject? usages = program is UsageProgram usage ? UsageFacts.Of(usage) : null;
            program.Arrange();
            Started.Add(program);
            (int threadId, Exception exception) = CrashHold.Run(program.Name, program.Run, program.HeldAtThrow ? program.Label.Exception : null, program.AfterThrow);
            JsonObject crash = CrashFacts.Of(program, threadId, exception.GetType().FullName!);
            if (usages is not null)
            {
                crash[UsageFacts.Name] = usages;
            }

            crashes.Add((JsonNode)crash);
        }

        return new JsonObject { ["crashes"] = crashes };
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => CrashFacts.Findings(facts, Problem);

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) => CrashFacts.MissingValues(facts);

    /// <summary>Runs repaired programs until the runtime has compiled what they run at the highest tier.</summary>
    private void WarmUp()
    {
        IReadOnlyList<CrashProgram> programs = _programs();
        foreach (CrashProgram program in programs)
        {
            program.Arrange();
            program.Repair();
        }

        for (int round = 0; round < WarmUpRounds; round++)
        {
            foreach (CrashProgram program in programs)
            {
                for (int run = 0; run < WarmUpRuns; run++)
                {
                    program.Run();
                }
            }

            // The runtime compiles on a thread of its own, once no new method was called for a while.
            Thread.Sleep(300);
        }

        // The exceptions that a program catches in every run are no part of the crashes.
        GC.Collect();
    }
}
