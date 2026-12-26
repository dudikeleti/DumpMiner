// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.CrashContract;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>One crash program in a process of its own, which its exception ends: the runtime writes the crash dump.</summary>
internal sealed class CrashProgramScenario(CrashBuild build, CrashProgram program) : Scenario
{
    /// <summary>The names of these scenarios.</summary>
    public const string NamePattern = "crashed-<build>-<program>";

    public static IEnumerable<CrashProgramScenario> All =>
        from build in new[] { CrashBuild.Debug, CrashBuild.Release, CrashBuild.Optimized }
        from program in build.Catalog.CreatePrograms()
        select new CrashProgramScenario(build, program);

    public override string Name => $"crashed-{build.Name}-{program.Name}";

    public override string Title => program.Title;

    public override string Description => $"{program.Title} Nothing catches the exception, so the runtime ends the process. {build.Description}";

    public override string Problem => "unhandled-exception";

    public override DumpTrigger Trigger => DumpTrigger.Crash;

    public override bool OnDemand => true;

    public override IReadOnlyDictionary<string, string> ProcessEnvironment => build.Environment;

    public override JsonObject Arrange(ScenarioContext context)
    {
        using var started = new ManualResetEventSlim();
        var proceed = new ManualResetEventSlim();
        int threadId = 0;
        program.Arrange();
        ScenarioContext.StartThread(program.Name, () =>
        {
            threadId = Environment.CurrentManagedThreadId;
            started.Set();
            proceed.Wait();
            Crash();
        });
        started.Wait();
        JsonObject crash = CrashFacts.Of(program, threadId, program.Label.Exception);
        JsonObject facts = new()
        {
            // As in the other scenarios with one crash.
            ["exceptionType"] = program.Label.Exception,
            ["throwingMethod"] = program.Label.Method,
            ["thread"] = crash["thread"]!.DeepClone(),
            ["crashes"] = new JsonArray(crash),
        };
        context.ReportFacts(facts);
        proceed.Set();
        Thread.Sleep(Timeout.Infinite);
        return facts;
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => CrashFacts.Findings(facts, Problem);

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) => [.. CrashFacts.Findings(facts, "exception-in-flight"), .. CrashFacts.MissingValues(facts)];

    private void Crash()
    {
        try
        {
            program.Run();
        }
        catch (Exception) when (GoOn())
        {
        }
    }

    // The filter runs before the runtime finds that nothing catches the exception.
    private bool GoOn()
    {
        program.AfterThrow();
        return false;
    }
}
