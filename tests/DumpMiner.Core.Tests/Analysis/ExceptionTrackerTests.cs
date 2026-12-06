// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Analysis;

public sealed class ExceptionTrackerTests
{
    private const uint Unhandled = 0x800;
    private static readonly ExceptionInfoLayout Layout = new(Flags: 0, Record: 8, Object: 16, Previous: 24);

    [Fact]
    public void A_chain_without_a_mark_gives_the_innermost_exception()
    {
        var memory = new Memory();
        memory.Info(0x1000, flags: 0x4, code: 0xe0434352, thrown: 0xa0, previous: 0x2000);
        memory.Info(0x2000, flags: 0x4, code: 0xc0000005, thrown: 0xb0, previous: 0);

        Assert.Equal(new DispatchedException(false, 0xe0434352, 0xa0), ExceptionTracker.Walk(memory, 0x1000, Layout));
    }

    [Fact]
    public void A_marked_exception_below_a_nested_one_is_the_one_reported()
    {
        var memory = new Memory();
        memory.Info(0x1000, flags: 0x4, code: 0xe0434352, thrown: 0xa0, previous: 0x2000);
        memory.Info(0x2000, flags: Unhandled, code: 0xc0000005, thrown: 0xb0, previous: 0);

        Assert.Equal(new DispatchedException(true, 0xc0000005, 0xb0), ExceptionTracker.Walk(memory, 0x1000, Layout));
    }

    [Fact]
    public void A_chain_that_cannot_be_read_to_its_end_gives_nothing()
    {
        var memory = new Memory();
        memory.Info(0x1000, flags: 0x4, code: 0xe0434352, thrown: 0xa0, previous: 0x2000);

        Assert.Null(ExceptionTracker.Walk(memory, 0x1000, Layout));
    }

    [Fact]
    public void A_mark_found_before_an_unreadable_link_still_counts()
    {
        var memory = new Memory();
        memory.Info(0x1000, flags: Unhandled, code: 0xe0434352, thrown: 0xa0, previous: 0x2000);

        Assert.Equal(new DispatchedException(true, 0xe0434352, 0xa0), ExceptionTracker.Walk(memory, 0x1000, Layout));
    }

    [Fact]
    public void A_cycle_ends_the_walk_without_a_result()
    {
        var memory = new Memory();
        memory.Info(0x1000, flags: 0x4, code: 0xe0434352, thrown: 0xa0, previous: 0x2000);
        memory.Info(0x2000, flags: 0x4, code: 0xe0434352, thrown: 0xb0, previous: 0x1000);

        Assert.Null(ExceptionTracker.Walk(memory, 0x1000, Layout));
    }

    [Fact]
    public void A_missing_exception_record_leaves_the_code_unknown()
    {
        var memory = new Memory();
        memory.Info(0x1000, flags: Unhandled, code: null, thrown: 0xa0, previous: 0);

        Assert.Equal(new DispatchedException(true, 0, 0xa0), ExceptionTracker.Walk(memory, 0x1000, Layout));
    }

    [Fact]
    public void No_exception_gives_nothing() => Assert.Null(ExceptionTracker.Walk(new Memory(), 0, Layout));

    /// <summary>Sparse 64-bit memory: words written at their addresses, every other read fails.</summary>
    private sealed class Memory : IMemoryReader
    {
        private readonly Dictionary<ulong, ulong> _words = [];

        public int PointerSize => 8;

        public void Info(ulong address, uint flags, uint? code, ulong thrown, ulong previous)
        {
            _words[address + (ulong)Layout.Flags] = flags;
            _words[address + (ulong)Layout.Object] = thrown;
            _words[address + (ulong)Layout.Previous] = previous;
            if (code is { } value)
            {
                ulong record = address + 0x800;
                _words[address + (ulong)Layout.Record] = record;
                _words[record] = value;
            }
            else
            {
                _words[address + (ulong)Layout.Record] = 0;
            }
        }

        public int Read(ulong address, Span<byte> buffer)
        {
            if (buffer.Length > sizeof(ulong) || !_words.TryGetValue(address, out ulong word))
            {
                return 0;
            }

            Span<byte> bytes = stackalloc byte[sizeof(ulong)];
            BinaryPrimitives.WriteUInt64LittleEndian(bytes, word);
            bytes[..buffer.Length].CopyTo(buffer);
            return buffer.Length;
        }

        public bool Read<T>(ulong address, out T value)
            where T : unmanaged
        {
            value = default;
            return Read(address, MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref value, 1))) == Unsafe.SizeOf<T>();
        }

        public T Read<T>(ulong address)
            where T : unmanaged => Read(address, out T value) ? value : default;

        public bool ReadPointer(ulong address, out ulong value) => Read(address, out value);

        public ulong ReadPointer(ulong address) => Read<ulong>(address);
    }
}
