// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Dumps;

/// <summary>
/// GC information headers written as the runtime's <c>GcInfoEncoder</c> writes them, field by field, and read back: the
/// safe points and interruptible ranges, past every optional field of a fat header, in each format and architecture.
/// </summary>
public sealed class GcInfoHeaderTests
{
    private const ulong Address = 0x7f3a80a91c40;

    // Fat header flags (GcInfoHeaderFlags).
    private const uint SecurityObject = 0x2;
    private const uint GSCookie = 0x4;
    private const uint PspSym = 0x8;
    private const uint GenericsFromThis = 0x30;
    private const uint StackBase = 0x40;
    private const uint EditAndContinue = 0x100;
    private const uint ReversePInvoke = 0x200;

    [Fact]
    public void A_slim_header_holds_the_code_length_and_the_safe_points()
    {
        var bits = new Bits().Write(0, 1).Write(0, 1).Unsigned(0x2d, 8).Unsigned(2, 2).Write(0x1e, 6).Write(0x2a, 6).NoSlots();

        GcInfoReading reading = Read(bits, Architecture.X64, version: 4);

        Assert.False(reading.Missing);
        GcInfoHeader header = reading.Header!;
        Assert.Equal(0x2du, header.CodeLength);
        Assert.Equal(new uint[] { 0x1e, 0x2a }, header.SafePoints);
        Assert.Empty(header.InterruptibleRanges);
        // Version 4 records a safe point at the return address, where the code goes on: a thread can run there.
        Assert.True(header.RunningCodeStopsAtSafePoints);
        Assert.Equal([true, false, false, true], new uint[] { 0x1e, 0x1f, 0x29, 0x2a }.Select(header.ReportsRunningCodeAt));
        Assert.False(header.IsInterruptibleAt(0x1e));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Versions_before_4_record_a_safe_point_inside_the_call_and_only_2_and_3_hold_the_return_kind(int version)
    {
        // The two bits of the return kind follow the stack base bit; each safe point is the byte before the return address.
        var bits = new Bits().Write(0, 1).Write(1, 1);
        if (version == 3)
        {
            bits.Write(0b11, 2);
        }

        bits.Unsigned(0x2d, 8).Unsigned(2, 2).Write(0x1d, 6).Write(0x29, 6).NoSlots();

        GcInfoHeader header = Read(bits, Architecture.X64, version).Header!;

        Assert.Equal(new uint[] { 0x1e, 0x2a }, header.SafePoints);
        Assert.False(header.RunningCodeStopsAtSafePoints);
        Assert.False(header.ReportsRunningCodeAt(0x1e));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void A_fat_header_is_read_past_each_optional_field_and_the_slot_table_past_each_slot(int version)
    {
        bool before4 = version < 4;
        uint flags = GSCookie | GenericsFromThis | StackBase | EditAndContinue
            | (version > 1 ? ReversePInvoke : 0)
            | (before4 ? PspSym | SecurityObject : 0);
        // Version 1 has 9 bits of flags and no return kind; versions 2 and 3 have 4 bits of it.
        var bits = new Bits().Write(1, 1).Write(flags, version == 1 ? 9 : 10);
        if (version is 2 or 3)
        {
            bits.Write(0b1010, 4);
        }

        bits.Unsigned(0x1a3, 8) // code length
            .Unsigned(0x1d, 5).Unsigned(0x6, 3); // prolog and epilog sizes, for the GS cookie
        if (before4)
        {
            bits.Signed(0x28, 6); // security object slot
        }

        bits.Signed(-0x48, 6); // GS cookie slot
        if (before4)
        {
            bits.Signed(0x20, 6); // PSP symbol
        }

        bits.Signed(0x38, 6) // generics context slot
            .Unsigned(5, 3) // stack base register
            .Unsigned(0x70, 4); // Edit and Continue preserved area
        if (version > 1)
        {
            bits.Signed(-0x90, 6); // reverse P/Invoke frame
        }

        bits.Unsigned(4, 3) // outgoing argument area
            .Unsigned(3, 2) // safe points
            .Unsigned(2, 1) // interruptible ranges
            .Write(0x40, 9).Write(0x51, 9).Write(0x190, 9)
            .Unsigned(0x1e, 6).Unsigned(0x88 - 1, 6) // [0x1e, 0xa6)
            .Unsigned(0x0b, 6).Unsigned(0xe0 - 1, 6); // [0xb1, 0x191)
        int headerBits = bits.Count;
        bits.Slots();

        GcInfoReading reading = Read(bits, Architecture.X64, version);

        Assert.False(reading.Missing);
        GcInfoHeader header = reading.Header!;
        uint shift = before4 ? 1u : 0u;
        Assert.Equal(0x1a3u, header.CodeLength);
        Assert.Equal(new uint[] { 0x40 + shift, 0x51 + shift, 0x190 + shift }, header.SafePoints);
        Assert.Equal([(0x1eu, 0xa6u), (0xb1u, 0x191u)], header.InterruptibleRanges);
        // The end of a range is the byte after it, as in the gap of an epilog between two ranges.
        Assert.Equal([false, true, true, false, false, true], new uint[] { 0x1d, 0x1e, 0xa5, 0xa6, 0xb0, 0xb1 }.Select(header.ReportsRunningCodeAt));
        Assert.Equal([false, true, true, false, false, true], new uint[] { 0x1d, 0x1e, 0xa5, 0xa6, 0xb0, 0xb1 }.Select(header.IsInterruptibleAt));

        // Memory that ends inside the slot table still holds the header, yet the runtime reads the table for any frame.
        GcInfoReading cut = GcInfoHeader.Read(bits.Cut((headerBits + 7) / 8 + 1), Address, Architecture.X64, version);
        Assert.True(cut.Missing);
        Assert.Equal(header.SafePoints, cut.Header!.SafePoints);
    }

    [Fact]
    public void Arm64_counts_offsets_in_instructions_and_has_its_own_field_sizes()
    {
        var bits = new Bits().Write(1, 1).Write(StackBase | EditAndContinue, 10)
            .Unsigned(0x200 >> 2, 8) // code length, in instructions
            .Unsigned(1, 2) // stack base register: 2 bits on Arm64, 3 on x64
            .Unsigned(0x30, 4).Unsigned(0x10, 4) // Edit and Continue preserved area and fixed frame size
            .Unsigned(0, 3) // outgoing argument area
            .Unsigned(2, 3) // safe points: 3 bits on Arm64, 2 on x64
            .Unsigned(1, 1)
            .Write(0x14 >> 2, 7).Write(0x1f0 >> 2, 7)
            .Unsigned(0x20 >> 2, 6).Unsigned((0x80 >> 2) - 1, 6)
            .Slots(registerCountBits: 3); // registers: 3 bits on Arm64, 2 on x64

        GcInfoReading reading = Read(bits, Architecture.Arm64, version: 5);

        Assert.False(reading.Missing);
        GcInfoHeader header = reading.Header!;
        Assert.Equal(0x200u, header.CodeLength);
        Assert.Equal(new uint[] { 0x14, 0x1f0 }, header.SafePoints);
        Assert.Equal([(0x20u, 0xa0u)], header.InterruptibleRanges);
    }

    [Fact]
    public void Memory_that_ends_before_the_header_does_holds_none_of_it_and_is_missing()
    {
        var bits = new Bits().Write(0, 1).Write(0, 1).Unsigned(0x1a3, 8).Unsigned(9, 2);
        for (uint i = 1; i <= 9; i++)
        {
            bits.Write(i * 0x20, 9);
        }

        bits.NoSlots();

        // A Windows heap dump holds the first 8 bytes of the GC information of code compiled while the process ran.
        GcInfoReading reading = GcInfoHeader.Read(bits.Cut(8), Address, Architecture.X64, 4);

        Assert.Equal(new GcInfoReading(null, Missing: true), reading);
        Assert.Equal(new GcInfoReading(null, Missing: true), GcInfoHeader.Read((_, _) => 0, Address, Architecture.X64, 4));
        Assert.False(Read(bits, Architecture.X64, 4).Missing);
    }

    [Fact]
    public void Bytes_that_are_not_GC_information_read_as_none_and_not_missing()
    {
        // No code, safe points out of order, a range past the code, more safe points than code, and more slots than any
        // method has.
        GcInfoReading none = default;
        Assert.Equal(none, Read(new Bits().Write(0, 2).Unsigned(0, 8).Unsigned(0, 2).NoSlots(), Architecture.X64, 4));
        Assert.Equal(none, Read(new Bits().Write(0, 2).Unsigned(0x2d, 8).Unsigned(2, 2).Write(0x2a, 6).Write(0x1e, 6).NoSlots(), Architecture.X64, 4));
        Assert.Equal(none, Read(new Bits().Write(1, 1).Write(0, 10).Unsigned(0x20, 8).Unsigned(0, 3).Unsigned(0, 2).Unsigned(1, 1).Unsigned(0x10, 6).Unsigned(0x20, 6).NoSlots(), Architecture.X64, 4));
        Assert.Equal(none, Read(new Bits().Write(0, 2).Unsigned(2, 8).Unsigned(3, 2).NoSlots(), Architecture.X64, 4));
        Assert.Equal(none, Read(new Bits().Write(0, 2).Unsigned(0x2d, 8).Unsigned(0, 2).Write(1, 1).Unsigned(1u << 21, 2).Write(0, 1), Architecture.X64, 4));
        Assert.Equal(none, GcInfoHeader.Read((_, buffer) => { buffer.Fill(0xff); return buffer.Length; }, Address, Architecture.X64, 4));
    }

    [Fact]
    public void Only_x64_and_Arm64_code_of_a_known_version_is_read()
    {
        var bits = new Bits().Write(0, 2).Unsigned(0x2d, 8).Unsigned(0, 2).NoSlots();

        Assert.NotNull(Read(bits, Architecture.X64, 4).Header);
        Assert.Equal(default, Read(bits, Architecture.X86, 4));
        Assert.Equal(default, Read(bits, Architecture.Arm, 4));
        Assert.Equal(default, Read(bits, Architecture.X64, 6));
        Assert.Equal(default, GcInfoHeader.Read(bits.Reader, 0, Architecture.X64, 4));
    }

    [Theory]
    [InlineData(RuntimeKind.Framework, "4.8.9290.0", null)]
    [InlineData(RuntimeKind.Core, "1.1.13", 1)]
    [InlineData(RuntimeKind.Core, "8.0.22", 3)]
    [InlineData(RuntimeKind.Core, "9.0.11", 3)]
    [InlineData(RuntimeKind.Core, "10.0.1", 4)]
    [InlineData(RuntimeKind.Core, "11.0.0-rc.2.25502.107", 5)]
    [InlineData(RuntimeKind.Core, "0.0.0", null)]
    [InlineData(RuntimeKind.Core, null, null)]
    public void The_runtime_version_sets_the_format_version(RuntimeKind kind, string? version, int? expected)
    {
        Assert.Equal(expected, GcInfoHeader.VersionOf(kind, version));
    }

    private static GcInfoReading Read(Bits bits, Architecture architecture, int version) =>
        GcInfoHeader.Read(bits.Reader, Address, architecture, version);

    /// <summary>A bit stream as the runtime's <c>BitStreamWriter</c> writes it, with its variable length numbers.</summary>
    private sealed class Bits
    {
        private readonly List<bool> _bits = [];

        public int Count => _bits.Count;

        public ReadMemory Reader => Cut(int.MaxValue);

        // Memory that holds only the first bytes of the stream, as a dump can.
        public ReadMemory Cut(int length) => (address, buffer) =>
        {
            Assert.Equal(Address, address);
            byte[] bytes = new byte[(_bits.Count + 7) / 8];
            for (int i = 0; i < _bits.Count; i++)
            {
                bytes[i / 8] |= (byte)(_bits[i] ? 1 << (i % 8) : 0);
            }

            int count = Math.Min(Math.Min(bytes.Length, length), buffer.Length);
            bytes.AsSpan(0, count).CopyTo(buffer);
            return count;
        };

        // A slot table with no registers and no stack slots.
        public Bits NoSlots() => Write(0, 2);

        // A slot table of two registers, two tracked stack slots and one untracked, each written in full or as a step
        // from the one before as the flags of that one say.
        public Bits Slots(int registerCountBits = 2) =>
            Write(1, 1).Unsigned(2, registerCountBits)
                .Write(1, 1).Unsigned(2, 2).Unsigned(1, 1)
                .Unsigned(3, 3).Write(0, 2) // rbx, no flags
                .Unsigned(2 - 1, 2) // so the next is a step: rsi
                .Write(1, 2).Signed(0x10 >> 3, 6).Write(1, 2) // [sp+0x10], interior
                .Write(1, 2).Signed(0x18 >> 3, 6).Write(0, 2) // so the next is in full: [sp+0x18]
                .Write(2, 2).Signed(-0x20 >> 3, 6).Write(2, 2); // [fp-0x20], pinned

        public Bits Write(ulong value, int count)
        {
            for (int i = 0; i < count; i++)
            {
                _bits.Add(((value >> i) & 1) != 0);
            }

            return this;
        }

        // EncodeVarLengthUnsigned: chunks of the base, low first, each with a bit that says another follows.
        public Bits Unsigned(ulong value, int chunkBits)
        {
            ulong mask = (1ul << chunkBits) - 1;
            while (value > mask)
            {
                Write((value & mask) | (1ul << chunkBits), chunkBits + 1);
                value >>= chunkBits;
            }

            return Write(value, chunkBits + 1);
        }

        // EncodeVarLengthSigned: as many chunks as the value and its sign need.
        public Bits Signed(long value, int chunkBits)
        {
            ulong mask = (1ul << chunkBits) - 1;
            while (true)
            {
                ulong chunk = (ulong)value & mask;
                value >>= chunkBits;
                bool last = value == 0 && (chunk >> (chunkBits - 1)) == 0 || value == -1 && (chunk >> (chunkBits - 1)) == 1;
                Write(chunk | (last ? 0 : 1ul << chunkBits), chunkBits + 1);
                if (last)
                {
                    return this;
                }
            }
        }
    }
}
