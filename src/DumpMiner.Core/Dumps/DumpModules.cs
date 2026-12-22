// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Immutable;
using DumpMiner.Memory;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>The modules loaded in a dumped process: ClrMD's list, completed where it leaves loaded files out.</summary>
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
                && ReadElf(target.DataReader, file.Start) is { } buildId)
            {
                modules.Add(new LoadedElfFile(file.Start, file.Path, (long)(file.End - file.Start), buildId));
            }
        }

        return modules;
    }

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

    /// <summary>Each file the core's file table maps, from the lowest address it maps to the highest, by path.</summary>
    private static IEnumerable<(string Path, ulong Start, ulong End)> MappedFiles(DumpMemoryMap map) =>
        map.Regions
            .Where(static r => r.Backing == RegionBacking.Mapped && r.File is not null)
            .GroupBy(static r => r.File!.Replace(" (deleted)", "", StringComparison.Ordinal), StringComparer.Ordinal)
            .Select(static g => (g.Key, g.Min(static r => r.AllocationBase), g.Max(static r => r.Range.End)));

    /// <summary>
    /// The GNU build ID of the 64-bit ELF executable or shared object whose header is at <paramref name="start"/>,
    /// empty when it records none; null when no such header is there.
    /// </summary>
    internal static ImmutableArray<byte>? ReadElf(IDataReader memory, ulong start)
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
            return [];
        }

        byte[] table = new byte[entrySize * count];
        if (memory.Read(start + offset, table) != table.Length)
        {
            return [];
        }

        // A shared object's addresses are relative to where it was loaded: the lowest segment is at start.
        bool shared = BinaryPrimitives.ReadUInt16LittleEndian(header[16..]) == ElfShared;
        ulong? lowest = null;
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> entry = table.AsSpan(i * entrySize, entrySize);
            if (BinaryPrimitives.ReadUInt32LittleEndian(entry) == ProgramLoad)
            {
                lowest = Math.Min(lowest ?? ulong.MaxValue, BinaryPrimitives.ReadUInt64LittleEndian(entry[16..]) & ~0xFFFUL);
            }
        }

        ulong bias = shared && lowest is { } first ? start - first : 0;
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> entry = table.AsSpan(i * entrySize, entrySize);
            ulong size = BinaryPrimitives.ReadUInt64LittleEndian(entry[32..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(entry) != ProgramNote || size is 0 or > MaxNotesSize)
            {
                continue;
            }

            byte[] notes = new byte[size];
            if (memory.Read(BinaryPrimitives.ReadUInt64LittleEndian(entry[16..]) + bias, notes) == notes.Length && GnuBuildId(notes) is { } buildId)
            {
                return buildId;
            }
        }

        return [];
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

    /// <summary>An ELF file the core maps that ClrMD does not list, described from its headers in memory.</summary>
    private sealed class LoadedElfFile(ulong imageBase, string fileName, long size, ImmutableArray<byte> buildId) : ModuleInfo(imageBase, fileName)
    {
        public override ModuleKind Kind => ModuleKind.Elf;

        public override ImmutableArray<byte> BuildId => buildId;

        protected override long ImageSizeCore => size;
    }
}
