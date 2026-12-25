// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>Where a managed thread's own stack is.</summary>
/// <param name="Base">Its end: the stack grows down from here.</param>
/// <param name="Limit">The lowest address it can grow to.</param>
internal readonly record struct StackBounds(ulong Base, ulong Limit)
{
    /// <summary>
    /// The bounds of the live threads' stacks, by OS thread ID, without the threads whose bounds the dump does not show:
    /// from the thread's environment block in a Windows dump, else where the runtime caches them in its native thread
    /// object (see <see cref="HeapGraph.FindCachedStackBounds"/>).
    /// </summary>
    public static Dictionary<uint, StackBounds> Read(ClrRuntime runtime)
    {
        IDataReader reader = runtime.DataTarget.DataReader;
        Dictionary<uint, StackBounds> bounds = [];
        List<(ClrThread Thread, ulong StackPointer)> others = [];
        byte[] context = new byte[ThreadRegisters.ContextSize];
        foreach (ClrThread thread in runtime.Threads)
        {
            if (thread is not { IsAlive: true, OSThreadId: not 0 })
            {
                continue;
            }

            if (new StackBounds(thread.StackBase, thread.StackLimit) is { IsStack: true } recorded)
            {
                bounds[thread.OSThreadId] = recorded;
            }
            else if (ThreadRegisters.Read(reader, thread.OSThreadId, context) is var (stackPointer, _))
            {
                others.Add((thread, stackPointer));
            }
        }

        if (others.Count > 0 && HeapGraph.FindCachedStackBounds(reader, runtime, [.. others.Select(static t => (t.Thread.Address, t.StackPointer))]) is { } offsets)
        {
            foreach ((ClrThread thread, _) in others)
            {
                if (reader.ReadPointer(thread.Address + (ulong)offsets.BaseOffset, out ulong stackBase) &&
                    reader.ReadPointer(thread.Address + (ulong)offsets.LimitOffset, out ulong stackLimit) &&
                    new StackBounds(stackBase, stackLimit) is { IsStack: true } cached)
                {
                    bounds[thread.OSThreadId] = cached;
                }
            }
        }

        return bounds;
    }

    private bool IsStack => Limit != 0 && Base > Limit && Base - Limit <= HeapGraph.MaxStackBytes;
}
