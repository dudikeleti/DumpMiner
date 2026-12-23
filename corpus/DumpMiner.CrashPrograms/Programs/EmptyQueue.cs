// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Queues;

/// <summary>Trap: an <c>InvalidOperationException</c> that is not about a nullable value, next to a nullable value without one.</summary>
public sealed class EmptyQueueProgram : CrashProgram
{
    private Counter _counter;

    public override string Name => "trap-empty-sequence";

    public override string Title => "The next customer of an empty queue is asked for with First, by a counter that has no last number yet.";

    public override CrashLabel Label { get; } = new(CrashLabel.InvalidOperation, "DumpMiner.CrashPrograms.Queues.Counter.Next", MissingValue.None);

    public override void Arrange() => _counter = new Counter();

    public override void Repair() => _counter.Waiting.Add(41);

    public override void RepairDecoys()
    {
        _counter.Last = 40;
        _counter.Clerk = "Noor";
    }

    public override void Run() => _counter.Next();
}

public sealed class Counter
{
    public List<int> Waiting { get; } = [];

    public int? Last { get; set; }

    public string Clerk { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Next()
    {
        int next = Waiting.First();
        return Last.HasValue ? next - Last.Value : next + (Clerk?.Length ?? 0);
    }
}
