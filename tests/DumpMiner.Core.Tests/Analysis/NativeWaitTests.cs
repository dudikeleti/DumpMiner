// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Core.Tests.Analysis;

public sealed class NativeWaitTests
{
    [Theory]
    [InlineData("pthread_mutex_lock@@GLIBC_2.2.5", "Lock")]
    [InlineData("pthread_mutex_lock", "Lock")]
    [InlineData("___pthread_mutex_lock", "Lock")]
    [InlineData("__GI___pthread_mutex_lock", "Lock")]
    [InlineData("__pthread_mutex_timedlock", "Lock")]
    [InlineData("pthread_rwlock_wrlock@@GLIBC_2.34", "Lock")]
    [InlineData("RtlEnterCriticalSection", "Lock")]
    [InlineData("RtlAcquireSRWLockExclusive", "Lock")]
    [InlineData("pthread_cond_wait@@GLIBC_2.3.2", "Signal")]
    [InlineData("WaitForSingleObjectEx", "Signal")]
    [InlineData("pthread_join@GLIBC_2.2.5", "Thread")]
    public void A_function_that_waits_for_other_code_says_for_what(string function, string kind) =>
        Assert.Equal(kind, NativeWait.KindOf(function)?.ToString());

    // Sleeps, reads and unlocks end by themselves or by a device; the allocator's own lock is held for a moment.
    [Theory]
    [InlineData("usleep@@GLIBC_2.2.5")]
    [InlineData("clock_nanosleep")]
    [InlineData("__libc_read")]
    [InlineData("pthread_mutex_unlock")]
    [InlineData("pthread_mutex_trylock")]
    [InlineData("__lll_lock_wait_private")]
    [InlineData("NtWaitForAlertByThreadId")]
    [InlineData("SleepEx")]
    [InlineData("_")]
    [InlineData("")]
    public void Any_other_function_does_not(string function) => Assert.Null(NativeWait.KindOf(function));

    [Theory]
    [InlineData("libc.so.6")]
    [InlineData("libpthread.so.0")]
    [InlineData("libpthread-2.31.so")]
    [InlineData("libc-2.31.so")]
    [InlineData("ld-musl-x86_64.so.1")]
    [InlineData("ntdll.dll")]
    [InlineData("KERNELBASE.dll")]
    public void The_systems_libraries_wait_for_their_callers(string fileName) => Assert.True(NativeWait.IsSystemLibrary(fileName));

    [Theory]
    [InlineData("libe_sqlite3.so")]
    [InlineData("libc-client.so")]
    [InlineData("libcoreclr.so")]
    [InlineData("libSystem.Native.so")]
    [InlineData(null)]
    public void Any_other_library_waits_for_itself(string? fileName) => Assert.False(NativeWait.IsSystemLibrary(fileName));
}
