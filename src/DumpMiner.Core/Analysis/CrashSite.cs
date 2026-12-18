// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using DumpMiner.Dumps;
using DumpMiner.Native;
using Microsoft.Diagnostics.Runtime;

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
    private bool IsManaged(ulong address) =>
        session?.Runtime is { } runtime && !ClrCode.InPrecodeHeap(runtime, address) && runtime.GetMethodByInstructionPointer(address) is not null;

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
            InRuntime = module is not null && RuntimeModules.Contains(module.FileName),
        };
    }
}

/// <summary>Where native code faulted, and the registers the operating system saved for it.</summary>
/// <param name="Location">The instruction that faulted; null when it is in managed code, or not known.</param>
/// <param name="Saved">The registers and the record saved on the thread's stack; null when not found.</param>
internal sealed record CrashSiteFault(NativeCodeLocation? Location, SavedContext? Saved);
