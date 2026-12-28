// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Reactive.Concurrency;
using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Workshop;

/// <summary>A fixed pool of dedicated threads that take print jobs from one queue.</summary>
internal static class PrintQueue
{
    /// <summary>Each thread's stack: small, as for threads that only wait.</summary>
    public const int StackBytes = 256 * 1024;

    private static readonly BlockingCollection<string> Jobs = [];
    private static readonly List<Thread> Workers = [];
    private static int _waiting;

    public static IReadOnlyList<Thread> Threads => Workers;

    /// <summary>A worker for busy days, which nothing has started; the runtime lists its thread all the same.</summary>
    public static Thread Spare { get; } = new(Work, StackBytes) { Name = "Spare print worker" };

    /// <summary>The workers that reached their wait for a job.</summary>
    public static int Waiting => Volatile.Read(ref _waiting);

    public static void Start(int workers)
    {
        for (int i = 0; i < workers; i++)
        {
            var thread = new Thread(Work, StackBytes) { Name = $"Print worker {i + 1}", IsBackground = true };
            Workers.Add(thread);
            thread.Start();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Work()
    {
        Interlocked.Increment(ref _waiting);
        foreach (string job in Jobs.GetConsumingEnumerable())
        {
            GC.KeepAlive(job);
        }
    }
}

/// <summary>Threads that poll the workshop's devices, a method for each kind of device.</summary>
internal static class Devices
{
    private static readonly ManualResetEventSlim Stop = new();
    private static readonly List<Thread> Pollers = [];
    private static int _waiting;

    public static IReadOnlyList<Thread> Threads => Pollers;

    /// <summary>The pollers that reached their wait.</summary>
    public static int Waiting => Volatile.Read(ref _waiting);

    public static void Start(int perDevice)
    {
        for (int i = 0; i < perDevice; i++)
        {
            Add(PollScale, $"Scale {i + 1}");
            Add(PollScanner, $"Scanner {i + 1}");
            Add(PollLabelPrinter, $"Label printer {i + 1}");
        }

        static void Add(ThreadStart poll, string name)
        {
            var thread = new Thread(poll, PrintQueue.StackBytes) { Name = name, IsBackground = true };
            Pollers.Add(thread);
            thread.Start();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PollScale() => WaitForStop();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PollScanner() => WaitForStop();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PollLabelPrinter() => WaitForStop();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WaitForStop()
    {
        Interlocked.Increment(ref _waiting);
        Stop.Wait();
    }
}

/// <summary>Inspections that thread-pool threads run, each waiting for its part to arrive.</summary>
internal static class Inspections
{
    private static readonly ManualResetEventSlim PartsArrived = new();
    private static readonly ConcurrentQueue<Thread> Inspecting = new();
    private static int _waiting;

    public static int Waiting => Volatile.Read(ref _waiting);

    /// <summary>The pool threads that run an inspection, each added before it counts as waiting.</summary>
    public static IEnumerable<Thread> Threads => Inspecting;

    public static void Start(int inspections)
    {
        // Enough pool threads at once for every inspection, as a server that raised its minimum has.
        ThreadPool.GetMinThreads(out int workers, out int completionPorts);
        ThreadPool.SetMinThreads(Math.Max(workers, inspections + Environment.ProcessorCount), completionPorts);
        for (int i = 0; i < inspections; i++)
        {
            ThreadPool.QueueUserWorkItem(static _ => Inspect(), null);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Inspect()
    {
        Inspecting.Enqueue(Thread.CurrentThread);
        Interlocked.Increment(ref _waiting);
        PartsArrived.Wait();
    }
}

/// <summary>Machines whose steps run on a thread that Rx starts for each.</summary>
internal static class Machines
{
    private static readonly List<EventLoopScheduler> Steps = [];
    private static int _started;

    /// <summary>The machines whose first step ran.</summary>
    public static int Started => Volatile.Read(ref _started);

    public static void Start(int machines)
    {
        for (int i = 0; i < machines; i++)
        {
            var steps = new EventLoopScheduler();
            Steps.Add(steps);
            steps.Schedule(static () => Interlocked.Increment(ref _started));
        }
    }
}
