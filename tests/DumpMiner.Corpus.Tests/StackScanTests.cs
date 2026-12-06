// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The heap graph scans a thread's stack only up to where the stack ends. On Linux the memory past a thread's stack
/// can be a malloc arena the kernel merged with it, and words there would make dead objects look live.
/// </summary>
public sealed class StackScanTests
{
    // glibc's struct pthread sits between its control block and the end of the stack mapping; it is about 2.3 KB.
    private const ulong MaxThreadDescriptorBytes = 16 * 1024;

    private const ulong MaxStackBytes = 64 * 1024 * 1024;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_runtime_publishes_where_each_thread_stack_ends(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.RuntimeMajorVersion < 11)
        {
            Assert.Skip("The runtime publishes each thread's stack bounds from .NET 11 on.");
        }

        using OpenDump dump = corpusCase.Open();
        IDataReader reader = dump.Runtime.DataTarget.DataReader;
        var descriptor = RuntimeDataDescriptor.TryRead(reader, dump.Runtime.ClrInfo.ContractDescriptorAddress);
        Assert.NotNull(descriptor);
        Assert.True(descriptor.TryGetOffset("Thread", "CachedStackBase", out int baseOffset));
        Assert.True(descriptor.TryGetOffset("Thread", "CachedStackLimit", out int limitOffset));

        int threads = 0;
        foreach (ClrThread thread in dump.Runtime.Threads.Where(static t => t.IsAlive && t.OSThreadId != 0))
        {
            if (StackPointer(reader, thread.OSThreadId) is not { } stackPointer)
            {
                continue;
            }

            Assert.True(reader.ReadPointer(thread.Address + (ulong)baseOffset, out ulong stackBase));
            Assert.True(reader.ReadPointer(thread.Address + (ulong)limitOffset, out ulong stackLimit));
            Assert.InRange(stackPointer, stackLimit, stackBase - 1);
            if (OperatingSystem.IsWindows())
            {
                Assert.Equal(thread.StackBase, stackBase);
            }

            threads++;
        }

        Assert.True(threads > 0);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_thread_control_block_ends_each_stack_but_the_main_thread_one(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (!OperatingSystem.IsLinux() || RuntimeInformation.OSArchitecture != Architecture.X64)
        {
            Assert.Skip("Only x64 glibc is searched for the thread control block at the top of the stack.");
        }

        // .NET 11 publishes where each stack ends, which the control block must agree with; before it, the heap graph
        // relies on the control block alone.
        using OpenDump dump = corpusCase.Open();
        IDataReader reader = dump.Runtime.DataTarget.DataReader;
        int? baseOffset = RuntimeDataDescriptor.TryRead(reader, dump.Runtime.ClrInfo.ContractDescriptorAddress) is { } descriptor &&
            descriptor.TryGetOffset("Thread", "CachedStackBase", out int offset) ? offset : null;
        Assert.Equal(corpusCase.RuntimeMajorVersion >= 11, baseOffset is not null);

        int threads = 0;
        foreach (ClrThread thread in dump.Runtime.Threads)
        {
            if (!thread.IsAlive || thread.OSThreadId == 0 || StackPointer(reader, thread.OSThreadId) is not { } stackPointer)
            {
                continue;
            }

            ulong controlBlock = HeapGraph.FindThreadControlBlock(reader, stackPointer);
            if (thread.OSThreadId == (uint)dump.ProcessId)
            {
                // The main thread's control block is not on its stack, so the scan runs to the end of the stack mapping.
                Assert.Equal(0UL, controlBlock);
                continue;
            }

            Assert.InRange(controlBlock, stackPointer + 1, stackPointer + MaxStackBytes);
            if (baseOffset is { } cached)
            {
                Assert.True(reader.ReadPointer(thread.Address + (ulong)cached, out ulong stackBase));
                Assert.InRange(controlBlock, stackPointer + 1, stackBase - 1);
                Assert.True(stackBase - controlBlock <= MaxThreadDescriptorBytes, $"Thread {thread.ManagedThreadId}: control block {controlBlock:x}, stack base {stackBase:x}.");
            }

            threads++;
        }

        Assert.True(threads > 0);
    }

    private static ulong? StackPointer(IDataReader reader, uint osThreadId)
    {
        byte[] context = new byte[Math.Max(Unsafe.SizeOf<AMD64Context>(), Unsafe.SizeOf<Arm64Context>())];
        return reader.Architecture switch
        {
            Architecture.X64 when reader.GetThreadContext(osThreadId, AMD64Context.Context | AMD64Context.ContextControl, context.AsSpan(0, Unsafe.SizeOf<AMD64Context>())) =>
                MemoryMarshal.Read<AMD64Context>(context).Rsp,
            Architecture.Arm64 when reader.GetThreadContext(osThreadId, Arm64Context.Context | Arm64Context.ContextControl, context.AsSpan(0, Unsafe.SizeOf<Arm64Context>())) =>
                MemoryMarshal.Read<Arm64Context>(context).Sp,
            _ => null,
        };
    }
}
