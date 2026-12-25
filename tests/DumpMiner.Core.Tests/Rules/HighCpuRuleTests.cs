// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Memory;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Rules;

/// <summary>Which threads DM0011 takes for running, and when one thread's CPU time is enough for a finding.</summary>
public sealed class HighCpuRuleTests
{
    private static readonly DateTimeOffset Captured = new(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_thread_whose_innermost_frame_is_managed_code_and_that_makes_no_blocking_call_waits_for_nothing()
    {
        Assert.True(HighCpuRule.WaitsForNothing(Activity(Blocking.None, waitsForTask: false, Managed(), Managed())));

        // Code the runtime made, such as a compiled regular expression, is managed code without a method the dump names.
        Assert.True(HighCpuRule.WaitsForNothing(Activity(Blocking.None, waitsForTask: false, Managed(), Runtime("InlinedCallFrame"))));
    }

    [Fact]
    public void A_thread_in_a_call_into_native_code_may_wait_there()
    {
        // As a thread blocked in a socket's accept is: .NET does not classify the call as a wait.
        Assert.False(HighCpuRule.WaitsForNothing(Activity(Blocking.None, waitsForTask: false, Runtime("InlinedCallFrame"), Managed())));
        Assert.False(HighCpuRule.WaitsForNothing(Activity(Blocking.None, waitsForTask: false)));
    }

    [Theory]
    [InlineData("DynamicHelperFrame")]
    [InlineData("CallCountingHelperFrame")]
    public void A_thread_for_which_the_runtime_works_waits_for_nothing(string frame)
    {
        Assert.True(HighCpuRule.WaitsForNothing(Activity(Blocking.None, waitsForTask: false, Runtime(frame), Managed())));
        Assert.False(HighCpuRule.WaitsForNothing(Activity(Blocking.Wait, waitsForTask: false, Runtime(frame), Managed())));
    }

    [Theory]
    [InlineData("Interop+ZLib.Deflate", "System.IO.Compression.Deflater.Deflate")]
    [InlineData("Interop+Crypto.<Pbkdf2>g____PInvoke|79_0", "Interop+Crypto.Pbkdf2", "System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2Core")]
    [InlineData("Interop+AppleCrypto.Pbkdf2", "System.Security.Cryptography.Pbkdf2Implementation.Fill")]
    [InlineData("System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2Core")]
    [InlineData("System.Security.Cryptography.SHA256+Implementation.HashData")]
    [InlineData("System.Globalization.CompareInfo.IcuCompareString")]
    [InlineData("Interop+Ssl.SslWrite", "Interop+OpenSsl.Encrypt", "System.Net.Security.SslStreamPal.EncryptMessage")]
    [InlineData("System.RuntimeTypeHandle.<InternalAllocNoChecks>g__InternalAllocNoChecksWorker|37_0", "System.RuntimeTypeHandle.InternalAllocNoChecks")]
    [InlineData("Interop+Sys.Receive", "System.Net.Sockets.SocketPal.SysReceive", "System.Net.Sockets.Socket.ReceiveAsync")]
    [InlineData("Interop+Sys.Receive", "System.Net.Sockets.SocketPal.SysReceive", "System.Net.Sockets.NetworkStream+<ReadAsync>d__47.MoveNext")]
    public void A_native_call_that_only_computes_or_never_blocks_works(params string[] called)
    {
        Assert.True(HighCpuRule.OnlyWorks(Methods(called)));
    }

    [Theory]
    [InlineData]
    [InlineData("Interop+Sys.Receive", "System.Net.Sockets.SocketPal.SysReceive", "System.Net.Sockets.Socket.Receive", "System.Net.Sockets.NetworkStream.Read")]
    [InlineData("Interop+Sys.Accept", "System.Net.Sockets.Socket.Accept")]
    [InlineData("Interop+Sys.Read", "System.IO.RandomAccess.ReadAtOffset", "System.IO.Compression.DeflateStream.Read")]
    [InlineData("Interop+Sys.FSync", "System.IO.RandomAccess.FlushToDisk")]
    [InlineData("Interop+Crypt32.CertGetCertificateChain", "System.Security.Cryptography.X509Certificates.ChainPal.BuildChain")]
    [InlineData("<PrivateImplementationDetails>.Call")]
    public void Any_other_native_call_may_wait(params string[] called)
    {
        Assert.False(HighCpuRule.OnlyWorks(Methods(called)));
    }

    [Theory]
    [InlineData(nameof(Blocking.Lock), false)]
    [InlineData(nameof(Blocking.Wait), false)]
    [InlineData(nameof(Blocking.Sleep), false)]
    [InlineData(nameof(Blocking.Join), false)]
    [InlineData(nameof(Blocking.None), true)]
    public void A_thread_that_spins_inside_a_wait_waits(string blocking, bool waitsForTask)
    {
        Assert.False(HighCpuRule.WaitsForNothing(Activity(Enum.Parse<Blocking>(blocking), waitsForTask, Managed(), Managed())));
    }

    [Theory]
    [InlineData(600, 590, 98)]
    [InlineData(600, 540, 90)]
    [InlineData(600, 539, 89)]
    [InlineData(10, 10, 100)]
    [InlineData(10, 11, 100)]
    public void The_cpu_share_is_the_cpu_time_over_the_life_rounded_down(int livedSeconds, int usedSeconds, int percent)
    {
        var time = new ThreadCpuTime(TimeSpan.FromSeconds(usedSeconds), Captured.AddSeconds(-livedSeconds));

        Assert.Equal(percent, HighCpuRule.CpuPercent(time, Captured));
    }

    [Fact]
    public void A_cpu_share_needs_when_the_thread_started_when_the_dump_was_written_and_a_life_long_enough_to_count()
    {
        Assert.Null(HighCpuRule.CpuPercent(new ThreadCpuTime(TimeSpan.FromSeconds(9), Captured.AddSeconds(-9.9)), Captured));
        Assert.Null(HighCpuRule.CpuPercent(new ThreadCpuTime(TimeSpan.FromSeconds(60), Started: null), Captured));
        Assert.Null(HighCpuRule.CpuPercent(new ThreadCpuTime(TimeSpan.FromSeconds(60), Captured.AddMinutes(-1)), capturedAt: null));
        Assert.Equal(100, HighCpuRule.CpuPercent(new ThreadCpuTime(HighCpuRule.MinLifetime, Captured - HighCpuRule.MinLifetime), Captured));
    }

    private static IEnumerable<(string Type, string Method)> Methods(string[] names) =>
        names.Select(static n => n.LastIndexOf('.') is var dot ? (n[..dot], n[(dot + 1)..]) : default);

    // The thread and the frames' contexts are not read.
    private static ThreadActivity Activity(Blocking blocking, bool waitsForTask, params ClrStackFrame[] frames) =>
        new(Thread: null!, blocking, waitsForTask, WaitsUntilTaskCompletes: false, IsThreadPoolThread: false, frames, CallerIndex: -1);

    private static ClrStackFrame Managed() => new(thread: null!, context: null!, 0x1000, 0x2000, ClrStackFrameKind.ManagedMethod, method: null!, frameName: null!);

    private static ClrStackFrame Runtime(string name) => new(thread: null!, context: null!, 0x1000, 0x2000, ClrStackFrameKind.Runtime, method: null!, frameName: name);
}
