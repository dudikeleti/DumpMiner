// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DumpMiner.Memory;

/// <summary>Where a dump's description of the address space comes from.</summary>
internal enum MemoryMapSource
{
    /// <summary>A Windows minidump's memory information list: every region of the address space with its state and type.</summary>
    MinidumpMemoryInfo,

    /// <summary>A Windows minidump without the memory information list: only the memory it saved.</summary>
    MinidumpSavedMemory,

    /// <summary>An ELF core's loaded segments and its list of mapped files.</summary>
    ElfCore,

    /// <summary>A Mach-O core's segments.</summary>
    MachOCore,
}

/// <summary>What backs a region of the address space.</summary>
internal enum RegionBacking
{
    /// <summary>Not known from the dump.</summary>
    Unknown,

    /// <summary>Memory of this process alone, such as a heap or a stack.</summary>
    Private,

    /// <summary>A mapped executable image.</summary>
    Image,

    /// <summary>A mapped file or shared memory section.</summary>
    Mapped,
}

/// <summary>A region of the dumped process's address space.</summary>
/// <param name="Range">The addresses.</param>
/// <param name="Committed">Whether the region is committed (backed by memory or a file); otherwise it is only reserved.</param>
/// <param name="Backing">What backs it.</param>
/// <param name="AllocationBase">The start of the allocation the region belongs to, or the region's own start when unknown.</param>
/// <param name="File">The mapped file, when the dump names it.</param>
internal readonly record struct MapRegion(AddressRange Range, bool Committed, RegionBacking Backing, ulong AllocationBase, string? File);

/// <summary>The process's own memory counters, as the dump records them.</summary>
/// <param name="PrivateBytes">Committed private memory (Windows PrivateUsage), or null.</param>
/// <param name="WorkingSetBytes">Resident memory (Windows working set), or null.</param>
/// <param name="VirtualBytes">Reserved and committed address space, or null.</param>
internal readonly record struct DumpProcessCounters(ulong? PrivateBytes, ulong? WorkingSetBytes, ulong? VirtualBytes);

/// <summary>
/// The address space of a dumped process as the dump file describes it, read from the file's own index without
/// reading the memory. ClrMD reads the same structures but does not expose ELF file mappings or the Windows process
/// counters.
/// </summary>
internal sealed class DumpMemoryMap
{
    private const uint MinidumpSignature = 0x504D_444D; // "MDMP"
    private const uint MemoryListStream = 5;
    private const uint Memory64ListStream = 9;
    private const uint MemoryInfoListStream = 16;
    private const uint ProcessVmCountersStream = 22;
    private const uint MemCommit = 0x1000;
    private const uint MemReserve = 0x2000;
    private const uint MemPrivate = 0x2_0000;
    private const uint MemMapped = 0x4_0000;
    private const uint MemImage = 0x100_0000;

    private const uint ElfMagic = 0x464C_457F; // "\x7FELF"
    private const uint PtLoad = 1;
    private const uint PtNote = 4;
    private const uint NtFile = 0x4649_4C45; // "FILE"
    private const uint NtPrStatus = 1;
    private const ushort MachineX64 = 62;
    private const ushort PnXNum = 0xFFFF;

    private const uint MachOMagic64 = 0xFEED_FACF;
    private const uint MachOCore = 4;
    private const uint SegmentCommand64 = 0x19;

    private const int MaxIndexBytes = 256 * 1024 * 1024;

    private DumpMemoryMap(
        MemoryMapSource source,
        List<MapRegion> regions,
        List<(ulong Start, ulong End)>? savedRanges,
        DumpProcessCounters? counters = null,
        IReadOnlyDictionary<uint, ulong>? threadPointers = null)
    {
        Source = source;
        Regions = [.. regions.OrderBy(static r => r.Range.Start)];
        SavedRanges = savedRanges;
        Counters = counters;
        ThreadPointers = threadPointers ?? new Dictionary<uint, ulong>();
    }

    public MemoryMapSource Source { get; }

    /// <summary>The regions the dump describes, by address; reserved regions only where the format records them.</summary>
    public IReadOnlyList<MapRegion> Regions { get; }

    /// <summary>
    /// The address ranges whose memory the file holds, in the order of its index, for minidumps and Mach-O cores; null
    /// for ELF cores, whose held ranges ClrMD reports. ClrMD's minidump regions describe the whole address space, not
    /// what was written.
    /// </summary>
    public IReadOnlyList<(ulong Start, ulong End)>? SavedRanges { get; }

    /// <summary>The process counters the dump records, or null.</summary>
    public DumpProcessCounters? Counters { get; }

    /// <summary>
    /// The thread pointer (x64 fs base) of each thread of an x64 ELF core, by thread ID. Linux C libraries put the
    /// thread's control block at the top of its stack mapping, which marks where the stack ends when the core merged
    /// the stack with the memory above it.
    /// </summary>
    public IReadOnlyDictionary<uint, ulong> ThreadPointers { get; }

    /// <summary>Whether the description includes reserved (uncommitted) regions.</summary>
    public bool KnowsReserved => Source == MemoryMapSource.MinidumpMemoryInfo;

    /// <summary>Reads the map of a Windows minidump, a 64-bit ELF core or a 64-bit Mach-O core; null for any other file or a damaged index.</summary>
    public static DumpMemoryMap? Read(string path)
    {
        using SafeFileHandle file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Span<byte> header = stackalloc byte[64];
        if (!TryRead(file, 0, header))
        {
            return null;
        }

        try
        {
            return BinaryPrimitives.ReadUInt32LittleEndian(header) switch
            {
                MinidumpSignature => Minidump(file, header),
                ElfMagic when header[4] == 2 && header[5] == 1 => Elf(file, header),
                MachOMagic64 when BinaryPrimitives.ReadUInt32LittleEndian(header[12..]) == MachOCore => MachO(file, header),
                _ => null,
            };
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static DumpMemoryMap? Minidump(SafeFileHandle file, ReadOnlySpan<byte> header)
    {
        uint streams = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        uint directory = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        if (streams > (RandomAccess.GetLength(file) - directory) / 12)
        {
            return null;
        }

        List<MapRegion>? info = null;
        var saved = new List<(ulong Start, ulong End)>();
        DumpProcessCounters? counters = null;
        Span<byte> entry = stackalloc byte[12];
        for (uint i = 0; i < streams; i++)
        {
            Require(TryRead(file, directory + (12L * i), entry));
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(entry);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
            long rva = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
            switch (type)
            {
                case MemoryInfoListStream:
                    info = MemoryInfo(file, rva, size);
                    break;
                case MemoryListStream:
                    SavedMemory(file, rva, size, headerBytes: 4, countIs64: false, saved);
                    break;
                case Memory64ListStream:
                    SavedMemory(file, rva, size, headerBytes: 16, countIs64: true, saved);
                    break;
                case ProcessVmCountersStream:
                    counters = VmCounters(file, rva, size);
                    break;
            }
        }

        return info is not null
            ? new DumpMemoryMap(MemoryMapSource.MinidumpMemoryInfo, info, saved, counters)
            : new DumpMemoryMap(MemoryMapSource.MinidumpSavedMemory, [.. saved.Select(static r => new MapRegion(new(r.Start, r.End), Committed: true, RegionBacking.Unknown, r.Start, null))], saved, counters);
    }

    /// <summary>MINIDUMP_MEMORY_INFO_LIST: header size, entry size, 64-bit count, then MINIDUMP_MEMORY_INFO entries.</summary>
    private static List<MapRegion> MemoryInfo(SafeFileHandle file, long rva, uint size)
    {
        Span<byte> header = stackalloc byte[16];
        Require(size >= 16 && TryRead(file, rva, header));
        uint headerBytes = BinaryPrimitives.ReadUInt32LittleEndian(header);
        uint entryBytes = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        ulong count = BinaryPrimitives.ReadUInt64LittleEndian(header[8..]);
        Require(entryBytes >= 48 && headerBytes >= 16 && count <= (size - headerBytes) / entryBytes);
        byte[] entries = ReadBytes(file, rva + headerBytes, checked((int)(count * entryBytes)));
        var regions = new List<MapRegion>((int)count);
        for (int i = 0; i < (int)count; i++)
        {
            // BaseAddress, AllocationBase, AllocationProtect, alignment, RegionSize, State, Protect, Type, alignment.
            ReadOnlySpan<byte> e = entries.AsSpan(i * (int)entryBytes, 48);
            ulong start = BinaryPrimitives.ReadUInt64LittleEndian(e);
            ulong allocationBase = BinaryPrimitives.ReadUInt64LittleEndian(e[8..]);
            ulong length = BinaryPrimitives.ReadUInt64LittleEndian(e[24..]);
            uint state = BinaryPrimitives.ReadUInt32LittleEndian(e[32..]);
            uint kind = BinaryPrimitives.ReadUInt32LittleEndian(e[40..]);
            if ((state is MemCommit or MemReserve) && length > 0 && length <= ulong.MaxValue - start)
            {
                RegionBacking backing = kind switch
                {
                    MemPrivate => RegionBacking.Private,
                    MemImage => RegionBacking.Image,
                    MemMapped => RegionBacking.Mapped,
                    _ => RegionBacking.Unknown,
                };
                regions.Add(new(new(start, start + length), state == MemCommit, backing, allocationBase, null));
            }
        }

        return regions;
    }

    private static void SavedMemory(SafeFileHandle file, long rva, uint size, int headerBytes, bool countIs64, List<(ulong Start, ulong End)> ranges)
    {
        Span<byte> header = stackalloc byte[16];
        Require(size >= headerBytes && TryRead(file, rva, header[..headerBytes]));
        ulong count = countIs64 ? BinaryPrimitives.ReadUInt64LittleEndian(header) : BinaryPrimitives.ReadUInt32LittleEndian(header);
        Require(count <= (ulong)(size - headerBytes) / 16);
        byte[] descriptors = ReadBytes(file, rva + headerBytes, checked((int)count * 16));
        for (int i = 0; i < (int)count; i++)
        {
            // MINIDUMP_MEMORY_DESCRIPTOR(64): start, then a 32-bit size and file offset, or a 64-bit size.
            ReadOnlySpan<byte> d = descriptors.AsSpan(i * 16, 16);
            ulong start = BinaryPrimitives.ReadUInt64LittleEndian(d);
            ulong length = countIs64 ? BinaryPrimitives.ReadUInt64LittleEndian(d[8..]) : BinaryPrimitives.ReadUInt32LittleEndian(d[8..]);
            if (length > 0 && length <= ulong.MaxValue - start)
            {
                ranges.Add((start, start + length));
            }
        }
    }

    /// <summary>
    /// MINIDUMP_PROCESS_VM_COUNTERS_1 or _2. Revision 2 has flags that say which groups are present: 1 the basic
    /// counters, 2 the virtual size, 4 the private usage.
    /// </summary>
    private static DumpProcessCounters? VmCounters(SafeFileHandle file, long rva, uint size)
    {
        Span<byte> c = stackalloc byte[0x60];
        if (size < 0x50 || !TryRead(file, rva, c[..(int)Math.Min(size, 0x60)]))
        {
            return null;
        }

        ushort revision = BinaryPrimitives.ReadUInt16LittleEndian(c);
        if (revision == 1)
        {
            return new(BinaryPrimitives.ReadUInt64LittleEndian(c[0x48..]), BinaryPrimitives.ReadUInt64LittleEndian(c[0x10..]), null);
        }

        if (revision != 2 || size < 0x60)
        {
            return null;
        }

        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(c[2..]);
        return new(
            (flags & 4) != 0 ? BinaryPrimitives.ReadUInt64LittleEndian(c[0x58..]) : null,
            (flags & 1) != 0 ? BinaryPrimitives.ReadUInt64LittleEndian(c[0x10..]) : null,
            (flags & 2) != 0 ? BinaryPrimitives.ReadUInt64LittleEndian(c[0x50..]) : null);
    }

    private static DumpMemoryMap? Elf(SafeFileHandle file, ReadOnlySpan<byte> header)
    {
        // ELF64 header: e_phoff at 32, e_shoff at 40, e_phentsize at 54, e_phnum at 56. With more than 65,534
        // program headers, e_phnum is PN_XNUM and the count is in section header 0's sh_info.
        long programHeaders = (long)BinaryPrimitives.ReadUInt64LittleEndian(header[32..]);
        ushort entryBytes = BinaryPrimitives.ReadUInt16LittleEndian(header[54..]);
        long count = BinaryPrimitives.ReadUInt16LittleEndian(header[56..]);
        if (count == PnXNum)
        {
            Span<byte> section = stackalloc byte[64];
            Require(TryRead(file, (long)BinaryPrimitives.ReadUInt64LittleEndian(header[40..]), section));
            count = BinaryPrimitives.ReadUInt32LittleEndian(section[44..]);
        }

        Require(entryBytes >= 56);
        byte[] table = ReadBytes(file, programHeaders, checked((int)(count * entryBytes)));
        var loads = new List<(AddressRange Range, uint Flags)>();
        var files = new List<(AddressRange Range, string Name)>();
        Dictionary<uint, ulong>? threadPointers = BinaryPrimitives.ReadUInt16LittleEndian(header[18..]) == MachineX64 ? [] : null;
        for (int i = 0; i < count; i++)
        {
            // Elf64_Phdr: p_type, p_flags, p_offset, p_vaddr, p_paddr, p_filesz, p_memsz, p_align.
            ReadOnlySpan<byte> p = table.AsSpan(i * entryBytes, 56);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(p);
            ulong address = BinaryPrimitives.ReadUInt64LittleEndian(p[16..]);
            ulong memorySize = BinaryPrimitives.ReadUInt64LittleEndian(p[40..]);
            if (type == PtLoad && memorySize > 0 && memorySize <= ulong.MaxValue - address)
            {
                loads.Add((new(address, address + memorySize), BinaryPrimitives.ReadUInt32LittleEndian(p[4..])));
            }
            else if (type == PtNote)
            {
                ulong fileSize = BinaryPrimitives.ReadUInt64LittleEndian(p[32..]);
                Require(fileSize <= MaxIndexBytes);
                Notes(ReadBytes(file, (long)BinaryPrimitives.ReadUInt64LittleEndian(p[8..]), (int)fileSize), files, threadPointers);
            }
        }

        // A loaded segment is committed when it has any access; a kernel-written core also lists reserved (PROT_NONE)
        // mappings. File mappings are committed, and the file a segment falls in backs it.
        AddressRanges mapped = AddressRanges.From(files.Select(static f => f.Range));
        var regions = new List<MapRegion>();
        int cursor = 0;
        foreach (var (range, flags) in loads.OrderBy(static l => l.Range.Start))
        {
            foreach (AddressRange part in mapped.Outside(range, ref cursor))
            {
                regions.Add(new(part, Committed: flags != 0, RegionBacking.Private, part.Start, null));
            }
        }

        foreach (var (range, name) in files)
        {
            regions.Add(new(range, Committed: true, RegionBacking.Mapped, range.Start, name));
        }

        return new DumpMemoryMap(MemoryMapSource.ElfCore, Disjoint(regions), savedRanges: null, threadPointers: threadPointers);
    }

    /// <summary>
    /// Reads NT_FILE (count, page size, count × (start, end, page offset), then count NUL-terminated names) and, for x64,
    /// NT_PRSTATUS (elf_prstatus: the thread ID at 32, then user_regs_struct at 112, whose 22nd register is fs_base).
    /// </summary>
    private static void Notes(ReadOnlySpan<byte> notes, List<(AddressRange Range, string Name)> files, Dictionary<uint, ulong>? threadPointers)
    {
        while (notes.Length >= 12)
        {
            uint nameBytes = BinaryPrimitives.ReadUInt32LittleEndian(notes);
            uint descriptionBytes = BinaryPrimitives.ReadUInt32LittleEndian(notes[4..]);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(notes[8..]);
            long descriptionStart = 12 + Align4(nameBytes);
            long next = descriptionStart + Align4(descriptionBytes);
            Require(next <= notes.Length);
            if (type == NtPrStatus && threadPointers is not null && descriptionBytes >= 112 + (22 * 8))
            {
                ReadOnlySpan<byte> status = notes.Slice((int)descriptionStart, (int)descriptionBytes);
                threadPointers[BinaryPrimitives.ReadUInt32LittleEndian(status[32..])] = BinaryPrimitives.ReadUInt64LittleEndian(status[(112 + (21 * 8))..]);
            }
            else if (type == NtFile)
            {
                ReadOnlySpan<byte> d = notes.Slice((int)descriptionStart, (int)descriptionBytes);
                Require(d.Length >= 16);
                ulong count = BinaryPrimitives.ReadUInt64LittleEndian(d);
                Require(count <= (ulong)(d.Length - 16) / 24);
                ReadOnlySpan<byte> names = d[(16 + ((int)count * 24))..];
                for (int i = 0; i < (int)count; i++)
                {
                    ulong start = BinaryPrimitives.ReadUInt64LittleEndian(d[(16 + (i * 24))..]);
                    ulong end = BinaryPrimitives.ReadUInt64LittleEndian(d[(24 + (i * 24))..]);
                    int length = names.IndexOf((byte)0);
                    string name = Encoding.UTF8.GetString(length < 0 ? names : names[..length]);
                    names = length < 0 ? [] : names[(length + 1)..];
                    if (end > start)
                    {
                        files.Add((new(start, end), name));
                    }
                }
            }

            notes = notes[(int)next..];
        }
    }

    private static DumpMemoryMap? MachO(SafeFileHandle file, ReadOnlySpan<byte> header)
    {
        uint commands = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
        uint commandBytes = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
        Require(commandBytes <= MaxIndexBytes);
        byte[] buffer = ReadBytes(file, 32, (int)commandBytes);
        var regions = new List<MapRegion>();
        var saved = new List<(ulong Start, ulong End)>();
        ReadOnlySpan<byte> rest = buffer;
        for (uint i = 0; i < commands; i++)
        {
            Require(rest.Length >= 8);
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(rest[4..]);
            Require(length >= 8 && length <= rest.Length);

            // segment_command_64: cmd, cmdsize, segname[16], vmaddr, vmsize, fileoff, filesize, maxprot, initprot, ...
            if (BinaryPrimitives.ReadUInt32LittleEndian(rest) == SegmentCommand64 && length >= 72)
            {
                // The part of a segment past filesize is not in the file.
                ulong address = BinaryPrimitives.ReadUInt64LittleEndian(rest[24..]);
                ulong size = BinaryPrimitives.ReadUInt64LittleEndian(rest[32..]);
                ulong fileSize = Math.Min(size, BinaryPrimitives.ReadUInt64LittleEndian(rest[48..]));
                uint protection = BinaryPrimitives.ReadUInt32LittleEndian(rest[60..]);
                if (size > 0 && size <= ulong.MaxValue - address)
                {
                    regions.Add(new(new(address, address + size), Committed: protection != 0, RegionBacking.Private, address, null));
                    if (fileSize > 0)
                    {
                        saved.Add((address, address + fileSize));
                    }
                }
            }

            rest = rest[(int)length..];
        }

        return new DumpMemoryMap(MemoryMapSource.MachOCore, Disjoint(regions), saved);
    }

    /// <summary>Clips regions that overlap a region starting at a lower address, so no address is described twice.</summary>
    private static List<MapRegion> Disjoint(List<MapRegion> regions)
    {
        var result = new List<MapRegion>(regions.Count);
        ulong covered = 0;
        foreach (MapRegion region in regions.OrderBy(static r => r.Range.Start))
        {
            ulong start = Math.Max(region.Range.Start, covered);
            if (start < region.Range.End)
            {
                result.Add(region with { Range = new(start, region.Range.End) });
                covered = region.Range.End;
            }
        }

        return result;
    }

    private static long Align4(uint value) => (value + 3L) & ~3L;

    private static byte[] ReadBytes(SafeFileHandle file, long offset, int length)
    {
        Require(length >= 0 && length <= MaxIndexBytes && offset >= 0 && offset <= RandomAccess.GetLength(file) - length);
        byte[] buffer = new byte[length];
        Require(TryRead(file, offset, buffer));
        return buffer;
    }

    private static void Require(bool condition)
    {
        if (!condition)
        {
            throw new InvalidDataException("The dump's index is damaged.");
        }
    }

    private static bool TryRead(SafeFileHandle file, long offset, Span<byte> buffer)
    {
        while (buffer.Length > 0)
        {
            int read = RandomAccess.Read(file, buffer, offset);
            if (read <= 0)
            {
                return false;
            }

            buffer = buffer[read..];
            offset += read;
        }

        return true;
    }
}
