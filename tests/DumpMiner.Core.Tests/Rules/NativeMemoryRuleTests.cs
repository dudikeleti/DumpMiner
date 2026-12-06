// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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
}
