// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Control case: one object in each state an object header can be in, so that a dump shows every layout of the header
/// word and of a sync block next to the values that put it there.
/// </summary>
internal sealed class ObjectHeadersScenario : Scenario
{
    public const int ThinLockAcquisitions = 3;
    public const int HashedThenLockedAcquisitions = 2;

    public override string Name => "object-headers";

    public override string Title => "One object in each header state (control)";

    public override string Description =>
        "Specimens.Untouched has an empty header. Thread Clerk holds Specimens.ThinLocked three times, a thin lock, " +
        "and Specimens.HashedThenLocked twice after its hash code was taken, which moves the hash code and the lock " +
        "into a sync block. Specimens.Hashed keeps its hash code in its header. Thread Holder holds Specimens.Contended " +
        "and thread Queued waits to take it; thread Sleeper waits in Monitor.Wait on Specimens.Waited, which it does not " +
        "hold while it waits. GC.SuppressFinalize was called on Specimens.Suppressed. On .NET Framework the shelf's " +
        "strings show the runtime's note of their characters. The threads wait on purpose: nothing is wrong.";

    public override string Problem => "none";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [new("lock-contention", [Subject.Type(typeof(Specimens.Contended).FullName!)])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var shelf = Specimens.Shelf.Stock();
        int hashed = RuntimeHelpers.GetHashCode(shelf.Hashed);
        int hashedThenLocked = RuntimeHelpers.GetHashCode(shelf.HashedThenLocked);
        GC.SuppressFinalize(shelf.Suppressed);
        Specimens.Shelf.NoteCharacters(shelf);

        using var clerkHolds = new ManualResetEventSlim();
        using var holderHolds = new ManualResetEventSlim();
        int clerk = 0, holder = 0, queued = 0, sleeper = 0;
        ScenarioContext.StartThread("Clerk", () =>
        {
            clerk = Environment.CurrentManagedThreadId;
            Specimens.Desk.Hold(shelf.ThinLocked, ThinLockAcquisitions, () => Specimens.Desk.Hold(shelf.HashedThenLocked, HashedThenLockedAcquisitions, clerkHolds.Set));
        });
        ScenarioContext.StartThread("Holder", () =>
        {
            holder = Environment.CurrentManagedThreadId;
            Specimens.Desk.Hold(shelf.Contended, 1, holderHolds.Set);
        });
        clerkHolds.Wait();
        holderHolds.Wait();

        var queuedThread = ScenarioContext.StartThread("Queued", () =>
        {
            queued = Environment.CurrentManagedThreadId;
            Specimens.Desk.Hold(shelf.Contended, 1, static () => { });
        });
        var sleeperThread = ScenarioContext.StartThread("Sleeper", () =>
        {
            sleeper = Environment.CurrentManagedThreadId;
            Specimens.Desk.Sleep(shelf.Waited);
        });
        ScenarioContext.WaitUntil(
            () => (queuedThread.ThreadState & ThreadState.WaitSleepJoin) != 0 && (sleeperThread.ThreadState & ThreadState.WaitSleepJoin) != 0,
            "Queued and Sleeper are blocked");

        // Let Queued go from spinning to blocking on the contended lock.
        Thread.Sleep(500);

        return new JsonObject
        {
            ["clerk"] = clerk,
            ["holder"] = holder,
            ["queued"] = queued,
            ["sleeper"] = sleeper,
            ["thinLockAcquisitions"] = ThinLockAcquisitions,
            ["hashedThenLockedAcquisitions"] = HashedThenLockedAcquisitions,
            ["hashCodes"] = new JsonObject
            {
                [typeof(Specimens.Hashed).FullName!] = hashed,
                [typeof(Specimens.HashedThenLocked).FullName!] = hashedThenLocked,
            },
            ["shelfType"] = typeof(Specimens.Shelf).FullName,
        };
    }
}
