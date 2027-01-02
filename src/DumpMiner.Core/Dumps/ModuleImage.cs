// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.PortableExecutable;
using DumpMiner.Memory;
using DumpMiner.Modules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>Where a module's image lies in the process.</summary>
internal static class ModuleImage
{
    /// <summary>
    /// The size of <paramref name="module"/>'s image from its base: ClrMD's, except in two cases. 0 when neither is known.
    /// <list type="bullet">
    /// <item>ClrMD reads the size of a macOS core's image as that of its header and load commands alone, a few KiB, so no
    /// address of its code falls in it. The image's <c>__TEXT</c> segment starts at the header and holds its code, so its
    /// size is the image's.</item>
    /// <item>ClrMD gives an assembly the size that it has when it is laid out by its sections. On Linux, the runtime also
    /// maps an assembly as its file is, which can take half of that: what comes next in memory is not the module's.</item>
    /// </list>
    /// </summary>
    /// <param name="module">The module.</param>
    /// <param name="memory">The dump's memory.</param>
    /// <param name="map">The dump's own record of the process's memory, if it is read.</param>
    public static ulong Size(ModuleInfo module, IDataReader memory, DumpMemoryMap? map)
    {
        ulong listed = (ulong)Math.Max(module.ImageSize, 0);
        return (module.ImageBase, module.Kind) switch
        {
            (0, _) => listed,
            (_, ModuleKind.MachO) => Math.Max(listed, TextSize(module.ImageBase, memory)),
            (_, ModuleKind.PortableExecutable) => MappedFile(module.ImageBase, memory, map)?.Length ?? listed,
            _ => listed,
        };
    }

    /// <summary>
    /// Whether <paramref name="map"/> shows that the assembly <paramref name="module"/> is in memory as its file is, not
    /// laid out by its sections. False where the dump lacks the assembly's headers.
    /// </summary>
    public static bool IsMappedFile(ModuleInfo module, IDataReader memory, DumpMemoryMap? map) =>
        module.Kind == ModuleKind.PortableExecutable && MappedFile(module.ImageBase, memory, map) is not null;

    private static ulong TextSize(ulong imageBase, IDataReader memory) =>
        MemoryComposition.LoadedSegments(memory.Read, imageBase) is { } image ? image.Segments.Find(s => s.Start == imageBase).Length : 0;

    // The file mapping at imageBase when it holds a PE file as it is: from its headers to the end of its last section. A
    // mapping of an image laid out by its sections holds one part of the file.
    private static AddressRange? MappedFile(ulong imageBase, IDataReader memory, DumpMemoryMap? map)
    {
        if (map is not { Source: MemoryMapKind.ElfCore } || map.RegionAt(imageBase) is not { Backing: RegionBacking.Mapped, Range: var mapping } || mapping.Start != imageBase)
        {
            return null;
        }

        try
        {
            PEHeaders headers = PeImageRebuilder.ReadHeaders(memory.Read, imageBase, ImageLayout.Flat).Headers;
            return headers.SectionHeaders.All(s => (ulong)s.PointerToRawData + (ulong)s.SizeOfRawData <= mapping.Length) ? mapping : null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }
}
