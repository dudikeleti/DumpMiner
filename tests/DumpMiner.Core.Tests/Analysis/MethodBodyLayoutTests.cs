// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

/// <summary>Method bodies laid out as ECMA-335 II.25.4 says, read back as stored.</summary>
public sealed class MethodBodyLayoutTests
{
    [Fact]
    public void A_tiny_header_is_its_one_byte()
    {
        // Format 0x2 and a code size of 3 in the upper six bits: ldarg.0, ldc.i4.1, ret.
        MethodBodyLayout layout = Assert.IsType<MethodBodyLayout>(MethodBodyLayout.Read([0x0E, 0x02, 0x17, 0x2A]), exactMatch: false);

        Assert.Equal(new MethodBodyHeader(MethodBodyFormat.Tiny, "0e", null), layout.Header);
        Assert.Empty(layout.Clauses);
    }

    [Fact]
    public void A_fat_header_and_its_small_clauses_are_read_after_the_code_at_four_byte_alignment()
    {
        byte[] body =
        [
            // Flags 0x1b (fat, more sections, init locals) and a header of 3 dwords; max stack 2; code size 5; locals 0x11000007.
            0x1B, 0x30, 0x02, 0x00, 0x05, 0x00, 0x00, 0x00, 0x07, 0x00, 0x00, 0x11,
            0x00, 0x00, 0xDE, 0x00, 0x2A,
            0x00, 0x00, 0x00,
            // A small exception table of two clauses: 4 bytes of header, then 12 bytes each.
            0x01, 0x1C, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00, 0x02, 0x02, 0x00, 0x01, 0x15, 0x00, 0x00, 0x01,
            0x02, 0x00, 0x01, 0x00, 0x03, 0x04, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00,
        ];

        MethodBodyLayout layout = Assert.IsType<MethodBodyLayout>(MethodBodyLayout.Read(body), exactMatch: false);

        Assert.Equal(new MethodBodyHeader(MethodBodyFormat.Fat, "1b3002000500000007000011", 0x1B), layout.Header);
        Assert.Equal(
            [
                new StoredClause(0, 0x01000015, Fat: false, "000000000202000115000001"),
                new StoredClause(2, 0, Fat: false, "020001000304000100000000"),
            ],
            layout.Clauses);
    }

    [Fact]
    public void A_fat_clause_is_read_as_six_dwords()
    {
        byte[] body =
        [
            0x0B, 0x30, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x2A,
            0x00, 0x00, 0x00,
            // A fat exception table (0x41) of 28 bytes: one filter clause whose filter starts at 0x10.
            0x41, 0x1C, 0x00, 0x00,
            0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x20, 0x00, 0x00, 0x00, 0x08, 0x00, 0x00, 0x00, 0x10, 0x00, 0x00, 0x00,
        ];

        MethodBodyLayout layout = Assert.IsType<MethodBodyLayout>(MethodBodyLayout.Read(body), exactMatch: false);

        StoredClause clause = Assert.Single(layout.Clauses);
        Assert.Equal((1, 0x10u, true, 48), (clause.Flags, clause.ClassTokenOrFilterOffset, clause.Fat, clause.Bytes.Length));
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0x03, 0x30, 0x01 })]
    [InlineData(new byte[] { 0x0B, 0x30, 0x01, 0x00, 0x40, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x2A })]
    public void Bytes_that_are_no_whole_body_read_as_none(byte[] body)
    {
        Assert.Null(MethodBodyLayout.Read(body));
    }
}
