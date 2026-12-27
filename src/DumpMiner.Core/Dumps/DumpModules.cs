// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Immutable;
using DumpMiner.Memory;
using DumpMiner.Modules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>The modules loaded in a dumped process: ClrMD's list, completed where it leaves loaded code out.</summary>
internal static class DumpModules
{
    private const int ElfHeaderSize = 64;
    private const int ProgramHeaderSize = 56;
    private const ushort ElfExecutable = 2;
    private const ushort ElfShared = 3;
    private const uint ProgramLoad = 1;
    private const uint ProgramNote = 4;
    private const int MaxProgramHeaders = 4096;
    private const int MaxNotesSize = 64 * 1024;

    /// <summary>What the kernel's own shared object calls itself; no file has the name.</summary>
    private const string KernelImageName = "linux-vdso.so.1";

    /// <summary>
    /// Takes the modules that are a part of another one off those that <paramref name="reader"/> lists of a Linux core.
    /// createdump names the start of an assembly as the runtime does, and the rest of it as the kernel does: these differ
    /// where a folder on the way is a symbolic link. ClrMD (4.2) keeps modules apart by name, and then takes the rest for a
    /// module of its own. It starts with the file's headers, as the page of the first section does, and so seems to lie
    /// higher than the assembly does: what the dump lacks of it would come from the wrong place of the file.
    /// </summary>
    public static void LeaveOutParts(IDataReader reader, DumpMemoryMap? map)
    {
        if (map is not { Source: MemoryMapKind.ElfCore } || reader.EnumerateModules() is not List<ModuleInfo> modules)
        {
            return;
        }

        // The runtime reserves the addresses of an assembly that it lays out by its sections, so all that is there is of it.
        ulong end = 0;
        foreach (ModuleInfo module in modules.Where(static m => m.Kind == ModuleKind.PortableExecutable).OrderBy(static m => m.ImageBase).ToArray())
        {
            if (module.ImageBase < end)
            {
                modules.Remove(module);
            }
            else
            {
                end = ModuleImage.IsMappedFile(module, reader, map) ? 0 : module.ImageBase + (ulong)module.ImageSize;
            }
        }
    }

    /// <summary>
    /// <paramref name="target"/>'s modules and, in a Linux core, the ELF files its file table maps that ClrMD does not
    /// list: ClrMD leaves out the dynamic loader (<c>ld-linux-x86-64.so.2</c>, at the auxiliary vector's
    /// <c>AT_BASE</c>), whose code threads run in <c>dlopen</c> and in lazy symbol binding.
    /// </summary>
    public static IReadOnlyList<ModuleInfo> All(DataTarget target, DumpMemoryMap? map)
    {
        List<ModuleInfo> modules = [.. target.EnumerateModules()];
        if (map?.Source != MemoryMapKind.ElfCore)
        {
            return modules;
        }

        HashSet<ulong> bases = [.. modules.Select(static m => m.ImageBase)];
        HashSet<string> paths = new(modules.Select(static m => m.FileName), StringComparer.Ordinal);
        foreach (var file in MappedFiles(map))
        {
            if (!bases.Contains(file.Start) && !paths.Contains(file.Path) && !file.Path.StartsWith("/dev/", StringComparison.Ordinal)
                && ReadElf(target.DataReader, file.Start) is { } image)
            {
                modules.Add(new LoadedElfImage(file.Start, file.Path, (long)(file.End - file.Start), image.BuildId));
            }
        }

        return modules;
    }

    /// <summary>
    /// The modules of <see cref="All"/> and, in a Linux core, the shared object the kernel maps into every process,
    /// whose code reads the clock without entering the kernel. It is no file, so nothing is looked for by its build ID.
    /// </summary>
    public static IReadOnlyList<ModuleInfo> WithKernelImage(DataTarget target, DumpMemoryMap? map) =>
        map?.KernelImage is { } start && ReadElf(target.DataReader, start) is { Size: > 0 and var size }
            ? [.. All(target, map), new LoadedElfImage(start, KernelImageName, (long)size, [])]
            : All(target, map);

    /// <summary>
    /// The images whose files stand in for the memory a dump lacks, by address: the modules the dump lists, and the
    /// assemblies <paramref name="runtime"/> loaded that it does not list, as a macOS core lists Mach-O images only. The
    /// precompiled code of .NET's own assemblies is in those, with what says which method an address belongs to.
    /// </summary>
    public static ModuleInfo[] Images(IDataReader reader, ClrRuntime runtime)
    {
        List<ModuleInfo> images = [.. reader.EnumerateModules().Where(static m => m.ImageBase != 0)];
        HashSet<ulong> bases = [.. images.Select(static m => m.ImageBase)];

        // A flat image is laid out as its file is, not by its sections; it holds no code that the runtime runs.
        images.AddRange(runtime.EnumerateModules()
            .Where(m => m is { ImageBase: not 0, IsDynamic: false, Name.Length: > 0, Layout: not ModuleLayout.Flat } && bases.Add(m.ImageBase))
            .Select(m => ModuleInfo.TryCreate(reader, m.ImageBase, m.Name!))
            .OfType<ModuleInfo>());
        return [.. images.OrderBy(static m => m.ImageBase)];
    }

    /// <summary>
    /// The images, by address, that <paramref name="runtime"/> read into memory as their files are, and did not lay out by
    /// their sections: outside Windows, assemblies without native code, and on Linux, also a second copy of one with it,
    /// which the runtime does not list and <paramref name="map"/> tells.
    /// </summary>
    public static IReadOnlySet<ulong> FlatImages(IDataReader reader, ClrRuntime runtime, DumpMemoryMap? map) =>
        runtime.EnumerateModules().Where(static m => m.ImageBase != 0 && PeImageRebuilder.LayoutOf(m.Layout) == ImageLayout.Flat).Select(static m => m.ImageBase)
            .Concat(reader.EnumerateModules().Where(m => ModuleImage.IsMappedFile(m, reader, map)).Select(static m => m.ImageBase))
            .ToHashSet();

    /// <summary>Each file the core's file table maps, from the lowest address it maps to the highest, by path.</summary>
    private static IEnumerable<(string Path, ulong Start, ulong End)> MappedFiles(DumpMemoryMap map) =>
        map.Regions
            .Where(static r => r.Backing == RegionBacking.Mapped && r.File is not null)
            .GroupBy(static r => r.File!.Replace(" (deleted)", "", StringComparison.Ordinal), StringComparer.Ordinal)
            .Select(static g => (g.Key, g.Min(static r => r.AllocationBase), g.Max(static r => r.Range.End)));

    /// <summary>
    /// The GNU build ID of the 64-bit ELF executable or shared object whose header is at <paramref name="start"/>,
    /// empty when it records none, and the bytes its segments span in memory, 0 when the dump lacks its program
    /// headers; null when no such header is there.
    /// </summary>
    internal static (ImmutableArray<byte> BuildId, ulong Size)? ReadElf(IDataReader memory, ulong start)
    {
        Span<byte> header = stackalloc byte[ElfHeaderSize];
        if (memory.Read(start, header) != header.Length || !header[..4].SequenceEqual("\u007fELF"u8) || header[4] != 2 || header[5] != 1
            || BinaryPrimitives.ReadUInt16LittleEndian(header[16..]) is not (ElfExecutable or ElfShared))
        {
            return null;
        }

        ulong offset = BinaryPrimitives.ReadUInt64LittleEndian(header[32..]);
        int entrySize = BinaryPrimitives.ReadUInt16LittleEndian(header[54..]);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(header[56..]);
        if (entrySize < ProgramHeaderSize || count is 0 or > MaxProgramHeaders || offset > uint.MaxValue)
        {
            return ([], 0);
        }

        byte[] table = new byte[entrySize * count];
        if (memory.Read(start + offset, table) != table.Length)
        {
            return ([], 0);
        }

        // A shared object's addresses are relative to where it was loaded: the lowest segment is at start.
        bool shared = BinaryPrimitives.ReadUInt16LittleEndian(header[16..]) == ElfShared;
        ulong? lowest = null;
        ulong end = 0;
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> entry = table.AsSpan(i * entrySize, entrySize);
            if (BinaryPrimitives.ReadUInt32LittleEndian(entry) == ProgramLoad)
            {
                ulong address = BinaryPrimitives.ReadUInt64LittleEndian(entry[16..]);
                lowest = Math.Min(lowest ?? ulong.MaxValue, address & ~0xFFFUL);
                end = Math.Max(end, address + BinaryPrimitives.ReadUInt64LittleEndian(entry[40..]));
            }
        }

        ulong size = lowest is { } from && end > from ? end - from : 0;
        ulong bias = shared && lowest is { } first ? start - first : 0;
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> entry = table.AsSpan(i * entrySize, entrySize);
            ulong length = BinaryPrimitives.ReadUInt64LittleEndian(entry[32..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(entry) != ProgramNote || length is 0 or > MaxNotesSize)
            {
                continue;
            }

            byte[] notes = new byte[length];
            if (memory.Read(BinaryPrimitives.ReadUInt64LittleEndian(entry[16..]) + bias, notes) == notes.Length && GnuBuildId(notes) is { } buildId)
            {
                return (buildId, size);
            }
        }

        return ([], size);
    }

    private static ImmutableArray<byte>? GnuBuildId(ReadOnlySpan<byte> notes)
    {
        var reader = new ElfNoteReader(notes);
        while (reader.MoveNext())
        {
            if (reader.Type == 3 && reader.Name.SequenceEqual("GNU\0"u8) && reader.Description.Length > 0)
            {
                return [.. reader.Description];
            }
        }

        return null;
    }

    /// <summary>An ELF image in the core that ClrMD does not list, described from its headers in memory.</summary>
    private sealed class LoadedElfImage(ulong imageBase, string fileName, long size, ImmutableArray<byte> buildId) : ModuleInfo(imageBase, fileName)
    {
        public override ModuleKind Kind => ModuleKind.Elf;

        public override ImmutableArray<byte> BuildId => buildId;

        protected override long ImageSizeCore => size;
    }
}
