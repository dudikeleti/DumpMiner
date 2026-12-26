// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Native;

/// <summary>
/// Finds the managed code of threads that stopped in native code which nothing on the stack tells the runtime's walk
/// about. Managed code leaves a frame of the runtime on the stack before it calls native code, and the walk starts there.
/// It leaves none for short native calls that the garbage collector waits for, those of a
/// <c>[SuppressGCTransition]</c> method, among them every read of the clock, nor for the runtime's own helpers, such as
/// its write barriers. The walk then misses the managed code from there up to the last frame of the runtime: all of it on
/// most threads, so a thread that polls the clock in a loop looks as if it ran no .NET code. SOS's <c>clrstack</c> misses
/// it too.
/// </summary>
internal static class ManagedCallers
{
    private static readonly IReadOnlyDictionary<uint, X64Registers> None = new Dictionary<uint, X64Registers>();

    /// <summary>
    /// The registers of the managed code that called the native code a thread stopped in, by the thread's operating
    /// system ID, for each thread whose walk misses that code; found from the native code's unwind information.
    /// </summary>
    /// <param name="runtime">The runtime.</param>
    /// <param name="lostStacks">The threads whose stacks the dump lost.</param>
    /// <param name="openModules">Opens the dump's modules, only when a thread needs them.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public static IReadOnlyDictionary<uint, X64Registers> Find(ClrRuntime runtime, IReadOnlySet<uint> lostStacks, Func<NativeModuleSet> openModules, CancellationToken cancellationToken)
    {
        IDataReader memory = runtime.DataTarget.DataReader;
        if (!NativeStack.Supports(memory))
        {
            return None;
        }

        // Such native code runs in cooperative mode, as managed code does.
        byte[] context = new byte[ThreadRegisters.ContextSize];
        ClrThread[] inNativeCode = [.. runtime.Threads.Where(t =>
            t is { IsAlive: true, OSThreadId: not 0, GCMode: GCMode.Cooperative } && !lostStacks.Contains(t.OSThreadId)
            && ThreadRegisters.Pointers(memory, t.OSThreadId, context) is var (instruction, _) && !ClrCode.IsCompiledCode(runtime, instruction))];
        if (inNativeCode.Length == 0)
        {
            return None;
        }

        using NativeModuleSet modules = openModules();
        Dictionary<uint, X64Registers> callers = [];
        foreach (ClrThread thread in inNativeCode)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (NativeStack.ManagedCaller(modules, memory, runtime, thread.OSThreadId, cancellationToken) is { } caller
                && !(ThreadWalk.Frames(thread).FirstOrDefault(static f => f.Kind == ClrStackFrameKind.ManagedMethod) is { } listed && listed.StackPointer <= caller.StackPointer))
            {
                callers.Add(thread.OSThreadId, caller);
            }
        }

        return callers;
    }
}
