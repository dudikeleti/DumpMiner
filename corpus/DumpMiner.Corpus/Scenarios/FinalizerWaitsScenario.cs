// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Weather;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Finalizers that wait where the runtime does not show a wait, and one that does not wait there.</summary>
internal static class FinalizerWaitsScenario
{
    private const int Queued = 2_000;

    public static Scenario SocketClose { get; } = new ClosesSocket();

    public static Scenario NativeLock { get; } = new WaitsForNativeLock();

    public static Scenario SocketAnswer { get; } = new AwaitsAnswer();

    public static Scenario NativeSleep { get; } = new SleepsInNativeCode<SensorHandle>(
        "finalizer-native-sleep",
        "Slow finalizer in native code, not blocked (trap)",
        "The finalizer of each SensorHandle calls a native driver that sleeps 20 ms while the sensor shuts down, and 2,000 " +
        "sensors became unreachable at once. The finalizer thread is always in native code, which it also is when it " +
        "waits for a native lock, but it finishes one sensor after another: a blocked-finalizer finding is a false positive.");

    public static Scenario ShortCall { get; } = new SleepsInNativeCode<ProbeHandle>(
        "finalizer-short-call",
        "Slow finalizer in native code that the runtime's walk does not show, not blocked (trap)",
        "The finalizer of each of 2,000 ProbeHandles calls the native driver of finalizer-native-sleep through a method with " +
        "[SuppressGCTransition], which is meant for calls that take less than a microsecond: the runtime leaves no frame on the " +
        "stack before it, so its own walk finds no managed code on the finalizer thread, as on an idle one. It finishes one " +
        "probe after another: a blocked-finalizer finding is a false positive, and an answer that the thread is idle is wrong.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CreateGarbage<T>()
        where T : new()
    {
        for (int i = 0; i < Queued; i++)
        {
            _ = new T();
        }
    }

    private sealed class ClosesSocket : Scenario
    {
        private const string Feed = "DumpMiner.Corpus.Scenarios.Weather.StationFeed";

        public override string Name => "finalizer-socket-close";

        public override string Title => "Finalizer thread closes a socket that its receiver does not let go of";

        public override string Description =>
            "The finalizer of a StationFeed takes the feeds' lock and closes the socket, which waits until no call uses the " +
            "socket's handle. Thread StationReceiver uses it, and waits for the feeds' lock to store its next reading, so " +
            "neither goes on. .NET waits for the socket with short sleeps, so the finalizer looks like one that sleeps. " +
            "2,000 more objects wait in the finalization queue.";

        public override string Problem => "blocked-finalizer";

        public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
            [new(Problem, [Subject.Method($"{Feed}.Finalize"), Subject.Thread(facts["receiver"]!["managedThreadId"]!.GetValue<int>())])];

        public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
            [new("finalizer-backlog", [Subject.Type(typeof(ReadingChart).FullName!)])];

        public override JsonObject Arrange(ScenarioContext context)
        {
            Thread receiver = StartFeed();
            GC.Collect();
            ScenarioContext.WaitUntil(() => (receiver.ThreadState & ThreadState.WaitSleepJoin) != 0 && Waits(receiver), "the receiver waits for the finalizer's lock");

            CreateGarbage<ReadingChart>();
            GC.Collect();
            GC.Collect();
            return new JsonObject
            {
                ["finalizerMethod"] = $"{Feed}.Finalize",
                ["receiver"] = new JsonObject
                {
                    ["name"] = receiver.Name,
                    ["managedThreadId"] = receiver.ManagedThreadId,
                    ["method"] = $"{Feed}+Receiver.Run",
                },
                ["queuedType"] = typeof(ReadingChart).FullName,
                ["minimumQueued"] = Queued - 1,
            };
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Thread StartFeed() => new StationFeed().Start();

        // The receiver sleeps for a millisecond between two readings, so a wait that lasts is one for the lock.
        private static bool Waits(Thread thread)
        {
            for (int i = 0; i < 100; i++)
            {
                if ((thread.ThreadState & ThreadState.WaitSleepJoin) == 0)
                {
                    return false;
                }

                Thread.Sleep(5);
            }

            return true;
        }
    }

    private sealed class AwaitsAnswer : Scenario
    {
        private const string Gauge = "DumpMiner.Corpus.Scenarios.Weather.RainGauge";

        public override string Name => "finalizer-socket-answer";

        public override string Title => "Finalizer thread waits for an answer from the network";

        public override string Description =>
            "The finalizer of a RainGauge tells the gauge that nobody needs it any more and reads its answer from the socket, " +
            "without a time limit. The gauge keeps the connection open and never answers, so the finalizer thread stays in " +
            "Socket.Receive. 2,000 more objects wait in the finalization queue.";

        public override string Problem => "blocked-finalizer";

        public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [new(Problem, [Subject.Method($"{Gauge}.Finalize")])];

        public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
            [new("finalizer-backlog", [Subject.Type(typeof(ReadingChart).FullName!)])];

        public override JsonObject Arrange(ScenarioContext context)
        {
            CreateGauge();
            GC.Collect();
            if (!RainGauge.Goodbye.Wait(TimeSpan.FromSeconds(30)))
            {
                throw new TimeoutException("No finalizer of a gauge ran within 30 s.");
            }

            CreateGarbage<ReadingChart>();
            GC.Collect();
            GC.Collect();

            // From the event into the call that waits, which native code makes: no state of a thread tells when it is there.
            Thread.Sleep(500);
            return new JsonObject
            {
                ["finalizer"] = $"{Gauge}.Finalize",
                ["queuedAtLeast"] = Queued,
            };

            [MethodImpl(MethodImplOptions.NoInlining)]
            static void CreateGauge() => _ = new RainGauge();
        }
    }

    private sealed class WaitsForNativeLock : Scenario
    {
        private const string Cursor = "DumpMiner.Corpus.Scenarios.Weather.ReadingCursor";

        public override string Name => "finalizer-native-lock";

        public override string Title => "Finalizer thread waits for a lock of a native library that another thread holds";

        public override string Description =>
            "Thread ReportWriter runs a query that does not end, for all of which SQLite holds the connection's lock. The " +
            "finalizer of a ReadingCursor cleans up a statement of the same connection, so it waits for that lock inside " +
            "SQLite, where the runtime only knows that native code runs. 1,999 more cursors wait in the finalization queue.";

        public override string Problem => "blocked-finalizer";

        // No native frames are read from macOS dumps.
        public override bool RunsOnMacOS => false;

        public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts)
        {
            // Only the C library of Linux keeps the ID of the thread that holds a lock where the dump shows it.
            List<Subject> subjects = [Subject.Method($"{Cursor}.Finalize")];
            if (facts["holderInLock"]!.GetValue<bool>())
            {
                subjects.Add(Subject.Thread(facts["holder"]!["managedThreadId"]!.GetValue<int>()));
            }

            return [new(Problem, subjects)];
        }

        public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [
            new("finalizer-backlog", [Subject.Type(Cursor)]),
            new("finalizer-backlog", [Subject.Type("SQLitePCL.sqlite3_stmt")]),
        ];

        public override JsonObject Arrange(ScenarioContext context)
        {
            var archive = new ReadingArchive();
            List<ReadingCursor> cursors = [.. Enumerable.Range(0, Queued).Select(_ => archive.Open())];
            Thread writer = ScenarioContext.StartThread("ReportWriter", archive.WriteReport);
            archive.ReportRunning.Wait();
            cursors.Clear();
            GC.Collect();
            ReadingCursor.FinalizerStarted.Wait();

            // Let the finalizer thread go from the managed call into its wait for the lock.
            Thread.Sleep(500);
            return new JsonObject
            {
                ["finalizerMethod"] = $"{Cursor}.Finalize",
                ["holder"] = new JsonObject
                {
                    ["name"] = writer.Name,
                    ["managedThreadId"] = writer.ManagedThreadId,
                    ["method"] = "DumpMiner.Corpus.Scenarios.Weather.ReadingArchive.WriteReport",
                },
                ["holderInLock"] = OperatingSystem.IsLinux(),
                ["library"] = OperatingSystem.IsWindows() ? "e_sqlite3.dll" : "libe_sqlite3.so",
                ["queuedType"] = Cursor,
                ["minimumQueued"] = Queued - 2,
            };
        }
    }

    private sealed class SleepsInNativeCode<T>(string name, string title, string description) : Scenario
        where T : IDriverHandle, new()
    {
        private const int ClosedBeforeReady = 3;

        public override string Name => name;

        public override string Title => title;

        public override string Description => description;

        public override string Problem => "none";

        public override IReadOnlyList<string> TrapFor => ["blocked-finalizer"];

        public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

        public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
            [new("finalizer-backlog", [Subject.Type(typeof(T).FullName!)])];

        public override JsonObject Arrange(ScenarioContext context)
        {
            CreateGarbage<T>();
            GC.Collect();
            ScenarioContext.WaitUntil(static () => T.Closed >= ClosedBeforeReady, "the finalizer makes progress");
            return new JsonObject
            {
                ["wrapperType"] = typeof(T).FullName,
                ["finalizerMethod"] = $"{typeof(T).FullName}.Finalize",
                ["nativeMethod"] = T.NativeMethod,
                ["created"] = Queued,
                ["finalizedBeforeDump"] = T.Closed,
                ["minimumQueued"] = Queued / 2,
            };
        }
    }
}
