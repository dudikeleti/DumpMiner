// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using DumpMiner.Dumps;
using DumpMiner.Tests.TestSupport;

namespace DumpMiner.Tests.Dumps;

public sealed class FieldRecordLayoutTests
{
    private const ulong Record = 0x1000;
    private const uint Static = 1 << 24, ThreadStatic = 1 << 25, Reference = 0x12u << 27;

    // What the low bits of a row's number hold above the row itself, when it shares the number with a hash of the name.
    private const uint Hash = 0x55u << 17;

    [Theory]
    [InlineData(27, 0, 0x01f123u, 0x01f123)]
    [InlineData(27, 30, 0x123u | Hash, 0x123)]
    [InlineData(27, 30, 0x01f123u | (1u << 30), 0x01f123)]
    [InlineData(28, 31, 0x123u | Hash, 0x123)]
    [InlineData(28, 31, 0x01f123u | (1u << 31), 0x01f123)]
    public void A_record_says_the_row_the_place_and_the_kind_of_a_field(int accessShift, int wholeRowBit, uint number, int row)
    {
        var layout = new FieldRecordLayout(wholeRowBit == 0 ? 0 : 1u << wholeRowBit, accessShift);
        foreach (FieldAttributes access in new[] { FieldAttributes.Public, FieldAttributes.Private, FieldAttributes.Assembly })
        {
            RangeMemory memory = Memory(number | ThreadStatic | Static | ((uint)access << accessShift), Reference | 0x18);

            DacProcess.FieldDescData field = Assert.NotNull(layout.Describe(memory, Record));

            Assert.Equal(((uint)(0x04000000 | row), 0x18u, 0x12, 1, 1, Record + 16), (field.Field, field.Offset, field.Type, field.IsStatic, field.IsThreadStatic, field.NextField));
            Assert.Equal(access == FieldAttributes.Public, layout.ArePublic(memory, Record, 1));
        }
    }

    [Fact]
    public void A_place_that_the_runtime_keeps_elsewhere_is_none() =>
        Assert.Equal(uint.MaxValue, FieldRecordLayout.Whole.Describe(Memory(0x123, Reference | 0x7fffffe), Record)?.Offset);

    [Fact]
    public void Memory_that_is_no_record_or_is_not_there_says_nothing()
    {
        Assert.Null(FieldRecordLayout.Whole.Describe(Memory(0, 0), Record));
        Assert.Null(FieldRecordLayout.Whole.Describe(Memory(0x123, Reference), Record + 0x1000));
        Assert.False(FieldRecordLayout.Whole.ArePublic(Memory((uint)FieldAttributes.Public << 27, Reference), Record, 2));
    }

    private static RangeMemory Memory(uint first, uint second) => new(new() { [Record] = [.. new byte[8], .. BitConverter.GetBytes(first), .. BitConverter.GetBytes(second)] });
}
