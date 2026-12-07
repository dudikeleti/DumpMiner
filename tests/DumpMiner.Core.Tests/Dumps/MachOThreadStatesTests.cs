// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;
using static DumpMiner.Tests.TestSupport.DumpFiles;

namespace DumpMiner.Tests.Dumps;

public sealed class MachOThreadStatesTests : IDisposable
{
    private const int ThreadsAt = 32;
    private const ulong LegacyListAddress = 0x7FFF_FFFF_0000_0000;

    private readonly string _file = Path.GetTempFileName();

    public void Dispose() => File.Delete(_file);

    [Theory]
    [InlineData(MachOArm64)]
    [InlineData(MachOX64)]
    public void ClrMD_cannot_open_a_core_with_two_threads_saved_without_registers(uint cpu)
    {
        File.WriteAllBytes(_file, TwoZeroThreads(cpu));

        // If this starts to pass, ClrMD keys such threads apart and MachOThreadStates can go.
        var thrown = Assert.Throws<ArgumentException>(() => DataTarget.LoadDump(_file).Dispose());
        Assert.Contains("same key", thrown.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(MachOArm64, 0x7FFF_FFF0_0000UL)]
    [InlineData(MachOX64, 0x7FFF_FFF0_0000UL)]
    [InlineData(MachOArm64, LegacyListAddress)]
    [InlineData(MachOX64, LegacyListAddress)]
    public void ClrMD_opens_the_core_without_the_zero_threads_and_keeps_the_others(uint cpu, ulong listAddress)
    {
        File.WriteAllBytes(_file, TwoZeroThreads(cpu, listAddress));
        int length = MachOThread(cpu, 0, 0).Length;

        (long[] commands, IReadOnlySet<uint> threads) = MachOThreadStates.Find(_file, new DataTargetLimits());
        using DataTarget target = MachOThreadStates.LoadDump(_file, new DataTargetOptions());

        Assert.Equal([ThreadsAt + length, ThreadsAt + (2 * length)], commands);
        Assert.Equal([102u, 103u], threads.Order());
        Assert.Equal([101u, 104u], ((IThreadReader)target.DataReader).EnumerateOSThreadIds().Order());
        Assert.True(MachOThreadStates.HidRegisters(target, 102));
        Assert.True(MachOThreadStates.HidRegisters(target, 103));
        Assert.False(MachOThreadStates.HidRegisters(target, 101));
    }

    [Fact]
    public void DumpSession_opens_the_core()
    {
        File.WriteAllBytes(_file, TwoZeroThreads(MachOArm64));

        using DumpSession session = DumpSession.Open(_file, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(DumpOS.MacOS, session.Summary.OS);
        Assert.Empty(session.Summary.Runtimes);
    }

    [Fact]
    public void Three_zero_threads_are_hidden_together()
    {
        File.WriteAllBytes(_file, MachOCore(
            MachOArm64,
            [(101, 0x7000_1000), (102, 0), (103, 0), (104, 0)],
            [MachOThread(MachOArm64, 0x7000_1000, 0x1_0000), MachOThread(MachOArm64, 0, 0), MachOThread(MachOArm64, 0, 0), MachOThread(MachOArm64, 0, 0)]));

        using DataTarget target = MachOThreadStates.LoadDump(_file, new DataTargetOptions());

        Assert.Equal(3, MachOThreadStates.Find(_file, new DataTargetLimits()).Commands.Length);
        Assert.Equal([101u], ((IThreadReader)target.DataReader).EnumerateOSThreadIds());
    }

    [Fact]
    public void A_stack_pointer_listed_twice_is_keyed_by_the_last_ID_as_ClrMD_keys_it()
    {
        // Thread 3 is not listed, so ClrMD keys it by its index, which becomes 1 once threads 1 and 2 are hidden. Thread 0
        // gets ID 5, listed last for its stack pointer, so the IDs stay apart; had it got ID 1, they would not.
        File.WriteAllBytes(_file, MachOCore(
            MachOArm64,
            [(1, 0x7000_1000), (5, 0x7000_1000), (102, 0), (103, 0)],
            [MachOThread(MachOArm64, 0x7000_1000, 0x1_0000), MachOThread(MachOArm64, 0, 0), MachOThread(MachOArm64, 0, 0), MachOThread(MachOArm64, 0x7000_9000, 0x1_0000)]));

        using DataTarget target = MachOThreadStates.LoadDump(_file, new DataTargetOptions());

        Assert.Equal(2, MachOThreadStates.Find(_file, new DataTargetLimits()).Commands.Length);
        Assert.Equal([1u, 5u], ((IThreadReader)target.DataReader).EnumerateOSThreadIds().Order());
    }

    [Fact]
    public void Threads_are_not_hidden_when_a_thread_after_them_would_then_share_an_ID()
    {
        // Thread 3 is not listed, so ClrMD keys it by its index, which becomes 1 once threads 1 and 2 are hidden: the ID
        // listed for thread 0.
        File.WriteAllBytes(_file, MachOCore(
            MachOArm64,
            [(1, 0x7000_1000), (102, 0), (103, 0)],
            [MachOThread(MachOArm64, 0x7000_1000, 0x1_0000), MachOThread(MachOArm64, 0, 0), MachOThread(MachOArm64, 0, 0), MachOThread(MachOArm64, 0x7000_9000, 0x1_0000)]));

        Assert.Empty(MachOThreadStates.Find(_file, new DataTargetLimits()).Commands);
    }

    [Fact]
    public void A_core_whose_threads_ClrMD_keys_apart_is_opened_as_it_is()
    {
        File.WriteAllBytes(_file, MachOCore(
            MachOArm64,
            [(101, 0x7000_1000), (102, 0)],
            [MachOThread(MachOArm64, 0x7000_1000, 0x1_0000), MachOThread(MachOArm64, 0, 0)]));

        using DataTarget target = MachOThreadStates.LoadDump(_file, new DataTargetOptions());

        Assert.Empty(MachOThreadStates.Find(_file, new DataTargetLimits()).Commands);
        Assert.False(MachOThreadStates.HidRegisters(target, 102));
    }

    [Fact]
    public void A_thread_list_without_its_signature_is_memory_to_ClrMD()
    {
        // ClrMD keys every thread by its index then, so the zero threads do not collide.
        File.WriteAllBytes(_file, TwoZeroThreads(MachOArm64, signature: "THREADINFX"));

        using DataTarget target = MachOThreadStates.LoadDump(_file, new DataTargetOptions());

        Assert.Empty(MachOThreadStates.Find(_file, new DataTargetLimits()).Commands);
        Assert.Equal([0u, 1u, 2u, 3u], ((IThreadReader)target.DataReader).EnumerateOSThreadIds().Order());
    }

    [Fact]
    public void Threads_saved_with_one_stack_pointer_and_a_register_are_not_hidden()
    {
        // Hiding them would lose their registers; the dump fails to open as before.
        File.WriteAllBytes(_file, MachOCore(
            MachOArm64,
            [(101, 0x7000_1000), (102, 0x7000_1000)],
            [MachOThread(MachOArm64, 0x7000_1000, 0x1_0000), MachOThread(MachOArm64, 0x7000_1000, 0x1_0000)]));

        Assert.Empty(MachOThreadStates.Find(_file, new DataTargetLimits()).Commands);
    }

    [Theory]
    [InlineData(MachOArm64, 40)]
    [InlineData(MachOArm64, 240)]
    [InlineData(MachOArm64, 256)]
    [InlineData(MachOX64, 0)]
    [InlineData(MachOX64, 128)]
    public void Threads_saved_without_a_stack_pointer_but_with_a_register_are_not_hidden(uint cpu, int register)
    {
        byte[] zero = MachOThread(cpu, 0, 0);
        byte[] other = [.. zero];
        other[16 + register + 7] = 1;
        File.WriteAllBytes(_file, MachOCore(
            cpu,
            [(101, 0x7000_1000), (102, 0), (103, 0)],
            [MachOThread(cpu, 0x7000_1000, 0x1_0000), zero, other]));

        Assert.Empty(MachOThreadStates.Find(_file, new DataTargetLimits()).Commands);
    }

    public static TheoryData<string> OtherLayouts => ["no-state", "registers-only", "floating-point-first", "debug-first", "registers-twice", "trailing-state"];

    [Theory]
    [MemberData(nameof(OtherLayouts))]
    public void A_thread_command_that_createdump_does_not_write_is_left_to_ClrMD(string layout)
    {
        byte[] zero = new byte[272];
        byte[] neon = new byte[528];
        byte[] other = layout switch
        {
            "no-state" => MachOThread(),
            "registers-only" => MachOThread((6, zero)),
            "floating-point-first" => MachOThread((17, neon), (6, zero)),
            "debug-first" => MachOThread((15, new byte[520]), (17, neon)),
            "registers-twice" => MachOThread((6, zero), (6, zero)),
            _ => MachOThread((6, zero), (17, neon), (15, new byte[16])),
        };
        File.WriteAllBytes(_file, MachOCore(
            MachOArm64,
            [(101, 0x7000_1000), (102, 0), (103, 0)],
            [MachOThread(MachOArm64, 0x7000_1000, 0x1_0000), MachOThread(MachOArm64, 0, 0), other]));

        Assert.Empty(MachOThreadStates.Find(_file, new DataTargetLimits()).Commands);
    }

    [Fact]
    public void A_core_with_a_second_thread_list_is_left_to_ClrMD()
    {
        // createdump writes one; more could add up to far more entries than the file holds.
        File.WriteAllBytes(_file, TwoZeroThreads(MachOArm64, lists: 2));

        Assert.Empty(MachOThreadStates.Find(_file, new DataTargetLimits()).Commands);
    }

    [Fact]
    public void A_core_past_ClrMD_limits_is_left_to_ClrMD()
    {
        File.WriteAllBytes(_file, TwoZeroThreads(MachOArm64));

        Assert.Empty(MachOThreadStates.Find(_file, new DataTargetLimits { MaxMachOLoadCommands = 4 }).Commands);
        Assert.Empty(MachOThreadStates.Find(_file, new DataTargetLimits { MaxThreads = 3 }).Commands);
        Assert.Equal(2, MachOThreadStates.Find(_file, new DataTargetLimits { MaxMachOLoadCommands = 5, MaxThreads = 4 }).Commands.Length);
    }

    [Fact]
    public void A_file_that_is_not_a_core_or_ends_early_is_left_to_ClrMD()
    {
        File.WriteAllBytes(_file, new byte[4096]);
        Assert.Empty(MachOThreadStates.Find(_file, new DataTargetLimits()).Commands);

        byte[] core = TwoZeroThreads(MachOArm64);
        File.WriteAllBytes(_file, core[..^8]);
        Assert.Empty(MachOThreadStates.Find(_file, new DataTargetLimits()).Commands);

        File.WriteAllBytes(_file, core[..200]);
        Assert.Empty(MachOThreadStates.Find(_file, new DataTargetLimits()).Commands);
    }

    [Fact]
    public void A_masked_stream_reads_zero_only_in_its_ranges()
    {
        byte[] bytes = [.. Enumerable.Range(1, 32).Select(static i => (byte)i)];
        var stream = new MaskedStream(new MemoryStream(bytes), [(4, 4), (20, 4)]);
        byte[] expected = [.. bytes];
        expected.AsSpan(4, 4).Clear();
        expected.AsSpan(20, 4).Clear();

        byte[] read = new byte[32];
        stream.Position = 2;
        Assert.Equal(4, stream.Read(read, 2, 4));
        Assert.Equal(26, stream.Read(read.AsSpan(6)));
        stream.Position = 0;
        read[0] = (byte)stream.ReadByte();
        read[1] = (byte)stream.ReadByte();

        Assert.Equal(expected, read);
        stream.Seek(5, SeekOrigin.Begin);
        Assert.Equal(0, stream.ReadByte());
        Assert.False(stream.CanWrite);
        stream.Dispose();
        Assert.False(stream.CanRead);
    }

    // Threads 102 and 103 are saved with zero registers but the status flags, as in the cores that ClrMD cannot open, so
    // the thread list gives both stack pointer 0.
    private static byte[] TwoZeroThreads(uint cpu, ulong listAddress = 0x7FFF_FFF0_0000, string signature = "THREADINFO", int lists = 1) => MachOCore(
        cpu,
        [(101, 0x7000_1000), (102, 0), (103, 0), (104, 0x7000_9000)],
        [MachOThread(cpu, 0x7000_1000, 0x1_0000), MachOThread(cpu, 0, 0), MachOThread(cpu, 0, 0), MachOThread(cpu, 0x7000_9000, 0x1_0000)],
        listAddress,
        signature,
        lists);
}
