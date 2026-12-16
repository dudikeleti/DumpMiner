// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DumpMiner.Corpus.Scenarios.Interop;

internal sealed class NativeHandleWrapper
{
    private static readonly ManualResetEventSlim NeverSet = new();
    private static int s_finalizing;

    public static ManualResetEventSlim FinalizerBlocked { get; } = new();

    ~NativeHandleWrapper()
    {
        // The defect: a finalizer that waits on something another thread was supposed to signal.
        if (Interlocked.Exchange(ref s_finalizing, 1) == 0)
        {
            FinalizerBlocked.Set();
            NeverSet.Wait();
        }
    }
}

internal sealed class SpoolFileHandle
{
    private static int s_finalizing;

    public static ManualResetEventSlim FinalizerAsleep { get; } = new();

    ~SpoolFileHandle()
    {
        // The defect: the finalizer sleeps until the spooler interrupts it, and nothing ever does.
        if (Interlocked.Exchange(ref s_finalizing, 1) == 0)
        {
            FinalizerAsleep.Set();
            Thread.Sleep(Timeout.Infinite);
        }
    }
}

internal sealed class SlowHandleWrapper
{
    private static int s_finalized;

    public static int Finalized => Volatile.Read(ref s_finalized);

    ~SlowHandleWrapper()
    {
        // Slow, not blocked: every release takes a while, then returns.
        Thread.Sleep(20);
        Interlocked.Increment(ref s_finalized);
    }
}

/// <summary>A native pixel buffer that an image encoder fills.</summary>
internal static partial class PixelBuffer
{
    /// <summary>The C runtime's <c>memset</c>, through which <see cref="Clear"/> runs: libc's, or msvcrt's on Windows.</summary>
    public static string NativeMethod => OperatingSystem.IsWindows()
        ? "DumpMiner.Corpus.Scenarios.Interop.PixelBuffer.MemsetWindows"
        : "DumpMiner.Corpus.Scenarios.Interop.PixelBuffer.MemsetUnix";

    // The defect: the buffer's allocation failed and returned null, which nothing checked, so memset writes at address 0.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Clear(nint pixels, int bytes) =>
        _ = OperatingSystem.IsWindows() ? MemsetWindows(pixels, 0, (nuint)bytes) : MemsetUnix(pixels, 0, (nuint)bytes);

    [LibraryImport("libc", EntryPoint = "memset")]
    private static partial nint MemsetUnix(nint destination, int value, nuint count);

    [LibraryImport("msvcrt", EntryPoint = "memset")]
    private static partial nint MemsetWindows(nint destination, int value, nuint count);
}
