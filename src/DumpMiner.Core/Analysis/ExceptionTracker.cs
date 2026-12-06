// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The runtime's record of the exception a thread is dispatching: whether the dispatch found no handler, and the
/// exception code, such as 0xe0434352 for a managed throw or 0xc0000005 for an access violation; 0 when unknown.
/// </summary>
internal readonly record struct RuntimeException(bool Unhandled, uint ExceptionCode);

/// <summary>
/// Reads the exception each thread is dispatching through the runtime's data descriptor, which publishes the
/// exception flags from .NET 11. When dispatch finds no handler, the runtime marks the exception unhandled before it
/// raises <c>AppDomain.UnhandledException</c> and before it writes a crash dump, so every dump written for the crash
/// holds the mark, whatever wrote it.
/// </summary>
internal static class ExceptionTracker
{
    // Ex_IsUnhandled of the runtime's ExceptionFlags; the descriptor gives offsets, not flag values.
    private const uint UnhandledFlag = 0x800;

    // Exceptions nest when one is thrown while another is dispatched; deeper chains are damage.
    private const int MaxNesting = 16;

    /// <summary>
    /// The exception each live thread is dispatching, by thread address: the one the runtime marked unhandled when an
    /// exception thrown during its dispatch is nested above it, else the innermost. Null when the runtime publishes no
    /// exception flags or the dump lacks its descriptor.
    /// </summary>
    public static IReadOnlyDictionary<ulong, RuntimeException>? TryRead(ClrRuntime runtime)
    {
        IDataReader memory = runtime.DataTarget.DataReader;
        if (RuntimeDataDescriptor.TryRead(memory, runtime.ClrInfo.ContractDescriptorAddress) is not { } descriptor ||
            !descriptor.TryGetOffset("Thread", "ExceptionTracker", out int trackerOffset) ||
            !descriptor.TryGetOffset("ExceptionInfo", "ExceptionFlags", out int flagsOffset) ||
            !descriptor.TryGetOffset("ExceptionInfo", "ExceptionRecord", out int recordOffset) ||
            !descriptor.TryGetOffset("ExceptionInfo", "PreviousNestedInfo", out int previousOffset))
        {
            return null;
        }

        Dictionary<ulong, RuntimeException> exceptions = [];
        foreach (ClrThread thread in runtime.Threads)
        {
            if (!thread.IsAlive || !memory.ReadPointer(thread.Address + (ulong)trackerOffset, out ulong info))
            {
                continue;
            }

            RuntimeException? innermost = null;
            RuntimeException? unhandled = null;
            for (int depth = 0; unhandled is null && info != 0 && depth < MaxNesting && memory.Read(info + (ulong)flagsOffset, out uint flags); depth++)
            {
                var exception = new RuntimeException((flags & UnhandledFlag) != 0, Code(info));
                innermost ??= exception;
                if (exception.Unhandled)
                {
                    unhandled = exception;
                }
                else if (!memory.ReadPointer(info + (ulong)previousOffset, out info))
                {
                    break;
                }
            }

            if ((unhandled ?? innermost) is { } found)
            {
                exceptions.TryAdd(thread.Address, found);
            }
        }

        return exceptions;

        // An exception record starts with its code.
        uint Code(ulong info) =>
            memory.ReadPointer(info + (ulong)recordOffset, out ulong record) && record != 0 && memory.Read(record, out uint code) ? code : 0;
    }
}
