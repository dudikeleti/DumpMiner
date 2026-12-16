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
    private const uint GSCookie = 0x4;
    private const uint PspSym = 0x8;
    private const uint GenericsFromThis = 0x30;
    private const uint StackBase = 0x40;
    private const uint EditAndContinue = 0x100;
    private const uint ReversePInvoke = 0x200;

    [Fact]
    public void A_slim_header_holds_the_code_length_and_the_safe_points()
    {
        var bits = new Bits().Write(0, 1).Write(0, 1).Unsigned(0x2d, 8).Unsigned(2, 2).Write(0x1e, 6).Write(0x2a, 6);

        GcInfoHeader header = Read(bits, Architecture.X64, returnKind: false)!;

        Assert.Equal(0x2du, header.CodeLength);
        Assert.Equal(new uint[] { 0x1e, 0x2a }, header.SafePoints);
        Assert.Empty(header.InterruptibleRanges);
        // Version 4 records a safe point at the return address, where the code goes on: a thread can run there.
        Assert.True(header.RunningCodeStopsAtSafePoints);
        Assert.Equal([true, false, false, true], new uint[] { 0x1e, 0x1f, 0x29, 0x2a }.Select(header.ReportsRunningCodeAt));
    }

    [Fact]
    public void Versions_2_and_3_hold_the_return_kind_and_record_a_safe_point_inside_the_call()
    {
        // The two bits of the return kind follow the stack base bit; each safe point is the byte before the return address.
        var bits = new Bits().Write(0, 1).Write(1, 1).Write(0b11, 2).Unsigned(0x2d, 8).Unsigned(2, 2).Write(0x1d, 6).Write(0x29, 6);

        GcInfoHeader header = Read(bits, Architecture.X64, returnKind: true)!;

        Assert.Equal(new uint[] { 0x1e, 0x2a }, header.SafePoints);
        Assert.False(header.RunningCodeStopsAtSafePoints);
        Assert.False(header.ReportsRunningCodeAt(0x1e));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_fat_header_is_read_past_each_optional_field_to_its_safe_points_and_interruptible_ranges(bool returnKind)
    {
        uint flags = GSCookie | GenericsFromThis | StackBase | EditAndContinue | ReversePInvoke | (returnKind ? PspSym : 0);
        var bits = new Bits().Write(1, 1).Write(flags, 10);
        if (returnKind)
        {
            bits.Write(0b1010, 4);
        }

        bits.Unsigned(0x1a3, 8) // code length
            .Unsigned(0x1d, 5).Unsigned(0x6, 3) // prolog and epilog sizes, for the GS cookie
            .Signed(-0x48, 6); // GS cookie slot
        if (returnKind)
        {
            bits.Signed(0x20, 6); // PSP symbol
        }

        bits.Signed(0x38, 6) // generics context slot
            .Unsigned(5, 3) // stack base register
            .Unsigned(0x70, 4) // Edit and Continue preserved area
            .Signed(-0x90, 6) // reverse P/Invoke frame
            .Unsigned(4, 3) // outgoing argument area
            .Unsigned(3, 2) // safe points
            .Unsigned(2, 1) // interruptible ranges
            .Write(0x40, 9).Write(0x51, 9).Write(0x190, 9)
            .Unsigned(0x1e, 6).Unsigned(0x88 - 1, 6) // [0x1e, 0xa6)
            .Unsigned(0x0b, 6).Unsigned(0xe0 - 1, 6); // [0xb1, 0x191)

        GcInfoHeader header = Read(bits, Architecture.X64, returnKind)!;

        uint shift = returnKind ? 1u : 0u;
        Assert.Equal(0x1a3u, header.CodeLength);
        Assert.Equal(new uint[] { 0x40 + shift, 0x51 + shift, 0x190 + shift }, header.SafePoints);
        Assert.Equal([(0x1eu, 0xa6u), (0xb1u, 0x191u)], header.InterruptibleRanges);
        // The end of a range is the byte after it, as in the gap of an epilog between two ranges.
        Assert.Equal([false, true, true, false, false, true], new uint[] { 0x1d, 0x1e, 0xa5, 0xa6, 0xb0, 0xb1 }.Select(header.ReportsRunningCodeAt));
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
            .Unsigned(0x20 >> 2, 6).Unsigned((0x80 >> 2) - 1, 6);

        GcInfoHeader header = Read(bits, Architecture.Arm64, returnKind: false)!;

        Assert.Equal(0x200u, header.CodeLength);
        Assert.Equal(new uint[] { 0x14, 0x1f0 }, header.SafePoints);
        Assert.Equal([(0x20u, 0xa0u)], header.InterruptibleRanges);
    }

    [Fact]
    public void Bytes_that_are_not_GC_information_read_as_none()
    {
        // No code, safe points out of order, a range past the code, more safe points than code, and the end of what the
        // dump holds before the header ends.
        Assert.Null(Read(new Bits().Write(0, 2).Unsigned(0, 8).Unsigned(0, 2), Architecture.X64, false));
        Assert.Null(Read(new Bits().Write(0, 2).Unsigned(0x2d, 8).Unsigned(2, 2).Write(0x2a, 6).Write(0x1e, 6), Architecture.X64, false));
        Assert.Null(Read(new Bits().Write(1, 1).Write(0, 10).Unsigned(0x20, 8).Unsigned(0, 3).Unsigned(0, 2).Unsigned(1, 1).Unsigned(0x10, 6).Unsigned(0x20, 6), Architecture.X64, false));
        Assert.Null(Read(new Bits().Write(0, 2).Unsigned(2, 8).Unsigned(3, 2), Architecture.X64, false));
        Assert.Null(GcInfoHeader.Read((_, buffer) => { buffer[..2].Fill(0xff); return 2; }, Address, Architecture.X64, false));
        Assert.Null(GcInfoHeader.Read((_, _) => 0, Address, Architecture.X64, false));
    }

    [Fact]
    public void Only_x64_and_Arm64_code_is_read()
    {
        var bits = new Bits().Write(0, 2).Unsigned(0x2d, 8).Unsigned(0, 2);

        Assert.NotNull(Read(bits, Architecture.X64, false));
        Assert.Null(Read(bits, Architecture.X86, false));
        Assert.Null(Read(bits, Architecture.Arm, false));
        Assert.Null(GcInfoHeader.Read(bits.Reader, 0, Architecture.X64, false));
    }

    [Theory]
    [InlineData(RuntimeKind.Framework, "4.8.9290.0", true)]
    [InlineData(RuntimeKind.Core, "8.0.22", true)]
    [InlineData(RuntimeKind.Core, "9.0.11", true)]
    [InlineData(RuntimeKind.Core, "10.0.1", false)]
    [InlineData(RuntimeKind.Core, "11.0.0-rc.2.25502.107", false)]
    [InlineData(RuntimeKind.Core, "0.0.0", null)]
    [InlineData(RuntimeKind.Core, null, null)]
    public void Runtimes_before_NET_10_write_the_return_kind(RuntimeKind kind, string? version, bool? expected)
    {
        Assert.Equal(expected, GcInfoHeader.HoldsReturnKind(kind, version));
    }

    private static GcInfoHeader? Read(Bits bits, Architecture architecture, bool returnKind) =>
        GcInfoHeader.Read(bits.Reader, Address, architecture, returnKind);

    /// <summary>A bit stream as the runtime's <c>BitStreamWriter</c> writes it, with its variable length numbers.</summary>
    private sealed class Bits
    {
        private readonly List<bool> _bits = [];

        public ReadMemory Reader => (address, buffer) =>
        {
            Assert.Equal(Address, address);
            byte[] bytes = new byte[(_bits.Count + 7) / 8];
            for (int i = 0; i < _bits.Count; i++)
            {
                bytes[i / 8] |= (byte)(_bits[i] ? 1 << (i % 8) : 0);
            }

            int count = Math.Min(bytes.Length, buffer.Length);
            bytes.AsSpan(0, count).CopyTo(buffer);
            return count;
        };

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
