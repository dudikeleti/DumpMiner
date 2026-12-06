// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>An exception a thread is dispatching, as the runtime records it.</summary>
/// <param name="Unhandled">Whether dispatch found no handler.</param>
/// <param name="Code">The exception code, such as 0xe0434352 for a managed throw or 0xc0000005 for an access violation; 0 when unknown.</param>
/// <param name="Object">The address of the exception object; 0 when unknown.</param>
internal readonly record struct DispatchedException(bool Unhandled, uint Code, ulong Object);

/// <summary>
/// Reads the exception each thread is dispatching through the runtime's data descriptor, which publishes the
/// exception flags from .NET 11. When dispatch finds no handler, the runtime marks the exception unhandled before it
/// raises <c>AppDomain.UnhandledException</c> and before it writes a crash dump, so a dump written for the crash
/// holds the mark.
/// </summary>
internal static class ExceptionTracker
{
    // Ex_IsUnhandled in src/coreclr/vm/exstatecommon.h; the descriptor gives offsets, not flag values.
    private const uint UnhandledFlag = 0x800;

    // Exceptions nest when one is thrown while another is dispatched; deeper chains are damage.
    private const int MaxNesting = 16;

    /// <summary>
    /// The exception each live thread is dispatching, by thread address: the one the runtime marked unhandled when an
    /// exception thrown during its dispatch is nested above it, else the innermost. A thread whose chain cannot be read
    /// to its end is left out unless a marked exception was found. Null when the runtime publishes no exception flags
    /// or the dump lacks its descriptor.
    /// </summary>
    public static IReadOnlyDictionary<ulong, DispatchedException>? TryRead(ClrRuntime runtime)
    {
        IDataReader memory = runtime.DataTarget.DataReader;
        if (RuntimeDataDescriptor.TryRead(memory, runtime.ClrInfo.ContractDescriptorAddress) is not { } descriptor ||
            !descriptor.TryGetOffset("Thread", "ExceptionTracker", out int trackerOffset) ||
            !descriptor.TryGetOffset("ExceptionInfo", "ExceptionFlags", out int flags) ||
            !descriptor.TryGetOffset("ExceptionInfo", "ExceptionRecord", out int record) ||
            !descriptor.TryGetOffset("ExceptionInfo", "ThrownObject", out int thrown) ||
            !descriptor.TryGetOffset("ExceptionInfo", "PreviousNestedInfo", out int previous))
        {
            return null;
        }

        var layout = new ExceptionInfoLayout(flags, record, thrown, previous);
        Dictionary<ulong, DispatchedException> exceptions = [];
        foreach (ClrThread thread in runtime.Threads)
        {
            if (thread.IsAlive &&
                memory.ReadPointer(thread.Address + (ulong)trackerOffset, out ulong info) &&
                Walk(memory, info, layout) is { } found)
            {
                exceptions.TryAdd(thread.Address, found);
            }
        }

        return exceptions;
    }

    /// <summary>
    /// Follows a thread's chain of nested exceptions from the innermost, <paramref name="info"/>: the first one marked
    /// unhandled, else the innermost once the chain is read to its end; null when it cannot be.
    /// </summary>
    internal static DispatchedException? Walk(IMemoryReader memory, ulong info, ExceptionInfoLayout layout)
    {
        DispatchedException? innermost = null;
        for (int depth = 0; depth < MaxNesting; depth++)
        {
            if (info == 0)
            {
                return innermost;
            }

            if (!memory.Read(info + (ulong)layout.Flags, out uint flags))
            {
                return null;
            }

            var exception = new DispatchedException(
                (flags & UnhandledFlag) != 0,
                memory.ReadPointer(info + (ulong)layout.Record, out ulong record) && record != 0 && memory.Read(record, out uint code) ? code : 0,
                memory.ReadPointer(info + (ulong)layout.Object, out ulong thrown) ? thrown : 0);
            if (exception.Unhandled)
            {
                return exception;
            }

            innermost ??= exception;
            if (!memory.ReadPointer(info + (ulong)layout.Previous, out info))
            {
                return null;
            }
        }

        return null;
    }
}

/// <summary>Offsets of the runtime's exception tracker fields, from its data descriptor.</summary>
internal readonly record struct ExceptionInfoLayout(int Flags, int Record, int Object, int Previous);
