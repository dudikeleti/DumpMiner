// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Memory;
using DumpMiner.Rules;

namespace DumpMiner.Tests.Rules;

public sealed class NativeMemoryRuleTests
{
    private const ulong MiB = 1024 * 1024;

    [Theory]
    [InlineData(64 * MiB, 100 * MiB, true)]
    [InlineData((64 * MiB) - 1, 100 * MiB, false)]
    [InlineData(255 * MiB, 1024 * MiB, false)]
    [InlineData(256 * MiB, 1024 * MiB, true)]
    [InlineData(260 * MiB, 312 * MiB, true)]
    [InlineData(5 * MiB, 64 * MiB, false)]
    public void A_finding_needs_64_MiB_and_a_quarter_of_the_private_memory(ulong native, ulong privateBytes, bool qualifies) =>
        Assert.Equal(qualifies, NativeMemoryRule.Qualifies(native, privateBytes));

    [Theory]
    [InlineData(300, 0, 1000, true)]
    [InlineData(60, 10, 100, null)]
    [InlineData(20, 10, 1000, false)]
    [InlineData(260, 100, 1000, true)]
    [InlineData(100, 200, 1000, null)]
    public void Pages_the_dump_lacks_decide_only_when_the_answer_does_not_depend_on_them(int nativeMiB, int missingMiB, int privateMiB, bool? found) =>
        Assert.Equal(found, NativeMemoryRule.Decide((ulong)nativeMiB * MiB, (ulong)missingMiB * MiB, (ulong)privateMiB * MiB));

    [Fact]
    public void On_Windows_native_memory_is_committed_memory()
    {
        NativeBlock[] blocks = [new(new(0x10000, 0x10000 + (100 * MiB)), WrittenBytes: 1 * MiB, MissingBytes: 2 * MiB), new(new(0x9000_0000, 0x9000_0000 + (10 * MiB)), 0, 0)];

        var (native, missing, privateBytes, largest, largestBytes) = NativeMemoryRule.Measure(blocks, 400 * MiB, chargedWhenCommitted: true);

        Assert.Equal((110 * MiB, 0UL, 400 * MiB), (native, missing, privateBytes));
        Assert.Equal((0x10000UL, 100 * MiB), (largest.Start, largestBytes));
    }

    [Fact]
    public void Elsewhere_native_memory_is_written_pages_and_the_private_memory_leaves_out_the_rest()
    {
        // 100 MiB committed: 30 written, 20 the dump lacks, 50 unwritten. 10 MiB more: 9 written.
        NativeBlock[] blocks = [new(new(0x10000, 0x10000 + (100 * MiB)), 30 * MiB, 20 * MiB), new(new(0x9000_0000, 0x9000_0000 + (10 * MiB)), 9 * MiB, 0)];

        var (native, missing, privateBytes, largest, largestBytes) = NativeMemoryRule.Measure(blocks, 400 * MiB, chargedWhenCommitted: false);

        Assert.Equal((39 * MiB, 20 * MiB, (400 - 50 - 1 - 20) * MiB), (native, missing, privateBytes));
        Assert.Equal((0x10000UL, 30 * MiB), (largest.Start, largestBytes));
    }
}
