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
/// can be a malloc arena the kernel merged with it, and on macOS a region of the managed heap, and words there would
/// make dead objects look live.
/// </summary>
public sealed class StackScanTests
{
    // glibc's struct pthread sits between its control block and the end of the stack mapping; it is about 2.3 KB.
    private const ulong MaxThreadDescriptorBytes = 16 * 1024;

    private const ulong MaxStackBytes = 64 * 1024 * 1024;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    /// <summary>
    /// Whether the dump saved the thread's registers outside its stack: on Linux the runtime handles the SIGSEGV of a
    /// stack overflow or of a fault in native code on the thread's alternate signal stack, a small mapping of its own,
    /// and writes the crash dump from there.
    /// </summary>
    private static bool OnItsSignalStack(CorpusCase corpusCase, ClrThread thread) =>
        corpusCase.Scenario is "stack-overflow" or "native-crash"
        && corpusCase.Labels["dump"]!["os"]!.GetValue<string>() == "linux"
        && thread.ManagedThreadId == corpusCase.Facts["thread"]!["managedThreadId"]!.GetValue<int>();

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
        foreach (ClrThread thread in dump.Runtime.Threads.Where(t => t.IsAlive && t.OSThreadId != 0 && !OnItsSignalStack(corpusCase, t)))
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
    public void The_stack_bounds_the_runtime_caches_are_found_where_it_does_not_publish_them(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.IsNetFramework)
        {
            Assert.Skip("Only .NET runtimes are searched for the stack bounds they cache; .NET Framework runs on Windows, whose dumps record them.");
        }

        using OpenDump dump = corpusCase.Open();
        IDataReader reader = dump.Runtime.DataTarget.DataReader;
        List<(ulong Thread, ulong StackPointer)> threads = [];
        foreach (ClrThread thread in dump.Runtime.Threads.Where(t => t.IsAlive && t.OSThreadId != 0 && !OnItsSignalStack(corpusCase, t)))
        {
            if (StackPointer(reader, thread.OSThreadId) is { } stackPointer)
            {
                threads.Add((thread.Address, stackPointer));
            }
        }

        Assert.NotEmpty(threads);
        int? found = HeapGraph.ScanCachedStackBounds(reader, threads);
        Assert.NotNull(found);

        // From .NET 11 on, the search must find the offsets the runtime publishes.
        if (RuntimeDataDescriptor.TryRead(reader, dump.Runtime.ClrInfo.ContractDescriptorAddress) is { } descriptor)
        {
            Assert.True(descriptor.TryGetOffset("Thread", "CachedStackBase", out int baseOffset));
            Assert.True(descriptor.TryGetOffset("Thread", "CachedStackLimit", out int limitOffset));
            Assert.Equal(baseOffset, found);
            Assert.Equal(limitOffset, found + reader.PointerSize);
        }

        foreach ((ulong thread, ulong stackPointer) in threads)
        {
            Assert.True(reader.ReadPointer(thread + (ulong)found.Value, out ulong stackBase));
            Assert.True(reader.ReadPointer(thread + (ulong)(found.Value + reader.PointerSize), out ulong stackLimit));
            Assert.NotEqual(0UL, stackBase);
            Assert.InRange(stackPointer, stackLimit, stackBase - 1);
        }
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

        // The stack base the runtime caches, which .NET 11 publishes and the heap graph finds before it, must agree with
        // the control block.
        using OpenDump dump = corpusCase.Open();
        IDataReader reader = dump.Runtime.DataTarget.DataReader;
        int? published = RuntimeDataDescriptor.TryRead(reader, dump.Runtime.ClrInfo.ContractDescriptorAddress) is { } descriptor &&
            descriptor.TryGetOffset("Thread", "CachedStackBase", out int offset) ? offset : null;
        Assert.Equal(corpusCase.RuntimeMajorVersion >= 11, published is not null);
        int? baseOffset = published ?? HeapGraph.ScanCachedStackBounds(reader, [.. dump.Runtime.Threads
            .Where(t => t.IsAlive && t.OSThreadId != 0 && !OnItsSignalStack(corpusCase, t))
            .Select(t => (t.Address, StackPointer: StackPointer(reader, t.OSThreadId)))
            .Where(static t => t.StackPointer is not null)
            .Select(static t => (t.Address, t.StackPointer!.Value))]);
        Assert.NotNull(baseOffset);

        int threads = 0;
        foreach (ClrThread thread in dump.Runtime.Threads)
        {
            if (!thread.IsAlive || thread.OSThreadId == 0 || OnItsSignalStack(corpusCase, thread) || StackPointer(reader, thread.OSThreadId) is not { } stackPointer)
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
            Assert.True(reader.ReadPointer(thread.Address + (ulong)baseOffset.Value, out ulong stackBase));
            Assert.InRange(controlBlock, stackPointer + 1, stackBase - 1);
            Assert.True(stackBase - controlBlock <= MaxThreadDescriptorBytes, $"Thread {thread.ManagedThreadId}: control block {controlBlock:x}, stack base {stackBase:x}.");

            threads++;
        }

        Assert.True(threads > 0);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_stack_word_into_a_buffer_is_not_taken_for_the_object_its_contents_look_like(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "idle")
        {
            return;
        }

        var facts = corpusCase.Facts;
        using OpenDump dump = corpusCase.Open();
        ClrThread worker = dump.Thread(facts["worker"]!["managedThreadId"]!.GetValue<int>());
        ulong lookalike = facts["lookalikeAddress"]!.GetValue<ulong>();
        Assert.Contains(lookalike, StackWords(dump.Runtime.DataTarget.DataReader, worker.OSThreadId));

        var heap = new HeapGraph(dump.Runtime, TestContext.Current.CancellationToken);

        Assert.False(heap.IsLive(lookalike));
        Assert.DoesNotContain(heap.RootReferences, r => r.Object == lookalike);

        // An object only the stack references is still found.
        ulong item = Assert.Single(dump.Runtime.Heap.EnumerateObjects(), o => o.Type?.Name == facts["stackOnlyType"]!.GetValue<string>()).Address;
        Assert.True(heap.IsLive(item));
        Assert.Contains(heap.Roots, r => r.Object == item && r.Kind == RootKind.Stack && r.Name == $"stack of thread {worker.ManagedThreadId}");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_stack_word_is_taken_for_an_object_only_where_one_starts(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        var heap = new HeapGraph(dump.Runtime, TestContext.Current.CancellationToken);

        ClrHeap clrHeap = dump.Runtime.Heap;
        var words = heap.RootReferences.Where(static r => r.Kind == RootKind.Stack).Select(static r => r.Object).ToHashSet();
        Assert.NotEmpty(words);
        foreach (var bySegment in words.GroupBy(clrHeap.GetSegmentByAddress))
        {
            Assert.NotNull(bySegment.Key);
            HashSet<ulong> starts = [.. bySegment.Key.EnumerateObjects().Select(static o => o.Address)];
            Assert.All(bySegment, word => Assert.True(starts.Contains(word), $"No object starts at {word:x}."));
        }
    }

    // The thread's registers and the words of its stack up to 256 KiB above its stack pointer.
    private static ulong[] StackWords(IDataReader reader, uint osThreadId)
    {
        const int Bytes = 256 * 1024;
        byte[] context = new byte[ThreadRegisters.ContextSize];
        var (stackPointer, registers) = ThreadRegisters.Read(reader, osThreadId, context) ?? throw new InvalidOperationException($"No context for OS thread {osThreadId}.");
        byte[] stack = new byte[Bytes];
        int read = 0;
        while (read < Bytes && reader.Read(stackPointer + (ulong)read, stack.AsSpan(read)) is > 0 and var count)
        {
            read += count;
        }

        Span<byte> words = stack.AsSpan(0, read / reader.PointerSize * reader.PointerSize);
        return reader.PointerSize == sizeof(ulong)
            ? [.. registers, .. MemoryMarshal.Cast<byte, ulong>(words)]
            : [.. registers, .. MemoryMarshal.Cast<byte, uint>(words).ToArray().Select(static w => (ulong)w)];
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
