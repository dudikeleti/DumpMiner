// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;

namespace DumpMiner.Tests.Dumps;

public sealed class ModuleIdentityTests
{
    [Fact]
    public void Same_build_id_matches_ignoring_case()
    {
        var dump = new ModuleIdentity("8DC479724A302164", 0, 0);
        var file = new ModuleIdentity("8dc479724a302164", 0, 0);

        Assert.True(dump.Matches(file));
    }

    [Fact]
    public void Different_build_id_does_not_match()
    {
        Assert.False(new ModuleIdentity("AA", 0, 0).Matches(new ModuleIdentity("BB", 0, 0)));
    }

    [Fact]
    public void Same_pe_timestamp_and_size_match()
    {
        Assert.True(new ModuleIdentity(null, 0x5F00_0000, 0x4A_0000).Matches(new ModuleIdentity(null, 0x5F00_0000, 0x4A_0000)));
    }

    [Theory]
    [InlineData(0x5F00_0001, 0x4A_0000)]
    [InlineData(0x5F00_0000, 0x4A_1000)]
    public void Different_pe_timestamp_or_size_does_not_match(int timeStamp, int imageSize)
    {
        Assert.False(new ModuleIdentity(null, 0x5F00_0000, 0x4A_0000).Matches(new ModuleIdentity(null, timeStamp, imageSize)));
    }

    [Fact]
    public void Build_id_on_one_side_only_does_not_match()
    {
        Assert.False(new ModuleIdentity("AA", 1, 1).Matches(new ModuleIdentity(null, 1, 1)));
    }

    [Fact]
    public void Unknown_identity_never_matches_even_itself()
    {
        var unknown = new ModuleIdentity(null, 0, 0);

        Assert.False(unknown.IsKnown);
        Assert.False(unknown.Matches(unknown));
        Assert.False(unknown.Matches(null));
    }
}
