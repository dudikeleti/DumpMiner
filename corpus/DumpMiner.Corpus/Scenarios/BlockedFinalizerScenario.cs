// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>A finalizer blocks forever, so every later finalizable object waits in the queue.</summary>
internal sealed class BlockedFinalizerScenario(
    string name,
    string title,
    string description,
    Type wrapperType,
    Func<object> newWrapper,
    ManualResetEventSlim finalizerStuck) : Scenario
{
    private const int Queued = 10_000;

    private readonly Type _wrapperType = wrapperType;
    private readonly Func<object> _newWrapper = newWrapper;
    private readonly ManualResetEventSlim _finalizerStuck = finalizerStuck;

    public static BlockedFinalizerScenario OnEvent { get; } = new(
        "blocked-finalizer",
        "Finalizer thread blocked, finalization queue growing",
        "The finalizer of one NativeHandleWrapper waits for an event that is never set, which blocks the " +
        "runtime's single finalizer thread. 10,000 more wrappers become unreachable after that; they sit in " +
        "the finalization queue and their memory is never reclaimed.",
        typeof(Interop.NativeHandleWrapper),
        static () => new Interop.NativeHandleWrapper(),
        Interop.NativeHandleWrapper.FinalizerBlocked);

    public static BlockedFinalizerScenario AsleepForGood { get; } = new(
        "finalizer-asleep",
        "Finalizer thread asleep for good, finalization queue growing",
        "The finalizer of one SpoolFileHandle calls Thread.Sleep(Timeout.Infinite) to wait until the print " +
        "spooler interrupts it, which nothing ever does, so the runtime's single finalizer thread sleeps for " +
        "good. 10,000 more handles become unreachable after that and wait in the finalization queue.",
        typeof(Interop.SpoolFileHandle),
        static () => new Interop.SpoolFileHandle(),
        Interop.SpoolFileHandle.FinalizerAsleep);

    public override string Name { get; } = name;

    public override string Title { get; } = title;

    public override string Description { get; } = description;

    public override string Problem => "blocked-finalizer";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Method(facts["blockingMethod"]!.GetValue<string>())])];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [new("finalizer-backlog", [Subject.Type(facts["blockedType"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        CreateGarbage(1);
        GC.Collect();
        ScenarioContext.WaitUntil(() => _finalizerStuck.IsSet, "the finalizer thread is stuck");

        CreateGarbage(Queued);
        GC.Collect();
        GC.Collect();

        return new JsonObject
        {
            ["blockedType"] = _wrapperType.FullName,
            ["blockingMethod"] = $"{_wrapperType.FullName}.Finalize",
            ["minimumQueued"] = Queued,
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CreateGarbage(int count)
    {
        for (int i = 0; i < count; i++)
        {
            _ = _newWrapper();
        }
    }
}
