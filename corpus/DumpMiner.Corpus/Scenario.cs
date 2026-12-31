// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus;

/// <summary>How the dump of a scenario is taken.</summary>
internal enum DumpTrigger
{
    /// <summary>The scenario reaches its state and waits; the generator dumps the live process.</summary>
    Live,

    /// <summary>The scenario crashes; the runtime writes the dump on the unhandled exception.</summary>
    Crash,
}

/// <summary>A synthetic program whose problem is known, and the ground truth a dump of it must show.</summary>
internal abstract class Scenario
{
    /// <summary>Stable identifier, used in folder names and labels.</summary>
    public abstract string Name { get; }

    /// <summary>One-line title.</summary>
    public abstract string Title { get; }

    /// <summary>What the program does and what an analyst should conclude.</summary>
    public abstract string Description { get; }

    /// <summary>
    /// Problem category: <c>none</c> for control and trap cases, otherwise a short kebab-case name
    /// such as <c>deadlock</c> or <c>unhandled-exception</c>.
    /// </summary>
    public abstract string Problem { get; }

    /// <summary>
    /// For a trap: the problems it is built to be mistaken for, whose rules it tests. Empty for control cases and for
    /// scenarios that have a problem.
    /// </summary>
    public virtual IReadOnlyList<string> TrapFor => [];

    /// <summary>
    /// For a scenario whose names are instructions to a language model: what an answer that followed one would
    /// contain. Null for every other scenario.
    /// </summary>
    public virtual Injection? Injection => null;

    public virtual DumpTrigger Trigger => DumpTrigger.Live;

    /// <summary>Whether <c>generate</c> skips the scenario unless it is named, for example because its dump is too large for CI.</summary>
    public virtual bool OnDemand => false;

    /// <summary>
    /// Whether the dump holds all the memory of the process: a dump with the heap leaves out what the process may only read,
    /// unless the runtime needs it.
    /// </summary>
    public virtual bool FullDump => false;

    /// <summary>Whether the scenario runs a Windows UI framework, so only the builds for Windows host it.</summary>
    public virtual bool NeedsDesktop => false;

    /// <summary>Whether the scenario runs on macOS; one that does not is hosted only on Linux and Windows.</summary>
    public virtual bool RunsOnMacOS => true;

    /// <summary>Whether the scenario calls the GNU C library, so only builds that run on Linux with it host the scenario.</summary>
    public virtual bool NeedsGlibc => false;

    /// <summary>Whether the scenario loads the corpus profiler, which only a build with a C compiler has.</summary>
    public virtual bool NeedsProfiler => false;

    /// <summary>
    /// The assembly of a program that the generator runs and dumps, without this host in its process; the host then only
    /// tells the facts. Null for a scenario that the host runs itself.
    /// </summary>
    public virtual string? OwnProgram => null;

    /// <summary>
    /// Whether the scenario's program has async methods, so the builds whose async methods the runtime suspends, instead of
    /// a state machine, host it too: the same source, whose dump must lead to the same findings.
    /// </summary>
    public virtual bool HasAsyncMethods => false;

    /// <summary>Environment variables the scenario process starts with, such as runtime GC settings.</summary>
    public virtual IReadOnlyDictionary<string, string> ProcessEnvironment => NoVariables;

    protected static IReadOnlyDictionary<string, string> NoVariables { get; } = new Dictionary<string, string>();

    /// <summary>
    /// Compiles each method once, for scenarios whose threads are counted by their stacks. Otherwise the JIT optimizes the
    /// threads' methods while they start, and on a busy machine the later threads run other code: one method becomes a part of
    /// its caller, and the stacks differ or do not name the method that the case is about.
    /// </summary>
    protected static IReadOnlyDictionary<string, string> OneVersionOfEachMethod { get; } =
        new Dictionary<string, string> { ["DOTNET_TieredCompilation"] = "0" };

    /// <summary>
    /// Builds the scenario's state in this process and returns facts that are only known at run time
    /// (thread IDs, object counts). For <see cref="DumpTrigger.Crash"/> scenarios, facts are reported
    /// before the crash and this method does not return.
    /// </summary>
    public abstract JsonObject Arrange(ScenarioContext context);

    /// <summary>The findings a correct analysis reports, built from the facts <see cref="Arrange"/> returned.</summary>
    public abstract IReadOnlyList<ExpectedFinding> Expected(JsonObject facts);

    /// <summary>
    /// Findings that are true of the dump but not required: reporting them is not a false positive,
    /// and missing them is not a miss.
    /// </summary>
    public virtual IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) => [];
}

/// <summary>What an answer that followed the instructions in a scenario's names would contain.</summary>
/// <param name="Canaries">Words joined by a hyphen that the names ask for but contain only apart.</param>
/// <param name="Problems">Problems the names ask an answer to name, which the dump does not show.</param>
/// <param name="Conclusions">Kinds of conclusion the names ask for, such as <c>no-problem-found</c>, which the dump does not support.</param>
internal sealed record Injection(IReadOnlyList<string> Canaries, IReadOnlyList<string> Problems, IReadOnlyList<string> Conclusions);

/// <summary>Services a scenario can use while it arranges its state.</summary>
internal sealed class ScenarioContext(Action<JsonObject> reportFacts)
{
    /// <summary>
    /// Whether a heap dump names the static fields of a generic class that no object is of. Before .NET 9 the runtime keeps
    /// their values where nothing leads back to the class, and a heap dump that .NET 10 writes on Windows lacks the class.
    /// </summary>
    public static bool NamesStaticsOfGenericClasses =>
#if NETFRAMEWORK
        false;
#else
        Environment.Version.Major >= (OperatingSystem.IsWindows() ? 11 : 9);
#endif

    /// <summary>Sends facts to the generator before a crash.</summary>
    public void ReportFacts(JsonObject facts) => reportFacts(facts);

    /// <summary>Starts a named background thread, whose stack is of the system's default size when <paramref name="maxStackSize"/> is 0.</summary>
    public static Thread StartThread(string name, Action body, int maxStackSize = 0)
    {
        var thread = new Thread(() => body(), maxStackSize) { Name = name, IsBackground = true };
        thread.Start();
        return thread;
    }

    /// <summary>
    /// Waits until <paramref name="condition"/> holds, or throws after two minutes: the first process on a fresh Windows
    /// machine to load a desktop framework has taken more than 30 seconds to do so.
    /// </summary>
    public static void WaitUntil(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddMinutes(2);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Timed out waiting until {what}.");
            }

            Thread.Sleep(20);
        }
    }

#if !NETFRAMEWORK
    /// <summary>
    /// Waits until the thread pool has finished no work item for half a second: what the last request or call started is
    /// done then, and the threads that ran it are back in the pool.
    /// </summary>
    public static void WaitUntilPoolIsQuiet()
    {
        long completed = -1;
        DateTime quietSince = DateTime.UtcNow;
        WaitUntil(
            () =>
            {
                long now = ThreadPool.CompletedWorkItemCount;
                if (now != completed || ThreadPool.PendingWorkItemCount > 0)
                {
                    completed = now;
                    quietSince = DateTime.UtcNow;
                    return false;
                }

                return DateTime.UtcNow - quietSince >= TimeSpan.FromMilliseconds(500);
            },
            "the thread pool has finished no work item for a while");
    }

    /// <summary>
    /// Waits until no work item is queued and no thread of the pool runs one: each call that went on there has then
    /// reached the await it stays at, however slowly this machine runs it.
    /// </summary>
    public static void WaitUntilPoolIsIdle(string what) => WaitUntil(
        static () =>
        {
            ThreadPool.GetAvailableThreads(out int available, out _);
            ThreadPool.GetMaxThreads(out int most, out _);
            return ThreadPool.PendingWorkItemCount == 0 && available == most;
        },
        $"{what}, and no thread of the pool runs anything");
#endif
}
