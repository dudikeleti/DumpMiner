// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using DumpMiner.Dumps;
using DumpMiner.Native;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Explains the Windows exceptions that code raises rather than an instruction faulting: a C++ exception (0xe06d7363), a
/// fail-fast (0xc0000409), which ends the process at once, and a damaged heap (0xc0000374), which Windows' heap raises when
/// it finds its own bookkeeping overwritten. Each sentence says what the dump shows, and a limit why something is not
/// known.
/// </summary>
internal static class RaisedExceptions
{
    /// <summary>STATUS_STACK_BUFFER_OVERRUN, which <c>__fastfail</c> raises for any reason code.</summary>
    public const uint FailFast = 0xc0000409;

    /// <summary>STATUS_HEAP_CORRUPTION.</summary>
    public const uint HeapCorruption = 0xc0000374;

    // The heap's failure report, ntdll!RtlpHeapFailureInfo, which the record's first parameter points to: a version, the
    // report's size, the failure type, the heap, the block, three parameters, the nearest blocks it could read before and
    // after the damage, the header it expected, then the stack of the call that found it.
    private const int FailureType = 8;
    private const int FailureHeap = 0x10;
    private const int FailureBlock = 0x18;
    private const int FailureBlockBefore = 0x38;
    private const int FailureBlockAfter = 0x40;
    private const int FailureReportRead = 0x48;

    // The modules whose functions call the heap for code, which a heap call is named past to the code that called it.
    private static readonly HashSet<string> HeapLayers = new(StringComparer.OrdinalIgnoreCase)
    {
        "ntdll.dll", "kernelbase.dll", "kernel32.dll", "ucrtbase.dll", "ucrtbased.dll", "msvcrt.dll",
    };

    /// <summary>Whether the exception is one this class explains.</summary>
    public static bool Explains(CrashRecord record) =>
        record.Kind == CrashRecordKind.Exception && record.Code is CxxException.Code or FailFast or HeapCorruption;

    /// <summary>
    /// Whether the exception ends the process however it is dispatched: Windows ends a process that fails fast without
    /// running any handler, and one whose heap is damaged once it raises the exception, as it does in every 64-bit process.
    /// </summary>
    public static bool EndsProcess(CrashRecord record) => record is { Kind: CrashRecordKind.Exception, Code: FailFast or HeapCorruption };

    /// <summary>What the dump shows of a C++ exception.</summary>
    /// <param name="thrown">The exception, decoded; null when the record's parameters do not name a throw in a module of the dump.</param>
    /// <param name="noHandler">Whether the thread's stack shows that no handler took it.</param>
    /// <param name="fromStack">Whether the record was read from the thread's stack, the dump file holding none.</param>
    /// <param name="explanation">Receives the sentences.</param>
    /// <param name="limits">Receives what is not known, and why.</param>
    public static void ExplainCxx(CxxThrow? thrown, bool noHandler, bool fromStack, List<string> explanation, List<string> limits)
    {
        if (fromStack)
        {
            explanation.Add("The dump file records no exception, as the .NET runtime's own crash dumps do not; the exception's record was read from the thread's stack, where the code that raised it and Windows' dispatch of it left copies.");
        }

        if (thrown is null)
        {
            limits.Add("The record's parameters do not point to throw information in a module of the dump, so what was thrown is not known.");
            return;
        }

        string type = thrown.Types is [var first, ..] ? $"an exception of type {first}" : "an exception";
        explanation.Add(thrown.ThrownAt is { } at
            ? $"C++ code in {thrown.Module} threw {type}, at {at}."
            : $"C++ code in {thrown.Module} threw {type}. The thread's stack no longer holds the frames that threw it: they were unwound before the exception was raised again, as the .NET runtime does with a C++ exception that passes through managed code.");
        if (thrown.Types.Count > 1)
        {
            explanation.Add($"A catch clause for any of {Either(thrown.Types)} {(noHandler ? "would have caught" : "can catch")} it.");
        }

        if (noHandler)
        {
            explanation.Add("No catch clause took it: Windows found no handler and called its UnhandledExceptionFilter, which ends the process.");
        }

        if (thrown.Types.Count == 0)
        {
            limits.Add($"The throw information in {thrown.Module} could not be read: the dump does not hold that part of the module, and no file of the same build was found, so the exception's type is not known.");
        }
        else if (thrown.Message is null && thrown.Types.Contains("std::exception"))
        {
            limits.Add($"The thrown object, at {thrown.ObjectAddress}, is a std::exception, but the dump does not hold its message, or the memory there no longer holds text.");
        }
    }

    /// <summary>What the dump shows of a fail-fast: which check failed, and for a stack buffer overrun, which function's buffer.</summary>
    /// <param name="record">The record.</param>
    /// <param name="where">Where the code that failed fast is, as the finding names it; null when not known.</param>
    /// <param name="frames">The thread's native frames, innermost first, with where each is.</param>
    /// <param name="explanation">Receives the sentences.</param>
    /// <param name="limits">Receives what is not known, and why.</param>
    /// <returns>The reason code; null when the record holds none.</returns>
    public static FailFastReason? ExplainFailFast(CrashRecord record, string? where, IReadOnlyList<(NativeEntry Frame, NativeCodeLocation? Location)> frames, List<string> explanation, List<string> limits)
    {
        FailFastReason? reason = record.Parameters is [var first, ..] ? new FailFastReason { Code = (long)first, Name = FailFastCodes.Name((long)first) } : null;
        string code = where is null ? "Native code" : $"The code at {where}";
        explanation.Add(reason switch
        {
            null => $"{code} ended the process at once with a fail-fast.",
            { Name: { } name } when FailFastCodes.Meaning(reason.Code) is { } meaning => $"{code} ended the process at once with a fail-fast, reason {reason.Code} ({name}): the check found {meaning}.",
            { Name: { } name } => $"{code} ended the process at once with a fail-fast, reason {reason.Code} ({name}).",
            _ => $"{code} ended the process at once with a fail-fast, reason {reason.Code}, which this version does not know.",
        });
        if (reason is null)
        {
            limits.Add("The record holds no reason code, so which check failed is not known.");
        }

        // The cookie check runs in the epilogue of the function whose buffer overran, which jumps to the report: that
        // function is the caller of the frame that failed, and its return address above it is what the overrun wrote.
        int failed = frames.ToList().FindIndex(f => f.Frame.InstructionPointer == record.InstructionAddress);
        if (reason?.Code == FailFastCodes.StackCookieCheckFailure && failed >= 0 && failed + 1 < frames.Count && frames[failed + 1].Location is { Module: not null } overran)
        {
            string sentence = $"The function whose buffer overran is the one the check ran for as it returned, {overran}.";
            if (failed + 2 < frames.Count && frames[failed + 2] is { Frame: { Module: null } above, Location: not null })
            {
                sentence += $" Where its return address should be, the stack holds {Hex.Address(above.InstructionPointer)}, which is in no module: the overrun wrote over it.";
            }

            explanation.Add(sentence);
        }

        explanation.Add("Windows ends a process that fails fast without running any exception handler, so the .NET runtime writes no crash dump for it: a dump of one comes from a debugger or a tool that Windows tells, such as Windows Error Reporting.");
        return reason;
    }

    /// <summary>What the dump shows of a damaged heap: the heap's own report of the failure, and the heap call that found it.</summary>
    /// <param name="record">The record.</param>
    /// <param name="modules">The dump's modules.</param>
    /// <param name="memory">The dump's memory.</param>
    /// <param name="frames">The thread's native frames, innermost first, with where each is.</param>
    /// <param name="explanation">Receives the sentences.</param>
    /// <param name="limits">Receives what is not known, and why.</param>
    /// <returns>The heap call that found the damage, null when the stack does not show it; and the heap's report, null when not read.</returns>
    public static (NativeCodeLocation? Call, HeapFailure? Failure) ExplainHeapCorruption(CrashRecord record, NativeModuleSet modules, IDataReader memory, IReadOnlyList<(NativeEntry Frame, NativeCodeLocation? Location)> frames, List<string> explanation, List<string> limits)
    {
        // The heap's frames come first; the outermost of them, named, is the call into the heap, such as RtlFreeHeap.
        int heap = -1;
        while (heap + 1 < frames.Count && frames[heap + 1].Frame.Module?.FileName.Equals("ntdll.dll", StringComparison.OrdinalIgnoreCase) == true)
        {
            heap++;
        }

        NativeCodeLocation? call = heap >= 0 && frames[heap].Location is { Function: not null } named ? named : null;
        NativeCodeLocation? caller = call is null ? null : frames.Skip(heap + 1).Select(f => f.Location).FirstOrDefault(l => l is { Module: { } module } && !HeapLayers.Contains(module));
        string during = call is null ? string.Empty : caller is null ? $" during {call.Function}" : $" during {call.Function}, which {caller} called";
        explanation.Add($"Windows' heap found its own bookkeeping overwritten{during}: earlier, code wrote past the end of a heap block, freed a block twice, or wrote to a block after it freed it.");
        HeapFailure? failure = null;
        if (Report(record, modules, memory) is { } report)
        {
            failure = new HeapFailure
            {
                Type = HeapFailureName(report.Type),
                Heap = Hex.Address(report.Heap),
                Block = Hex.Address(report.Block),
                BlockBefore = report.Before == 0 ? null : Hex.Address(report.Before),
                BlockAfter = report.After == 0 ? null : Hex.Address(report.After),
            };
            string meaning = HeapFailureMeaning(report.Type) is { } plain ? $": {plain}" : string.Empty;
            string near = (failure.BlockBefore, failure.BlockAfter) switch
            {
                ({ } before, { } after) => $"; the nearest blocks it could still read are at {before} before it and {after} after it",
                _ => string.Empty,
            };
            explanation.Add($"The heap's own report of the failure, which the record points to, says {failure.Type}{meaning}, at block {failure.Block} of the heap at {failure.Heap}{near}.");
        }
        else
        {
            limits.Add("The heap's own report of the failure, which says what it found and at which block, was not read: the record does not point to it in ntdll.dll, or the dump does not hold it.");
        }

        explanation.Add("The heap finds the damage only when it next uses the damaged block, so the write that did it ran earlier, and may be anywhere in the process; for a block freed twice, the call that found it made the second free.");
        explanation.Add("To catch the damage as it happens, turn on full page heap for the program (gflags /p /enable <program>.exe /full, from the Debugging Tools for Windows) and run it again: a write past the end of a block then faults at once, in the code that wrote, and a block that is freed is no longer mapped, so a use after it faults too.");
        explanation.Add("The .NET runtime writes no crash dump for a damaged heap: Windows ends the process without running its unhandled exception filter, so a dump of one comes from a debugger or a tool such as Windows Error Reporting.");
        return (call, failure);
    }

    /// <summary>The name ntdll's symbols give a heap failure type, as the debugger's <c>!heap</c> shows it.</summary>
    internal static string HeapFailureName(uint type) => type switch
    {
        0 => "HEAP_FAILURE_INTERNAL",
        1 => "HEAP_FAILURE_UNKNOWN",
        2 => "HEAP_FAILURE_GENERIC",
        3 => "HEAP_FAILURE_ENTRY_CORRUPTION",
        4 => "HEAP_FAILURE_MULTIPLE_ENTRIES_CORRUPTION",
        5 => "HEAP_FAILURE_VIRTUAL_BLOCK_CORRUPTION",
        6 => "HEAP_FAILURE_BUFFER_OVERRUN",
        7 => "HEAP_FAILURE_BUFFER_UNDERRUN",
        8 => "HEAP_FAILURE_BLOCK_NOT_BUSY",
        9 => "HEAP_FAILURE_INVALID_ARGUMENT",
        10 => "HEAP_FAILURE_USAGE_AFTER_FREE",
        11 => "HEAP_FAILURE_CROSS_HEAP_OPERATION",
        12 => "HEAP_FAILURE_FREELISTS_CORRUPTION",
        13 => "HEAP_FAILURE_LISTENTRY_CORRUPTION",
        14 => "HEAP_FAILURE_LFH_BITMAP_MISMATCH",
        15 => "HEAP_FAILURE_SEGMENT_LFH_BITMAP_CORRUPTION",
        16 => "HEAP_FAILURE_SEGMENT_LFH_DOUBLE_FREE",
        17 => "HEAP_FAILURE_VS_SUBSEGMENT_CORRUPTION",
        18 => "HEAP_FAILURE_NULL_HEAP",
        19 => "HEAP_FAILURE_ALLOCATION_LIMIT",
        20 => "HEAP_FAILURE_COMMIT_LIMIT",
        21 => "HEAP_FAILURE_INVALID_ALLOCATION_TYPE",
        _ => string.Create(CultureInfo.InvariantCulture, $"failure type {type}"),
    };

    /// <summary>What a heap failure type means, as a phrase; null for a type whose name alone says it.</summary>
    internal static string? HeapFailureMeaning(uint type) => type switch
    {
        3 => "the header of a block was overwritten, as by a write past the end of the block before it",
        6 => "a write past the end of a block, over the header of the block after it",
        7 => "a write before the start of a block, over its own header",
        8 => "a free, or another call, on a block that is already free: a block freed twice, or a pointer the heap never handed out",
        9 => "a call with an argument the heap rejects, such as a pointer it never handed out",
        10 => "a write to a block after it was freed",
        11 => "a block freed to a heap other than the one that allocated it, as when one module frees memory that another allocated",
        12 or 13 => "the heap's lists of free blocks were overwritten",
        16 => "a block freed twice",
        _ => null,
    };

    /// <summary>The heap's report of the failure that the record's first parameter points to; null when it does not point into ntdll.dll, or the dump does not hold the report.</summary>
    private static (uint Type, ulong Heap, ulong Block, ulong Before, ulong After)? Report(CrashRecord record, NativeModuleSet modules, IDataReader memory)
    {
        if (record.Parameters is not [var address, ..] || modules.Find(address) is not { } module || !module.FileName.Equals("ntdll.dll", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        Span<byte> report = stackalloc byte[FailureReportRead];
        if (memory.Read(address, report) != report.Length)
        {
            return null;
        }

        ulong block = BinaryPrimitives.ReadUInt64LittleEndian(report[FailureBlock..]);
        ulong heap = BinaryPrimitives.ReadUInt64LittleEndian(report[FailureHeap..]);
        return heap == 0 && block == 0 ? null : (
            BinaryPrimitives.ReadUInt32LittleEndian(report[FailureType..]),
            heap,
            block,
            BinaryPrimitives.ReadUInt64LittleEndian(report[FailureBlockBefore..]),
            BinaryPrimitives.ReadUInt64LittleEndian(report[FailureBlockAfter..]));
    }

    // "A, B or C".
    private static string Either(IReadOnlyList<string> items) =>
        items.Count == 1 ? items[0] : $"{string.Join(", ", items.Take(items.Count - 1))} or {items[^1]}";
}
