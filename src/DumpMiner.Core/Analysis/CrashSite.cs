// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using DumpMiner.Dumps;
using DumpMiner.Native;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Analysis;

/// <summary>
/// What the native side of a dump shows of a crash: the instruction that faulted, whether a garbage collection was in
/// progress, and the message the C library recorded before it aborted. Each is null when the dump does not show it, as
/// when no session was opened, which tests do.
/// </summary>
/// <param name="session">The open dump; null when none was opened.</param>
/// <param name="heap">The heap state of the runtime the rules analyse.</param>
internal sealed class CrashSite(DumpSession? session, HeapState heap)
{
    // glibc's __abort_msg points to { uint size; char msg[]; }, where size counts the whole mapping that holds it.
    private const string AbortMessageVariable = "__abort_msg";
    private const int AbortMessageText = 4;

    // SIGABRT, which a thread raises itself: no instruction faulted.
    private const uint SigAbrt = 6;

    // CONTEXT_AMD64 | CONTEXT_CONTROL | CONTEXT_INTEGER
    private const uint ControlAndInteger = 0x100003;

    // How far above a thread's stack pointer the record of a C++ throw is looked for: the frames of the unhandled
    // exception filter and of the dispatch below the record take a few kilobytes.
    private const int CxxRecordReach = 64 << 10;

    private const string UnhandledExceptionFilter = "UnhandledExceptionFilter";

    // The C++ runtime's function that a throw statement calls, which raises the exception.
    private const string CxxThrowFunction = "_CxxThrowException";

    // The frames of a raised exception that are read: the code that raised it is near the top.
    private const int MaxRaisedFrames = 64;
    private static readonly HashSet<string> FilterModules = new(StringComparer.OrdinalIgnoreCase) { "kernelbase.dll", "kernel32.dll" };

    // The modules of the runtime's own native code: the runtime itself and its JIT compiler, on .NET and on .NET Framework.
    private static readonly HashSet<string> RuntimeModules = new(StringComparer.OrdinalIgnoreCase)
    {
        "libcoreclr.so", "libcoreclr.dylib", "coreclr.dll", "clr.dll", "mscorwks.dll",
        "libclrjit.so", "libclrjit.dylib", "clrjit.dll",
    };

    /// <summary>
    /// Whether a garbage collection was in progress when the dump was written: the runtime's heap state says so when the
    /// dump holds the whole heap and the heap is not walkable. Null when the dump does not show it.
    /// </summary>
    public bool? DuringGarbageCollection => heap switch
    {
        { Walkable: true } => false,
        { Coverage: 1, Walkable: false } => true,
        _ => null,
    };

    /// <summary>
    /// The instruction that faulted on the thread: the one the crash record gives, or else the one where the thread's
    /// signal frame or exception dispatch says the thread was interrupted, with the registers the operating system saved
    /// there. Null for a signal that a process sent, such as an abort, which no instruction faulted for, and when neither
    /// is known.
    /// </summary>
    /// <param name="crash">What the dump's crash record says of the thread; null when the record does not name it.</param>
    /// <param name="osThreadId">The OS ID of the thread.</param>
    /// <param name="cancellationToken">Cancels the walk of the thread's native frames.</param>
    public CrashSiteFault? Fault(CrashRecord? crash, uint osThreadId, CancellationToken cancellationToken)
    {
        if (session is null)
        {
            return null;
        }

        if (crash is { Kind: CrashRecordKind.Signal } && (crash.SignalCode <= 0 || crash.Code == SigAbrt))
        {
            return null;
        }

        (NativeEntry Frame, SavedContext? Saved)? interrupted = Interrupted(osThreadId, cancellationToken);
        SavedContext? saved = interrupted?.Saved;

        // Registers saved for another exception, as one that a handler dispatched before a debugger stopped at this one,
        // do not explain the one the dump records.
        if (saved is not null && crash is { Kind: CrashRecordKind.Exception, InstructionAddress: { } recorded } && saved.Registers.Rip != recorded)
        {
            saved = null;
        }

        NativeCodeLocation? location;
        if (crash?.InstructionAddress is { } instruction)
        {
            NativeModule? module = session.NativeModules.Find(instruction);
            location = module is null && IsManaged(instruction) ? null : Location(instruction, module, module?.FindSymbol(instruction));
        }
        else if (interrupted is ({ } frame, _))
        {
            location = frame.Module is null && IsManaged(frame.InstructionPointer) ? null : Location(frame.InstructionPointer, frame.Module, frame.Symbol());
        }
        else
        {
            location = null;
        }

        return location is null && saved is null ? null : new CrashSiteFault(location, saved);
    }

    /// <summary>
    /// The C++ exceptions that no handler took, on the threads of a Windows dump whose file records none: a thread whose
    /// stack shows Windows' <c>UnhandledExceptionFilter</c>, which runs when no handler takes an exception, and holds the
    /// record of a C++ throw in its stack memory, where the code that raised and dispatched the exception left copies. The
    /// .NET runtime's own crash dump of such a process holds no exception record. Each is the lowest copy on the stack;
    /// every copy is of the same throw.
    /// </summary>
    public IReadOnlyList<CrashRecord> UnhandledCxxExceptions(CancellationToken cancellationToken)
    {
        if (session is null || session.Target.DataReader is not IThreadReader threads || !IsWindowsX64(session.Target.DataReader))
        {
            return [];
        }

        List<CrashRecord> found = [];
        foreach (uint osThreadId in threads.EnumerateOSThreadIds())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (CxxRecordOnStack(osThreadId) is { } record && InUnhandledExceptionFilter(osThreadId, cancellationToken))
            {
                found.Add(record);
            }
        }

        return found;
    }

    /// <summary>
    /// Whether the thread's native stack shows Windows' <c>UnhandledExceptionFilter</c>, of kernelbase.dll or kernel32.dll:
    /// no handler took the exception being dispatched, and the process's unhandled exception filter runs, which ends the
    /// process. False when the stack is not read, as for a platform whose native frames are not unwound.
    /// </summary>
    public bool InUnhandledExceptionFilter(uint osThreadId, CancellationToken cancellationToken) =>
        NativeFrames(osThreadId, cancellationToken).Any(frame => frame.Module is { } module && FilterModules.Contains(module.FileName)
            && frame.Symbol() is { Name: UnhandledExceptionFilter });

    /// <summary>The C++ exception the record is of; null when it is not of one, or no session was opened.</summary>
    /// <param name="record">The record.</param>
    /// <param name="cancellationToken">Cancels the walk of the thread's native frames, which finds where it was thrown.</param>
    public CxxThrow? CxxException(CrashRecord record, CancellationToken cancellationToken)
    {
        if (session is null || Native.CxxException.Read(record.Code, record.Parameters, session.NativeModules, session.Target.DataReader) is not { Module: { } module } thrown)
        {
            return null;
        }

        // The innermost frame in the module that holds the throw information is the code that threw, past the C++ runtime's
        // own function that raises the exception, which a module that links the C++ runtime in holds too.
        NativeEntry? thrower = NativeFrames(record.OSThreadId, cancellationToken)
            .Where(f => f.Module?.Base == module.Base)
            .FirstOrDefault(f => f.Symbol() is not { Name: CxxThrowFunction });
        return new CxxThrow
        {
            Types = thrown.Types,
            Message = thrown.Message is { } message ? ObjectReader.Sanitize(message) : null,
            Module = module.FileName,
            ThrownAt = thrower is null ? null : Location(thrower.InstructionPointer, module, thrower.Symbol()),
            ObjectAddress = Hex.Address(thrown.ObjectAddress),
        };
    }

    /// <summary>The thread's native frames, innermost first; empty when they are not unwound, or no session was opened.</summary>
    public IEnumerable<NativeEntry> NativeFrames(uint osThreadId, CancellationToken cancellationToken)
    {
        if (session is null || !NativeStack.Supports(session.Target.DataReader))
        {
            return [];
        }

        return NativeStack.Read(session.NativeModules, session.Target.DataReader, session.Runtime, osThreadId, [], cut: false, cancellationToken).OfType<NativeEntry>();
    }

    /// <summary>Where the frame's instruction is, as a fault's location names it; null when no session was opened.</summary>
    public NativeCodeLocation? LocationOf(NativeEntry frame) => session is null ? null : Location(frame.InstructionPointer, frame.Module, frame.Symbol());

    /// <summary>
    /// The lowest record of a C++ throw in the thread's stack memory, within 64 KiB above its stack pointer: a 64-bit
    /// <c>EXCEPTION_RECORD</c> of code 0xe06d7363 whose parameters name a throw (see <see cref="Native.CxxException.IsThrow"/>).
    /// </summary>
    private CrashRecord? CxxRecordOnStack(uint osThreadId)
    {
        IDataReader reader = session!.Target.DataReader;
        byte[] context = new byte[Marshal.SizeOf<AMD64Context>()];
        if (!reader.GetThreadContext(osThreadId, ControlAndInteger, context))
        {
            return null;
        }

        ulong stackPointer = X64Registers.From(MemoryMarshal.Read<AMD64Context>(context)).StackPointer;
        byte[] stack = new byte[CxxRecordReach];
        int read = Math.Max(reader.Read(stackPointer & ~7UL, stack), 0);
        for (int offset = 0; offset + CrashRecord.ExceptionRecordSize <= read; offset += 8)
        {
            ReadOnlySpan<byte> candidate = stack.AsSpan(offset, CrashRecord.ExceptionRecordSize);
            if (BinaryPrimitives.ReadUInt32LittleEndian(candidate) != Native.CxxException.Code)
            {
                continue;
            }

            CrashRecord record = CrashRecord.FromExceptionRecord(osThreadId, candidate);
            if (Native.CxxException.IsThrow(record.Code, record.Parameters, session.NativeModules))
            {
                return record;
            }
        }

        return null;
    }

    private static bool IsWindowsX64(IDataReader reader) => reader.Architecture == Architecture.X64 && reader.TargetPlatform == OSPlatform.Windows;

    /// <summary>
    /// What the dump shows of an exception that code raised rather than one an instruction faulted for: a C++ exception,
    /// a fail-fast or a damaged heap (see <see cref="RaisedExceptions"/>). Null for any other record, and when no session
    /// was opened.
    /// </summary>
    /// <param name="record">The record of the exception.</param>
    /// <param name="saved">The registers saved on the thread's stack; null when not found.</param>
    /// <param name="noHandler">Whether the thread's stack shows that no handler took a C++ exception.</param>
    /// <param name="fromStack">Whether the record was read from the thread's stack, the dump file holding none.</param>
    /// <param name="cancellationToken">Cancels the walk of the thread's native frames.</param>
    /// <returns>
    /// What the dump shows, and where the finding places the exception when that is not where it was raised: where a C++
    /// exception was thrown, or the heap call that found a damaged heap; null when it is where it was raised.
    /// </returns>
    public (NativeFault Fault, NativeCodeLocation? Location)? ExplainRaised(CrashRecord record, SavedContext? saved, bool noHandler, bool fromStack, CancellationToken cancellationToken)
    {
        if (session is null || !RaisedExceptions.Explains(record))
        {
            return null;
        }

        List<string> explanation = [];
        List<string> limits = [];
        if (record.Code == Native.CxxException.Code)
        {
            CxxThrow? thrown = CxxException(record, cancellationToken);
            RaisedExceptions.ExplainCxx(thrown, noHandler, fromStack, explanation, limits);
            return (NativeFaults.Raised(session, record, saved, withRegisters: false, explanation, limits, thrown, failFast: null, cancellationToken), thrown?.ThrownAt);
        }

        // Each frame with where it is; null for managed code, which lies in no module.
        List<(NativeEntry Frame, NativeCodeLocation? Location)> frames = [.. NativeFrames(record.OSThreadId, cancellationToken)
            .Take(MaxRaisedFrames)
            .Select(f => (f, f.Module is null && IsManaged(f.InstructionPointer) ? null : LocationOf(f)))];
        if (record.Code == RaisedExceptions.FailFast)
        {
            string? where = record.InstructionAddress is { } at && frames.FirstOrDefault(f => f.Frame.InstructionPointer == at).Location is { } location
                ? location.ToString()
                : record.InstructionAddress is { } address ? Hex.Address(address) : null;
            FailFastReason? reason = RaisedExceptions.ExplainFailFast(record, where, frames, explanation, limits);
            return (NativeFaults.Raised(session, record, saved, withRegisters: true, explanation, limits, cxx: null, reason, cancellationToken), null);
        }

        (NativeCodeLocation? heapCall, HeapFailure? failure) = RaisedExceptions.ExplainHeapCorruption(record, session.NativeModules, session.Target.DataReader, frames, explanation, limits);
        return (NativeFaults.Raised(session, record, saved, withRegisters: true, explanation, limits, cxx: null, failFast: null, cancellationToken) with { HeapFailure = failure }, heapCall);
    }

    /// <summary>What the registers saved for the fault show of it; see <see cref="NativeFaults.Explain"/>. Null when no session was opened.</summary>
    public NativeFault? Explain(CrashRecord? record, SavedContext? saved, NativeCodeLocation? location, ClrThread? thread, CancellationToken cancellationToken) =>
        session is null ? null : NativeFaults.Explain(session, record, saved, location, thread, cancellationToken);

    /// <summary>
    /// The frame where the operating system interrupted the thread, with the registers it saved there. Of several, as when
    /// a handler faulted again, the innermost whose record is of a crash, else the innermost.
    /// </summary>
    private (NativeEntry Frame, SavedContext? Saved)? Interrupted(uint osThreadId, CancellationToken cancellationToken)
    {
        IDataReader reader = session!.Target.DataReader;
        if (!NativeStack.Supports(reader))
        {
            return null;
        }

        (NativeEntry Frame, SavedContext? Saved)? first = null;
        foreach (StackEntry entry in NativeStack.Read(session.NativeModules, reader, session.Runtime, osThreadId, [], cut: false, cancellationToken))
        {
            if (entry is not NativeEntry { Source: NativeFrameSource.InterruptedContext } frame)
            {
                continue;
            }

            SavedContext? saved = SavedContext.Read(reader, frame, osThreadId);
            if (saved?.Record is { } record && FatalErrors.IsCrash(record))
            {
                return (frame, saved);
            }

            first ??= (frame, saved);
        }

        return first;
    }

    /// <summary>
    /// The message glibc recorded before it aborted the process, such as "free(): double free detected in tcache 2" or a
    /// failed assertion: the text its <c>__abort_msg</c> points to, cut at 4096 characters and stripped of control
    /// characters. Null when the dump is not of Linux, its C library records none, as musl does not, or the dump does not
    /// hold the text.
    /// </summary>
    public string? AbortMessage()
    {
        if (session is null || session.Target.DataReader is not { PointerSize: 8 } reader || reader.TargetPlatform != OSPlatform.Linux)
        {
            return null;
        }

        ModuleInfo? libc = session.Target.EnumerateModules().FirstOrDefault(m => Path.GetFileName(m.FileName).StartsWith("libc.so", StringComparison.Ordinal));
        if (libc is null
            || session.NativeModules.Find(libc.ImageBase) is not { } module
            || ExportTable.FindElfObject(module, AbortMessageVariable) is not { } variable)
        {
            return null;
        }

        Span<byte> pointer = stackalloc byte[8];
        if (reader.Read(variable, pointer) != pointer.Length)
        {
            return null;
        }

        ulong message = BinaryPrimitives.ReadUInt64LittleEndian(pointer);
        Span<byte> size = stackalloc byte[4];
        if (message == 0 || reader.Read(message, size) != size.Length)
        {
            return null;
        }

        uint total = BinaryPrimitives.ReadUInt32LittleEndian(size);
        if (total <= AbortMessageText)
        {
            return null;
        }

        // At most four bytes a character, so this holds the most characters kept.
        byte[] buffer = new byte[Math.Min(total - AbortMessageText, FatalErrors.MaxMessageLength * 4)];
        int read = reader.Read(message + AbortMessageText, buffer);
        if (read <= 0)
        {
            return null;
        }

        ReadOnlySpan<byte> bytes = buffer.AsSpan(0, read);
        int end = bytes.IndexOf((byte)0);
        string text = Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]).TrimEnd();
        if (text.Length > FatalErrors.MaxMessageLength)
        {
            text = text[..FatalErrors.MaxMessageLength];
        }

        return text.Length == 0 ? null : ObjectReader.Sanitize(text);
    }

    // Code the JIT compiler made lies in no module; a crash there is not in native code.
    private bool IsManaged(ulong address) => session?.Runtime is { } runtime && ClrCode.IsCompiledCode(runtime, address);

    private static NativeCodeLocation Location(ulong address, NativeModule? module, NativeSymbol? symbol)
    {
        // A name that is only the nearest export before the instruction would point the reader at the wrong function.
        NativeSymbol? exact = symbol is { Exact: true } ? symbol : null;
        return new NativeCodeLocation
        {
            Address = Hex.Address(address),
            Module = module?.FileName,
            Function = exact?.Name,
            SymbolFrom = exact?.From,
            Offset = module is null ? null : (long)(exact?.Offset ?? address - module.Base),
            InRuntime = module is not null && IsRuntimeModule(module.FileName),
        };
    }

    /// <summary>Whether <paramref name="fileName"/> is the .NET runtime's own native code or its JIT compiler.</summary>
    public static bool IsRuntimeModule(string fileName) => RuntimeModules.Contains(fileName);
}

/// <summary>Where native code faulted, and the registers the operating system saved for it.</summary>
/// <param name="Location">The instruction that faulted; null when it is in managed code, or not known.</param>
/// <param name="Saved">The registers and the record saved on the thread's stack; null when not found.</param>
internal sealed record CrashSiteFault(NativeCodeLocation? Location, SavedContext? Saved);
