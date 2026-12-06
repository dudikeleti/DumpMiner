// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>A finalizer waits for a lock that another thread holds forever.</summary>
internal sealed class FinalizerLockWaitScenario : Scenario
{
    private const int Queued = 10_000;

    public override string Name => "finalizer-lock-wait";

    public override string Title => "Finalizer thread blocked on a lock held by another thread";

    public override string Description =>
        "Thread RegistryCompactor holds the HandleRegistry lock while it waits for a signal that never comes. The " +
        "finalizer of RegisteredHandle takes the same lock, so the runtime's single finalizer thread blocks behind " +
        "RegistryCompactor, and 10,000 more handles wait in the finalization queue. The fix belongs in the thread " +
        "that holds the lock, so a correct finding names it.";

    public override string Problem => "blocked-finalizer";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        new(Problem, [
            Subject.Method(facts["finalizerMethod"]!.GetValue<string>()),
            Subject.Thread(facts["owner"]!["managedThreadId"]!.GetValue<int>())]),
    ];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
    [
        new("finalizer-backlog", [Subject.Type(facts["queuedType"]!.GetValue<string>())]),
        new("lock-contention", [Subject.Type(facts["lockType"]!.GetValue<string>())]),
    ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        using var locked = new ManualResetEventSlim();
        var never = new ManualResetEventSlim();
        int ownerId = 0;
        var owner = ScenarioContext.StartThread("RegistryCompactor", () =>
        {
            ownerId = Environment.CurrentManagedThreadId;
            Registry.HandleRegistry.Shared.Compact(locked, never);
        });
        locked.Wait();

        CreateGarbage(1);
        GC.Collect();
        Registry.RegisteredHandle.FinalizerStarted.Wait();

        // Let the finalizer thread go from spinning to blocking on the lock.
        Thread.Sleep(500);
        CreateGarbage(Queued);
        GC.Collect();
        GC.Collect();

        return new JsonObject
        {
            ["lockType"] = typeof(Registry.HandleRegistry).FullName,
            ["finalizerMethod"] = "DumpMiner.Corpus.Scenarios.Registry.RegisteredHandle.Finalize",
            ["owner"] = new JsonObject
            {
                ["name"] = owner.Name,
                ["managedThreadId"] = ownerId,
                ["method"] = "DumpMiner.Corpus.Scenarios.Registry.HandleRegistry.Compact",
            },
            ["queuedType"] = typeof(Registry.RegisteredHandle).FullName,
            ["minimumQueued"] = Queued,
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CreateGarbage(int count)
    {
        for (int i = 0; i < count; i++)
        {
            _ = new Registry.RegisteredHandle();
        }
    }
}
