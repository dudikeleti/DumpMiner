// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Memory;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>Where a module's image lies in the process.</summary>
internal static class ModuleImage
{
    /// <summary>
    /// The size of <paramref name="module"/>'s image from its base: ClrMD's, except for a Mach-O image. ClrMD reads the
    /// size of a macOS core's image as that of its header and load commands alone, a few KiB, so no address of its code
    /// falls in it; the image's <c>__TEXT</c> segment starts at the header and holds its code, so its size is the
    /// image's. 0 when neither is known.
    /// </summary>
    public static ulong Size(ModuleInfo module, IDataReader memory)
    {
        ulong listed = (ulong)Math.Max(module.ImageSize, 0);
        if (module.Kind != ModuleKind.MachO || module.ImageBase == 0)
        {
            return listed;
        }

        ulong text = MemoryComposition.LoadedSegments(memory.Read, module.ImageBase) is { } image
            ? image.Segments.Find(s => s.Start == module.ImageBase).Length
            : 0;
        return Math.Max(listed, text);
    }
}
