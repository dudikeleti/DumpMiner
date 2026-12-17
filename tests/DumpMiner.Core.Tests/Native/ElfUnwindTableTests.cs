// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Native;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Native;

/// <summary>
/// Unwinding where an ELF module records no call frame information: in an entry of the procedure linkage table, which
/// linkers write none for, the return address is on top of the stack; anywhere else the walk stops.
/// </summary>
public sealed class ElfUnwindTableTests
{
    private const ulong Base = 0x7F00_0000_0000;
    private const ulong StackPointer = 0x7FFE_0000_1000;
    private const ulong ReturnAddress = 0x7F00_1234_5678;
    private const int ImageSize = 0x2000;
    private const int EhFrameHeader = 0x1000;
    private const int Code = 0x1800;

    // Entries as linkers write them: a lazy entry (jmp *GOT; push index; jmp to the first entry), an entry of .plt.sec
    // with endbr64 and a bnd prefix, and one without the prefix.
    public static TheoryData<int> Entries => [0x00, 0x10, 0x20];

    [Theory]
    [MemberData(nameof(Entries))]
    public void A_thread_stopped_at_a_linkage_table_entry_returns_to_the_address_on_top_of_the_stack(int entry)
    {
        UnwindStep step = Unwind(Code + entry, exact: true);

        X64Registers caller = Assert.IsType<X64Registers>(step.Caller);
        Assert.Equal(ReturnAddress, caller.Rip);
        Assert.False(caller.RipIsExact);
        Assert.Equal(StackPointer + 8, caller.StackPointer);
        Assert.Equal(NativeFrameSource.LeafFunction, step.Source);
    }

    [Theory]
    [InlineData(0x30)] // The table's first entry, which a lazy entry jumps to after a push: its caller is not on top.
    [InlineData(0x40)] // A function the module records no call frame information for, at its first instruction.
    public void Code_without_call_frame_information_that_does_not_jump_away_stops_the_walk(int offset)
    {
        UnwindStep step = Unwind(Code + offset, exact: true);

        Assert.Null(step.Caller);
        Assert.Equal(UnwindNote.NoUnwindInfo, step.Stop);
    }

    [Fact]
    public void A_return_address_into_a_linkage_table_entry_is_no_frame_stopped_there()
    {
        UnwindStep step = Unwind(Code + 0x01, exact: false);

        Assert.Null(step.Caller);
        Assert.Equal(UnwindNote.NoUnwindInfo, step.Stop);
    }

    private static UnwindStep Unwind(int offset, bool exact)
    {
        var memory = new Memory(new Dictionary<ulong, byte[]> { [Base] = Image(), [StackPointer] = BitConverter.GetBytes(ReturnAddress) });
        ModuleInfo info = Assert.IsType<ModuleInfo>(ModuleInfo.TryCreate(memory, Base, "libfake.so", new DataTargetLimits()), exactMatch: false);
        using var modules = new NativeModuleSet([info], memory, _ => null);
        UnwindTable table = Assert.IsType<UnwindTable>(modules.Find(Base + (ulong)offset)!.Unwind, exactMatch: false);

        var frame = new X64Registers { Rip = Base + (ulong)offset, RipIsExact = exact };
        frame.Set(X64Registers.Rsp, StackPointer);
        return table.Unwind(frame, new StackMemory(memory));
    }

    // A 64-bit ELF module with one loaded segment, a .eh_frame_hdr that lists no function, and code at Code.
    private static byte[] Image()
    {
        byte[] image = new byte[ImageSize];
        Span<byte> header = image;
        "\u007fELF"u8.CopyTo(header);
        header[4] = 2; // 64-bit
        header[5] = 1; // little-endian
        header[6] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(header[16..], 3); // shared object
        BinaryPrimitives.WriteUInt16LittleEndian(header[18..], 0x3E); // x86-64
        BinaryPrimitives.WriteUInt32LittleEndian(header[20..], 1);
        BinaryPrimitives.WriteUInt64LittleEndian(header[32..], 64); // program headers
        BinaryPrimitives.WriteUInt16LittleEndian(header[52..], 64);
        BinaryPrimitives.WriteUInt16LittleEndian(header[54..], 56);
        BinaryPrimitives.WriteUInt16LittleEndian(header[56..], 2);

        ProgramHeader(image.AsSpan(64, 56), type: 1, flags: 5, address: 0, size: ImageSize); // PT_LOAD
        ProgramHeader(image.AsSpan(120, 56), type: 0x6474E550, flags: 4, address: EhFrameHeader, size: 12); // PT_GNU_EH_FRAME

        // Version 1; .eh_frame's address pc-relative sdata4; the count udata4; the table datarel sdata4; no entries.
        image.AsSpan(EhFrameHeader).Write([0x01, 0x1B, 0x03, 0x3B, 0, 0, 0, 0, 0, 0, 0, 0]);

        Span<byte> code = image.AsSpan(Code);
        code.Write([0xFF, 0x25, 0xE2, 0x80, 0x02, 0x00, 0x68, 0x0F, 0x00, 0x00, 0x00, 0xE9, 0xF0, 0xFE, 0xFF, 0xFF]);
        code[0x10..].Write([0xF3, 0x0F, 0x1E, 0xFA, 0xF2, 0xFF, 0x25, 0x8D, 0x2F, 0x00, 0x00, 0x0F, 0x1F, 0x44, 0x00, 0x00]);
        code[0x20..].Write([0xF3, 0x0F, 0x1E, 0xFA, 0xFF, 0x25, 0x8D, 0x2F, 0x00, 0x00, 0x66, 0x0F, 0x1F, 0x44, 0x00, 0x00]);
        code[0x30..].Write([0xFF, 0x35, 0xCA, 0x2F, 0x00, 0x00, 0xFF, 0x25, 0xCC, 0x2F, 0x00, 0x00, 0x0F, 0x1F, 0x40, 0x00]);
        code[0x40..].Write([0x55, 0x48, 0x89, 0xE5, 0x5D, 0xC3]);
        return image;
    }

    private static void ProgramHeader(Span<byte> entry, uint type, uint flags, ulong address, ulong size)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(entry, type);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], flags);
        BinaryPrimitives.WriteUInt64LittleEndian(entry[8..], address); // file offset
        BinaryPrimitives.WriteUInt64LittleEndian(entry[16..], address);
        BinaryPrimitives.WriteUInt64LittleEndian(entry[24..], address);
        BinaryPrimitives.WriteUInt64LittleEndian(entry[32..], size);
        BinaryPrimitives.WriteUInt64LittleEndian(entry[40..], size);
        BinaryPrimitives.WriteUInt64LittleEndian(entry[48..], 0x1000);
    }

    /// <summary>Memory that holds only the given ranges.</summary>
    private sealed class Memory(Dictionary<ulong, byte[]> ranges) : IDataReader
    {
        public string DisplayName => "test";

        public bool IsThreadSafe => true;

        public OSPlatform TargetPlatform => OSPlatform.Linux;

        public Architecture Architecture => Architecture.X64;

        public int ProcessId => 1;

        public int PointerSize => 8;

        public IEnumerable<ModuleInfo> EnumerateModules() => [];

        public bool GetThreadContext(uint threadID, uint contextFlags, Span<byte> context) => false;

        public void FlushCachedData()
        {
        }

        public int Read(ulong address, Span<byte> buffer)
        {
            foreach ((ulong start, byte[] bytes) in ranges)
            {
                if (address >= start && address < start + (ulong)bytes.Length)
                {
                    int count = (int)Math.Min((ulong)buffer.Length, start + (ulong)bytes.Length - address);
                    bytes.AsSpan((int)(address - start), count).CopyTo(buffer);
                    return count;
                }
            }

            return 0;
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

file static class SpanWriting
{
    public static void Write(this Span<byte> destination, ReadOnlySpan<byte> bytes) => bytes.CopyTo(destination);
}
