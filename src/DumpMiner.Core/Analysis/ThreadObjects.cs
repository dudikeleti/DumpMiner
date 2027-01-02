// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The managed <c>System.Threading.Thread</c> objects, found through the strong handles the runtime keeps to them.
/// </summary>
internal static class ThreadObjects
{
    /// <summary>
    /// Each <c>Thread</c> object by the address of its native thread (<see cref="ClrThread.Address"/>). A managed
    /// thread ID would not do: the runtime reuses the ID of a thread that ended, whose object a program can still hold.
    /// </summary>
    /// <param name="runtime">The runtime.</param>
    /// <param name="handles">Its handles.</param>
    /// <param name="onlyRunning">Whether to leave out the threads that have not started or have ended, which the runtime holds by weak handles alone.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static Dictionary<ulong, ClrObject> Read(ClrRuntime runtime, IEnumerable<ClrHandle> handles, bool onlyRunning, CancellationToken cancellationToken)
    {
        IDataReader memory = runtime.DataTarget.DataReader;
        Dictionary<ulong, ClrObject> threads = [];
        foreach (ClrHandle handle in handles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((!onlyRunning || handle.HandleKind == ClrHandleKind.Strong) &&
                handle.Object is { IsValid: true, Type: { DisplayName: "System.Threading.Thread" } type } thread &&
                (type.GetFieldByName("_DONT_USE_InternalThread") ?? type.GetFieldByName("DONT_USE_InternalThread")) is { } native)
            {
                threads.TryAdd(memory.ReadPointer(native.GetAddress(thread.Address)), thread);
            }
        }

        return threads;
    }
}
