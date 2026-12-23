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

    // A dump holds each stack whole: the default 8 MB each would make this one the size of all the others.
    private const int StackSize = 512 << 10;

    private static readonly List<CrashProgram> Started = [];

    private readonly CrashBuild _build;

    private CrashProgramsScenario(CrashBuild build) => _build = build;

    public static CrashProgramsScenario Debug { get; } = new(CrashBuild.Debug);

    public static CrashProgramsScenario Release { get; } = new(CrashBuild.Release);

    public static CrashProgramsScenario Optimized { get; } = new(CrashBuild.Optimized);

    public static CrashProgramsScenario Hot { get; } = new(CrashBuild.Hot);

    public override string Name => "crash-programs-" + _build.Name;

    public override string Title => $"Crash programs, each held where it crashed: {_build.Title} (on demand)";

    public override string Description =>
        "Each program of DumpMiner.CrashPrograms runs on a thread of its own and throws because one value was null or zero, " +
        "or for another reason, as a trap. An exception filter that never answers holds each exception before anything " +
        $"catches it. The labels say what was null or zero in each. {_build.Description}";

    public override string Problem => "exception-in-flight";

    // A CI job of its own reads these dumps, which show other analyses nothing that the other dumps do not.
    public override bool OnDemand => true;

    public override IReadOnlyDictionary<string, string> ProcessEnvironment => _build.Environment;

    public override JsonObject Arrange(ScenarioContext context)
    {
        if (_build.WarmsUp)
        {
            WarmUp();
        }

        JsonArray crashes = [];
        foreach (CrashProgram program in _build.Programs())
        {
            program.Arrange();
            Started.Add(program);
            crashes.Add((JsonNode)Hold(program));
        }

        return new JsonObject { ["crashes"] = crashes };
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => CrashFacts.Findings(facts, Problem);

    /// <summary>Runs repaired programs until the runtime has compiled what they run at the highest tier.</summary>
    private void WarmUp()
    {
        IReadOnlyList<CrashProgram> programs = _build.Programs();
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

    /// <summary>Runs a program on a thread of its own until its exception is held, and returns the program's label.</summary>
    private static JsonObject Hold(CrashProgram program)
    {
        var never = new ManualResetEventSlim();
        Exception? held = null;
        int threadId = 0;
        bool Wait(Exception exception)
        {
            program.AfterThrow();
            threadId = Environment.CurrentManagedThreadId;
            Volatile.Write(ref held, exception);
            never.Wait();
            return false;
        }

        // The context of the thread flows to the pool's threads that go on with its async methods.
        AsyncLocal<CrashProgram> running = new();
        if (program.HeldAtThrow)
        {
            AppDomain.CurrentDomain.FirstChanceException += (_, thrown) =>
            {
                if (running.Value == program && thrown.Exception.GetType().FullName == program.Label.Exception)
                {
                    Wait(thrown.Exception);
                }
            };
        }

        ScenarioContext.StartThread(program.Name, () =>
        {
            running.Value = program;
            try
            {
                program.Run();
            }
            catch (Exception exception) when (Wait(exception))
            {
            }
        }, StackSize);
        ScenarioContext.WaitUntil(() => Volatile.Read(ref held) is not null, $"{program.Name} crashes");
        return CrashFacts.Of(program, threadId, held!.GetType().FullName!);
    }
}
