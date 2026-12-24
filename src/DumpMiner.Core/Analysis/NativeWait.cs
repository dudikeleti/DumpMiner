// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using DumpMiner.Native;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Analysis;

/// <summary>What must happen before a thread that waits in native code goes on.</summary>
internal enum NativeWaitKind
{
    /// <summary>Another thread releases a lock.</summary>
    Lock,

    /// <summary>Other code gives a signal.</summary>
    Signal,

    /// <summary>Another thread ends.</summary>
    Thread,
}

/// <summary>
/// The wait of a thread that is stopped in native code which managed code called: the runtime only knows that the call has
/// not returned, but the native frames show the function of the operating system's libraries that waits.
/// </summary>
/// <param name="Kind">What the wait is for.</param>
/// <param name="Library">The file name of the library that waits, which called the operating system's.</param>
/// <param name="Function">The native function that managed code called; null when nothing names it.</param>
/// <param name="OwnerId">The operating system's ID of the thread that holds the lock; null when the dump does not show it.</param>
internal sealed record NativeWait(NativeWaitKind Kind, string Library, string? Function, uint? OwnerId)
{
    // Between a function that waits and the library that called it lie a few frames at most.
    private const int MaxFrames = 64;

    // CONTEXT_AMD64 | CONTEXT_CONTROL | CONTEXT_INTEGER
    private const uint ControlAndInteger = 0x100003;

    // glibc's pthread_mutex_t on 64-bit systems: int lock, unsigned count, int owner, ...
    private const int MutexOwnerOffset = 8;

    /// <summary>Whether <see cref="Read"/> can tell: native frames are read for the dumps of some platforms only.</summary>
    public static bool CanRead(DumpSession session) => NativeStack.Supports(session.Target.DataReader);

    /// <summary>
    /// The wait of the thread; null when its innermost native frames show none, when .NET's own native code waits, or when
    /// the dump's native frames are not read (see <see cref="CanRead"/>).
    /// </summary>
    public static NativeWait? Read(DumpSession session, uint osThreadId, CancellationToken cancellationToken)
    {
        if (!CanRead(session))
        {
            return null;
        }

        IDataReader memory = session.Target.DataReader;
        List<NativeEntry> frames = [.. NativeStack.Read(session.NativeModules, memory, session.Runtime, osThreadId, [], cut: false, cancellationToken).OfType<NativeEntry>().Take(MaxFrames)];
        int call = 0;
        while (call < frames.Count && IsSystemLibrary(frames[call].Module?.FileName))
        {
            call++;
        }

        // A thread caught in a function that can wait, but not in anything that the function called, does not wait: a free
        // lock is taken without a call.
        for (int i = Math.Min(call, frames.Count) - 1; i > 0; i--)
        {
            if (frames[i].Symbol() is not { Exact: true } symbol || KindOf(symbol.Name) is not { } kind)
            {
                continue;
            }

            if ((call < frames.Count ? frames[call] : frames[i]).Module?.FileName is not { } library || CrashSite.IsRuntimeModule(library)
                || library.StartsWith("libSystem.", StringComparison.Ordinal))
            {
                return null;
            }

            string? function = frames[^1].Symbol() is { Exact: true } called ? WithoutVersion(called.Name) : null;
            return new NativeWait(kind, library, function, kind == NativeWaitKind.Lock ? MutexOwner(memory, osThreadId, frames[i].Module!.FileName, symbol.Name) : null);
        }

        return null;
    }

    /// <summary>What a function of the C library or of Windows waits for; null for one that does not wait for other code.</summary>
    internal static NativeWaitKind? KindOf(string function) => PublicName(function) switch
    {
        "pthread_mutex_lock" or "pthread_mutex_timedlock" or "pthread_mutex_clocklock"
            or "pthread_rwlock_rdlock" or "pthread_rwlock_timedrdlock" or "pthread_rwlock_clockrdlock"
            or "pthread_rwlock_wrlock" or "pthread_rwlock_timedwrlock" or "pthread_rwlock_clockwrlock"
            or "RtlEnterCriticalSection" or "RtlAcquireSRWLockExclusive" or "RtlAcquireSRWLockShared" => NativeWaitKind.Lock,
        "pthread_cond_wait" or "pthread_cond_timedwait" or "pthread_cond_clockwait" or "sem_wait" or "sem_timedwait" or "sem_clockwait"
            or "WaitForSingleObject" or "WaitForSingleObjectEx" or "WaitForMultipleObjects" or "WaitForMultipleObjectsEx"
            or "SleepConditionVariableCS" or "SleepConditionVariableSRW" or "WaitOnAddress" => NativeWaitKind.Signal,
        "pthread_join" or "pthread_timedjoin_np" or "pthread_clockjoin_np" => NativeWaitKind.Thread,
        _ => null,
    };

    /// <summary>
    /// Whether the module is one of the operating system's or the compiler's libraries whose functions wait for the code
    /// that calls them. Before glibc 2.34 its threads were in a library of their own.
    /// </summary>
    internal static bool IsSystemLibrary(string? fileName) => fileName is not null && (
        fileName is "libc.so.6" or "libpthread.so.0" or "libstdc++.so.6"
        || fileName.StartsWith("ld-musl-", StringComparison.Ordinal) || fileName.StartsWith("libc.musl-", StringComparison.Ordinal)
        || IsOldGlibc(fileName)
        || fileName.ToLowerInvariant() is "ntdll.dll" or "kernelbase.dll" or "kernel32.dll" or "msvcp140.dll" or "ucrtbase.dll");

    // The files are named after the version, as in libpthread-2.31.so, and the mapping of an older system names the file.
    private static bool IsOldGlibc(string fileName) =>
        (fileName.StartsWith("libc-2.", StringComparison.Ordinal) || fileName.StartsWith("libpthread-2.", StringComparison.Ordinal)) && fileName.EndsWith(".so", StringComparison.Ordinal);

    /// <summary>
    /// The thread that holds the mutex another thread waits for: glibc keeps its ID in the mutex, and the waiting thread
    /// stopped in the system call that it gave the mutex's address to, in rdi. Null when that is no thread of the dump, as
    /// for a mutex whose memory the dump lacks.
    /// </summary>
    private static uint? MutexOwner(IDataReader memory, uint waiter, string library, string function)
    {
        if (!(library is "libc.so.6" or "libpthread.so.0" || IsOldGlibc(library)) || !PublicName(function).StartsWith("pthread_mutex_", StringComparison.Ordinal)
            || memory is not IThreadReader threads)
        {
            return null;
        }

        byte[] context = new byte[Marshal.SizeOf<AMD64Context>()];
        if (!memory.GetThreadContext(waiter, ControlAndInteger, context))
        {
            return null;
        }

        Span<byte> mutex = stackalloc byte[MutexOwnerOffset + sizeof(uint)];
        if (memory.Read(MemoryMarshal.Read<AMD64Context>(context).Rdi, mutex) != mutex.Length || BinaryPrimitives.ReadUInt32LittleEndian(mutex) == 0)
        {
            return null;
        }

        uint owner = BinaryPrimitives.ReadUInt32LittleEndian(mutex[MutexOwnerOffset..]);
        return owner != waiter && threads.EnumerateOSThreadIds().Contains(owner) ? owner : null;
    }

    // A symbol table names the function itself, as in ___pthread_mutex_lock and __GI___pthread_mutex_lock; exports carry a version.
    private static string PublicName(string function)
    {
        string name = WithoutVersion(function).TrimStart('_');
        return name.StartsWith("GI_", StringComparison.Ordinal) ? name[3..].TrimStart('_') : name;
    }

    private static string WithoutVersion(string function) => function.IndexOf('@', StringComparison.Ordinal) is > 0 and var at ? function[..at] : function;
}
