// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Dumps;

public sealed class DacIndexesTests
{
    private static readonly ImmutableArray<byte> RuntimeBuildId = [0xC7, 0x5D];

    [Fact]
    public void Linux_dac_archived_under_the_runtime_becomes_a_coreclr_build_id_key_without_identity()
    {
        DebugLibraryInfo[] libraries = [new(DebugLibraryKind.Dac, "libmscordaccore.so", Architecture.X64, OSPlatform.Linux, SymbolProperties.Coreclr, RuntimeBuildId)];

        var index = Assert.Single(DacIndexes.From(libraries, DumpOS.Linux, DumpOS.Linux, Architecture.X64));

        Assert.Equal("libmscordaccore.so/elf-buildid-coreclr-c75d/libmscordaccore.so", index.Key.RelativePath);
        Assert.Null(index.Identity);
    }

    [Fact]
    public void Mac_dac_indexed_by_its_own_uuid_carries_that_identity()
    {
        DebugLibraryInfo[] libraries = [new(DebugLibraryKind.Dac, "libmscordaccore.dylib", Architecture.Arm64, OSPlatform.OSX, SymbolProperties.Self, [0xAB])];

        var index = Assert.Single(DacIndexes.From(libraries, DumpOS.MacOS, DumpOS.MacOS, Architecture.Arm64));

        Assert.Equal("libmscordaccore.dylib/mach-uuid-ab/libmscordaccore.dylib", index.Key.RelativePath);
        Assert.Equal(new ModuleIdentity("AB", 0, 0), index.Identity);
    }

    [Fact]
    public void Windows_dacs_become_pe_keys_and_only_self_indexed_ones_carry_an_identity()
    {
        DebugLibraryInfo[] libraries =
        [
            new(DebugLibraryKind.Dac, "mscordaccore.dll", Architecture.X64, SymbolProperties.Self, fileSize: 0x2000, timestamp: 0x11),
            new(DebugLibraryKind.Dac, "mscordaccore_amd64_amd64_10.0.1.00.dll", Architecture.X64, SymbolProperties.Coreclr, fileSize: 0x3000, timestamp: 0x22),
        ];

        var indexes = DacIndexes.From(libraries, DumpOS.Windows, DumpOS.Windows, Architecture.X64);

        Assert.Equal(["mscordaccore.dll/000000112000/mscordaccore.dll", "mscordaccore_amd64_amd64_10.0.1.00.dll/000000223000/mscordaccore_amd64_amd64_10.0.1.00.dll"], indexes.Select(i => i.Key.RelativePath));
        Assert.Equal(new ModuleIdentity(null, 0x11, 0x2000), indexes[0].Identity);
        Assert.Null(indexes[1].Identity);
    }

    [Fact]
    public void Libraries_that_are_not_a_dac_for_this_host_are_skipped()
    {
        DebugLibraryInfo[] libraries =
        [
            new(DebugLibraryKind.Dbi, "libmscordbi.so", Architecture.X64, OSPlatform.Linux, SymbolProperties.Coreclr, RuntimeBuildId),
            new(DebugLibraryKind.Dac, "libmscordaccore.so", Architecture.Arm64, OSPlatform.Linux, SymbolProperties.Coreclr, RuntimeBuildId),
            new(DebugLibraryKind.Dac, "mscordaccore.dll", Architecture.X64, OSPlatform.Windows, SymbolProperties.Coreclr, RuntimeBuildId),
            new(DebugLibraryKind.Dac, "dac|name.so", Architecture.X64, OSPlatform.Linux, SymbolProperties.Coreclr, RuntimeBuildId),
        ];

        Assert.Empty(DacIndexes.From(libraries, DumpOS.Linux, DumpOS.Linux, Architecture.X64));
    }

    [Fact]
    public void A_dac_listed_by_its_path_in_the_dump_is_keyed_by_its_file_name()
    {
        DebugLibraryInfo[] libraries = [new(DebugLibraryKind.Dac, "/usr/share/dotnet/shared/Microsoft.NETCore.App/10.0.1/libmscordaccore.so", Architecture.X64, OSPlatform.Linux, SymbolProperties.Coreclr, RuntimeBuildId)];

        var index = Assert.Single(DacIndexes.From(libraries, DumpOS.Linux, DumpOS.Linux, Architecture.X64));

        Assert.Equal("libmscordaccore.so/elf-buildid-coreclr-c75d/libmscordaccore.so", index.Key.RelativePath);
    }
}
