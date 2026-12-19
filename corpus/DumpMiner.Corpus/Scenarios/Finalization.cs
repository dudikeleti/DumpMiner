// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.ConstrainedExecution;

namespace DumpMiner.Corpus.Scenarios.Finalization;

/// <summary>A finalizer that blocks the finalizer thread until it is released, so that objects wait in the queue.</summary>
internal sealed class Gate
{
    public static readonly ManualResetEventSlim Entered = new();
    public static ManualResetEventSlim Release = new();

    ~Gate()
    {
        ManualResetEventSlim release = Release;
        Entered.Set();
        release.Wait();
    }
}

/// <summary>
/// Where the finalizers of a round write the order they ran in, without allocating: a new object with a finalizer, or
/// a collection, while the round runs would change the order the queue holds.
/// </summary>
internal static class Ran
{
    private static readonly int[] Order = new int[64];
    private static int count;

    public static void Add(int id) => Order[Interlocked.Increment(ref count) - 1] = id;

    public static int[] TakeAll() => Order[..Interlocked.Exchange(ref count, 0)];
}

/// <summary>An object with an ordinary finalizer, which notes its index when it runs.</summary>
internal sealed class Queued(int index)
{
    public int Index = index;

    ~Queued() => Ran.Add(Index);
}

/// <summary>An object with a critical finalizer, which the finalizer thread runs after every ordinary one.</summary>
internal sealed class CriticalQueued(int index) : CriticalFinalizerObject
{
    public int Index = index;

    ~CriticalQueued() => Ran.Add(Index);
}

/// <summary>A round of finalizable garbage, in a fixed mix of kinds, queued behind a finalizer thread held in a gate.</summary>
internal static class Round
{
    /// <summary>The kind of each object, by index: N ordinary, C critical, S ordinary whose finalizer is turned off once it is ready.</summary>
    public const string Pattern = "NNCNSCNNCNCN";

    /// <summary>
    /// Blocks the finalizer thread in a gate's finalizer, then makes the round's garbage and has a collection find it,
    /// which queues it for the blocked thread; then turns off the finalizer of the object marked S.
    /// </summary>
    public static void Fill()
    {
        Gate.Release = new ManualResetEventSlim();
        Gate.Entered.Reset();
        MakeGate();
        GC.Collect();
        ScenarioContext.WaitUntil(() => Gate.Entered.IsSet, "the finalizer thread waits in a gate");

        WeakReference suppressed = Make();
        GC.Collect();

        // Ready now, and still reachable through a weak reference that tracks resurrection: turn its finalizer off.
        GC.SuppressFinalize(suppressed.Target ?? throw new InvalidOperationException("The object to suppress was collected."));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void MakeGate() => _ = new Gate();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Make()
    {
        WeakReference? suppressed = null;
        for (int i = 0; i < Pattern.Length; i++)
        {
            object made = Pattern[i] == 'C' ? new CriticalQueued(i) : new Queued(i);
            if (Pattern[i] == 'S')
            {
                suppressed = new WeakReference(made, trackResurrection: true);
            }
        }

        return suppressed!;
    }
}
