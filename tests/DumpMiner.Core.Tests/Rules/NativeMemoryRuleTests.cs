// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Memory;
using DumpMiner.Rules;

namespace DumpMiner.Tests.Rules;

public sealed class NativeMemoryRuleTests
{
    private const ulong MiB = 1024 * 1024;

    [Theory]
    [InlineData(128 * MiB, 200 * MiB, true)]
    [InlineData((128 * MiB) - 1, 200 * MiB, false)]
    [InlineData(255 * MiB, 1024 * MiB, false)]
    [InlineData(256 * MiB, 1024 * MiB, true)]
    [InlineData(260 * MiB, 312 * MiB, true)]
    [InlineData(5 * MiB, 64 * MiB, false)]
    public void A_finding_needs_128_MiB_and_a_quarter_of_the_private_memory(ulong native, ulong privateBytes, bool qualifies) =>
        Assert.Equal(qualifies, NativeMemoryRule.Qualifies(native, privateBytes));

    // Committed native memory and private memory, in MiB, of Windows processes with no native leak, as DM0200.md lists them.
    [Theory]
    [InlineData(73.6, 94.3)] // IIS Express hosting classic ASP.NET
    [InlineData(42.2, 89.5)] // IIS Express hosting ASP.NET Core in process
    [InlineData(15.9, 66.6)] // A Kestrel web app
    [InlineData(15.1, 15.1)] // The most of the console apps, even if it were all of the private memory
    public void A_healthy_host_s_native_memory_makes_no_finding(double nativeMiB, double privateMiB) =>
        Assert.False(NativeMemoryRule.Qualifies((ulong)(nativeMiB * MiB), (ulong)(privateMiB * MiB)));

    [Fact]
    public void The_corpus_leak_makes_a_finding_of_high_severity()
    {
        // native-memory-leak: 64 buffers of 4 MiB, 258 MiB in all with the process's own, 81% of its private memory.
        const ulong Native = 258 * MiB;
        const ulong Private = 318 * MiB;

        Assert.True(NativeMemoryRule.Qualifies(Native, Private));
        Assert.Equal(Severity.High, HeapFindings.SeverityOf((long)Native, (long)Private));
    }

    [Theory]
    [InlineData(300, 0, 1000, true)]
    [InlineData(120, 10, 200, null)]
    [InlineData(60, 10, 100, false)]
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

    // The blocks of the two tests above: on Windows 110 MiB of 400; elsewhere 39 MiB of 329, 11.9%, which stays 11%.
    [Theory]
    [InlineData(MemoryMapKind.MinidumpMemoryInfo, 110, 400, 27)]
    [InlineData(MemoryMapKind.ElfCore, 39, 329, 11)]
    [InlineData(MemoryMapKind.MachOCore, 39, 329, 11)]
    public void The_memory_report_gives_the_share_of_the_private_memory_as_the_finding_does(MemoryMapKind source, int nativeMiB, int privateMiB, int percent)
    {
        NativeBlock[] blocks = [new(new(0x10000, 0x10000 + (100 * MiB)), 30 * MiB, 20 * MiB), new(new(0x9000_0000, 0x9000_0000 + (10 * MiB)), 9 * MiB, 0)];

        NativeShare share = NativeMemoryRule.ShareOf(blocks, 400 * MiB, source);

        Assert.Equal(((ulong)nativeMiB * MiB, (ulong)privateMiB * MiB, percent), (share.NativeBytes, share.PrivateBytes, share.Percent));
    }
}
