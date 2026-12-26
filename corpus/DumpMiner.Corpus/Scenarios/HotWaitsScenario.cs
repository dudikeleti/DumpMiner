// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Control case: threads that wait in calls that the program has made often. The runtime has compiled these again by then,
/// with the calls inside them in one piece, so the frames that name the wait can be gone.
/// </summary>
internal sealed class HotWaitsScenario : Scenario
{
    // Long enough for the runtime to count the calls, to compile them with a profile, and to compile them again with it.
    private static readonly TimeSpan WarmUp = TimeSpan.FromSeconds(4);
    private const int MinRounds = 200;

    // A dump holds the stacks, which are of 8 MB each on Linux without this.
    private const int StackSize = 256 * 1024;

    public override string Name => "hot-waits";

    public override string Title => "Threads that wait in calls that the runtime has optimized (control)";

    public override string Description =>
        "Fifteen threads wait, each in its own way: for a task in Wait, Result, GetResult, WaitAll and WaitAny, for a lock with Monitor and with " +
        "System.Threading.Lock, for an event, a semaphore, a countdown, a pulse, an item of a BlockingCollection and another thread, and in Sleep. Each " +
        "made the same call hundreds of times before, for a millisecond, so the runtime runs it in optimized code. Each waits for something of its own that " +
        "does not come. There is no problem to find; any finding on this dump is a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        (string Kind, Action Start)[] waits =
        [
            ("task", static () => HotWaits.Repeat(static last => HotWaits.WaitForTask(HotWaits.Later(last)))),
            ("task", static () => HotWaits.Repeat(static last => HotWaits.ReadResult(HotWaits.Later(last)))),
            ("task", static () => HotWaits.Repeat(static last => HotWaits.GetResult(HotWaits.Later(last)))),
            ("task", static () => HotWaits.Repeat(static last => HotWaits.WaitForAll([HotWaits.Later(last), Task.CompletedTask]))),
            ("task", static () => HotWaits.Repeat(static last => HotWaits.WaitForAny([HotWaits.Later(last), HotWaits.Later(last)]))),
            ("wait", static () => HotWaits.Repeat(static last => HotWaits.WaitForEvent(HotWaits.Signalled(new ManualResetEventSlim(), static e => e.Set(), last)))),
            ("wait", static () => HotWaits.Repeat(static last => HotWaits.WaitForHandle(HotWaits.Signalled(new AutoResetEvent(false), static e => e.Set(), last)))),
            ("wait", static () => HotWaits.Repeat(static last => HotWaits.WaitForSemaphore(HotWaits.Signalled(new SemaphoreSlim(0), static s => s.Release(), last)))),
            ("wait", static () => HotWaits.Repeat(static last => HotWaits.WaitForCountdown(HotWaits.Signalled(new CountdownEvent(1), static c => c.Signal(), last)))),
            ("wait", static () => HotWaits.Repeat(static last => HotWaits.TakeItem(HotWaits.Signalled(new BlockingCollection<string>(), static c => c.Add("item"), last)))),
            ("wait", static () => HotWaits.Repeat(static last => HotWaits.WaitForPulse(new object(), last))),
            ("lock", static () => HotWaits.Repeat(static last => HotWaits.EnterMonitor(HotWaits.HeldMonitor(last)))),
            ("lock", static () => HotWaits.Repeat(static last => HotWaits.EnterLock(HotWaits.HeldLock(last)))),
            ("join", static () => HotWaits.Repeat(static last => HotWaits.JoinThread(ScenarioContext.StartThread("Joined", () => Thread.Sleep(last ? Timeout.Infinite : 1), StackSize)))),
            ("sleep", static () => HotWaits.Repeat(static last => HotWaits.Sleep(last ? TimeSpan.FromHours(1) : TimeSpan.FromMilliseconds(1)))),
        ];

        Thread[] threads = [.. waits.Select(static (wait, i) => ScenarioContext.StartThread($"Waiter-{i}", wait.Start, StackSize))];
        ScenarioContext.WaitUntil(() => HotWaits.Last == waits.Length, "each thread has made its last call");
        ScenarioContext.WaitUntil(() => threads.All(static t => (t.ThreadState & ThreadState.WaitSleepJoin) != 0), "each thread waits");
        ScenarioContext.WaitUntilPoolIsQuiet();

        return new JsonObject
        {
            ["waits"] = new JsonArray([.. threads.Select((thread, i) => (JsonNode)new JsonObject { ["managedThreadId"] = thread.ManagedThreadId, ["kind"] = waits[i].Kind })]),
        };
    }

    /// <summary>One call of the program for each way to wait.</summary>
    private static class HotWaits
    {
        private static int s_last;

        /// <summary>How many threads have made their last call.</summary>
        public static int Last => Volatile.Read(ref s_last);

        public static void Repeat(Action<bool> wait)
        {
            DateTime until = DateTime.UtcNow + WarmUp;
            for (int round = 0; round < MinRounds || DateTime.UtcNow < until; round++)
            {
                wait(false);
            }

            Interlocked.Increment(ref s_last);
            wait(true);
        }

        public static async Task<int> Later(bool never)
        {
            await Task.Delay(never ? Timeout.Infinite : 1).ConfigureAwait(false);
            return 1;
        }

        public static T Signalled<T>(T signal, Action<T> give, bool never)
        {
            if (!never)
            {
                _ = Task.Delay(1).ContinueWith(_ => give(signal), TaskScheduler.Default);
            }

            return signal;
        }

        public static object HeldMonitor(bool forGood)
        {
            object gate = new();
            using var taken = new ManualResetEventSlim();
            ScenarioContext.StartThread("Holder", () =>
            {
                lock (gate)
                {
                    taken.Set();
                    Thread.Sleep(forGood ? Timeout.Infinite : 1);
                }
            }, StackSize);
            taken.Wait();
            return gate;
        }

        public static Lock HeldLock(bool forGood)
        {
            Lock gate = new();
            using var taken = new ManualResetEventSlim();
            ScenarioContext.StartThread("Holder", () =>
            {
                lock (gate)
                {
                    taken.Set();
                    Thread.Sleep(forGood ? Timeout.Infinite : 1);
                }
            }, StackSize);
            taken.Wait();
            return gate;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void WaitForTask(Task task) => task.Wait();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int ReadResult(Task<int> task) => task.Result;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int GetResult(Task<int> task) => task.GetAwaiter().GetResult();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void WaitForAll(Task[] tasks) => Task.WaitAll(tasks);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int WaitForAny(Task[] tasks) => Task.WaitAny(tasks);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void WaitForEvent(ManualResetEventSlim signal) => signal.Wait();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void WaitForHandle(AutoResetEvent signal) => signal.WaitOne();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void WaitForSemaphore(SemaphoreSlim signal) => signal.Wait();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void WaitForCountdown(CountdownEvent signal) => signal.Wait();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string TakeItem(BlockingCollection<string> items) => items.Take();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void WaitForPulse(object signal, bool never)
        {
            lock (signal)
            {
                Monitor.Wait(signal, never ? Timeout.Infinite : 1);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void EnterMonitor(object gate)
        {
            Monitor.Enter(gate);
            Monitor.Exit(gate);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void EnterLock(Lock gate)
        {
            gate.Enter();
            gate.Exit();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void JoinThread(Thread thread) => thread.Join();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Sleep(TimeSpan duration) => Thread.Sleep(duration);
    }
}
