// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class ObjectHeaderTests
{
    // Header words seen in .NET 10 and 11 dumps and a probe program: a hash code, a sync block index, a thin lock taken
    // three times by managed thread 5, SuppressFinalize on an otherwise empty header, and nothing.
    [Theory]
    [InlineData(0x0d1c7a8cu, HeaderContent.HashCode, 0x011c7a8cu)]
    [InlineData(0x08000002u, HeaderContent.SyncBlock, 2u)]
    [InlineData(0x00020005u, HeaderContent.ThinLock, 0u)]
    [InlineData(0x40000000u, HeaderContent.Empty, 0u)]
    [InlineData(0x00000000u, HeaderContent.Empty, 0u)]
    public void Header_words_decode_as_the_runtime_lays_them_out(uint value, HeaderContent content, uint payload) =>
        Assert.Equal((content, payload), ObjectHeaders.Decode(value));

    [Theory]
    [InlineData(0x00000005u, 5, 1)]
    [InlineData(0x00020005u, 5, 3)]
    [InlineData(0x003FFFFFu, 0xFFFF, 64)]
    public void A_thin_lock_holds_the_managed_thread_ID_and_the_extra_acquisitions(uint value, int threadId, int acquisitions) =>
        Assert.Equal((threadId, acquisitions), ObjectHeaders.ThinLockOf(value));
}
