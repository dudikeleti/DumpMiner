// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Control case: a healthy process with nothing wrong.</summary>
internal sealed class IdleScenario : Scenario
{
    // The element of the worker's buffer its stack points at.
    private const int LookalikeIndex = 4;

    public override string Name => "idle";

    public override string Title => "Healthy idle process (control)";

    public override string Description =>
        "A process that starts a worker thread waiting for work and does nothing else. " +
        "There is no problem to find; any finding on this dump is a false positive. " +
        "The worker's stack holds a pointer into a buffer of numbers, at an element that holds the method table of " +
        "System.Object, as stale contents of a reused buffer can: no object starts there. Only that stack references " +
        "the work item the worker holds.";

    public override string Problem => "none";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var work = new ManualResetEventSlim();
        long[] buffer = new long[2 * LookalikeIndex];
        buffer[LookalikeIndex] = (long)typeof(object).TypeHandle.Value;

        // Pinned for the life of the process, so the address the facts give stays where the element is.
        GCHandle pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        ulong lookalike = (ulong)pin.AddrOfPinnedObject().ToInt64() + (LookalikeIndex * sizeof(long));

        Thread worker = ScenarioContext.StartThread("Worker", () => Wait(work, buffer));
        ScenarioContext.WaitUntil(() => (worker.ThreadState & ThreadState.WaitSleepJoin) != 0, "the worker waits for work");
        return new JsonObject
        {
            ["worker"] = new JsonObject { ["name"] = worker.Name, ["managedThreadId"] = worker.ManagedThreadId },
            ["lookalikeAddress"] = lookalike,
            ["lookalikeType"] = typeof(object).FullName,
            ["stackOnlyType"] = typeof(WorkItem).FullName,
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Wait(ManualResetEventSlim work, long[] buffer)
    {
        var item = new WorkItem();
        ref long element = ref buffer[LookalikeIndex];
        work.Wait();

        // Never runs; it keeps the item and the pointer into the buffer live while the worker waits.
        element++;
        GC.KeepAlive(item);
    }

    private sealed class WorkItem;
}
