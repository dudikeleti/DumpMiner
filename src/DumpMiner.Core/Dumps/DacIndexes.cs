// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Symbols;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>Turns the debugging libraries ClrMD lists for a runtime into symbol server keys for its DAC.</summary>
/// <remarks>The key rules for every runtime and platform stay in ClrMD; this only maps them to <see cref="SymbolKey"/>.</remarks>
internal static class DacIndexes
{
    /// <summary>Returns the keys of the DACs among <paramref name="libraries"/> that run on the host, in ClrMD's order.</summary>
    /// <param name="libraries">The runtime's <see cref="ClrInfo.DebuggingLibraries"/>.</param>
    /// <param name="dumpOS">Operating system the dump was taken on; it decides the key format of build-ID keys.</param>
    /// <param name="hostOS">Operating system the DAC must run on.</param>
    /// <param name="hostArchitecture">Architecture the DAC must be built for.</param>
    public static List<DacIndex> From(IEnumerable<DebugLibraryInfo> libraries, DumpOS dumpOS, DumpOS hostOS, Architecture hostArchitecture)
    {
        OSPlatform hostPlatform = hostOS.Platform;
        var indexes = new List<DacIndex>();
        foreach (DebugLibraryInfo library in libraries)
        {
            if (library.Kind != DebugLibraryKind.Dac || library.Platform != hostPlatform || library.TargetArchitecture != hostArchitecture
                || SymbolKey.TryNormalizeFileName(library.FileName) is null)
            {
                continue;
            }

            bool self = library.ArchivedUnder == SymbolProperties.Self;
            ReadOnlySpan<byte> buildId = library.IndexBuildId.AsSpan();
            if (!buildId.IsEmpty && SymbolKey.ForBuildId(dumpOS, library.FileName, buildId, ofRuntime: !self) is { } buildIdKey)
            {
                indexes.Add(new DacIndex(buildIdKey, self ? new ModuleIdentity(Convert.ToHexString(buildId), 0, 0) : null));
            }
            else if (library.IndexTimeStamp != 0 && library.IndexFileSize != 0)
            {
                var key = SymbolKey.ForPE(library.FileName, library.IndexTimeStamp, library.IndexFileSize);
                indexes.Add(new DacIndex(key, self ? new ModuleIdentity(null, library.IndexTimeStamp, library.IndexFileSize) : null));
            }
        }

        return indexes;
    }
}
