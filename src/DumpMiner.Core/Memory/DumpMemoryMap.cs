// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Text;
using DumpMiner.Dumps;
using Microsoft.Win32.SafeHandles;

namespace DumpMiner.Memory;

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

/// <summary>What code may do with a region's memory.</summary>
[Flags]
internal enum RegionProtection
{
    /// <summary>Nothing: any access faults.</summary>
    None = 0,

    /// <summary>It may be read.</summary>
    Read = 1,

    /// <summary>It may be written.</summary>
    Write = 2,

    /// <summary>It may be run as code.</summary>
    Execute = 4,

    /// <summary>A guard page: the first access faults, as below a Windows thread's committed stack.</summary>
    Guard = 8,
}

/// <summary>A region of the dumped process's address space.</summary>
/// <param name="Range">The addresses.</param>
/// <param name="Committed">Whether the region is committed (backed by memory or a file); otherwise it is only reserved.</param>
/// <param name="Backing">What backs it.</param>
/// <param name="AllocationBase">The start of the allocation the region belongs to, or the region's own start when unknown.</param>
/// <param name="File">The mapped file, when the dump names it.</param>
/// <param name="Protection">What code may do with its memory, when the dump records it: a minidump's memory information, or an ELF core's segment flags. Null when it does not.</param>
internal readonly record struct MapRegion(AddressRange Range, bool Committed, RegionBacking Backing, ulong AllocationBase, string? File, RegionProtection? Protection = null);

/// <summary>The CPU time a thread used, as the dump file records it.</summary>
/// <param name="Used">User and kernel time together.</param>
/// <param name="Started">When the thread started; null where the format does not record it, as in an ELF core.</param>
internal readonly record struct ThreadCpuTime(TimeSpan Used, DateTimeOffset? Started);

/// <summary>
/// The address space of a dumped process as the dump file describes it, and what the file records of each thread, read
/// from the file's own index without reading the memory. ClrMD reads the same structures but does not expose ELF file
/// mappings, the Windows process counters or the threads' CPU times.
/// </summary>
internal sealed class DumpMemoryMap
{
    private const uint MemoryListStream = 5;
    private const uint Memory64ListStream = 9;
    private const uint MemoryInfoListStream = 16;
    private const uint ProcessVmCountersStream = 22;
    private const uint ThreadInfoListStream = 17;
    private const int MemoryInfoBytes = 48;

    /// <summary>The bytes of a MINIDUMP_THREAD_INFO read: the thread ID, flags, error, exit status, then the creation, exit, kernel and user times.</summary>
    private const int ThreadInfoBytes = 48;

    /// <summary>MINIDUMP_THREAD_INFO_ERROR_THREAD and MINIDUMP_THREAD_INFO_INVALID_INFO: the writer could not read the thread's times.</summary>
    private const uint ThreadInfoUnread = 0x1 | 0x8;

    /// <summary>Offset of pr_utime in a 64-bit elf_prstatus; pr_stime follows, each a timeval of 64-bit seconds and microseconds.</summary>
    private const int StatusUserTime = 48;

    /// <summary>Offset of pr_pid, the process's ID, in a 64-bit elf_prpsinfo.</summary>
    private const int ProcessInfoId = 24;
    private const uint MemCommit = 0x1000;
    private const uint MemReserve = 0x2000;
    private const uint MemPrivate = 0x2_0000;
    private const uint MemMapped = 0x4_0000;
    private const uint MemImage = 0x100_0000;

    private const ushort MachineX64 = 62;
    private const ushort ManyProgramHeaders = 0xFFFF; // PN_XNUM

    /// <summary>Offset of fs_base in a 64-bit x64 elf_prstatus: pr_reg starts at 112, and fs_base is its 22nd register.</summary>
    private const int StatusThreadPointer = 112 + (21 * 8);

    // What the runtime names the memory that it maps twice, once to run and once to write.
    private const string DoubleMapped = "/memfd:doublemapper";
    private const int MaxIndexBytes = 256 * 1024 * 1024;
    private const ulong DefaultPageSize = 0x1000;
    private const ulong MachOArm64PageSize = 0x4000;
    private const ulong MaxPageSize = 0x1_0000;

    /// <summary>The latest FILETIME a <see cref="DateTimeOffset"/> holds.</summary>
    private static readonly long MaxFileTime = DateTimeOffset.MaxValue.ToFileTime();

    private DumpMemoryMap(
        MemoryMapKind source,
        List<MapRegion> regions,
        IReadOnlyList<(ulong Start, ulong End)>? savedRanges,
        ProcessMemoryCounters? counters = null,
        IReadOnlyDictionary<uint, ulong>? threadPointers = null,
        ulong pageSize = DefaultPageSize,
        ulong? kernelImage = null,
        IEnumerable<(ulong Start, ulong End)>? held = null,
        IReadOnlyDictionary<uint, ThreadCpuTime>? threadTimes = null,
        bool protectionIsOfRangeStart = false)
    {
        Source = source;
        Regions = Disjoint(regions);
        SavedRanges = savedRanges;
        Held = AddressRanges.From((held ?? savedRanges ?? []).Select(static r => new AddressRange(r.Start, r.End)));
        Counters = counters;
        ThreadPointers = threadPointers ?? ReadOnlyDictionary<uint, ulong>.Empty;
        PageSize = pageSize;
        KernelImage = kernelImage;
        ThreadTimes = threadTimes ?? ReadOnlyDictionary<uint, ThreadCpuTime>.Empty;
        ProtectionIsOfRangeStart = protectionIsOfRangeStart;
    }

    public MemoryMapKind Source { get; }

    /// <summary>The regions the dump describes, by address, none overlapping; reserved regions only where the format records them.</summary>
    public IReadOnlyList<MapRegion> Regions { get; }

    /// <summary>
    /// The address ranges whose memory the file holds, in the order of its index, for minidumps and Mach-O cores; null
    /// for ELF cores, whose held ranges ClrMD reports. ClrMD's minidump regions describe the whole address space, not
    /// what was written.
    /// </summary>
    public IReadOnlyList<(ulong Start, ulong End)>? SavedRanges { get; }

    /// <summary>The address ranges whose memory the file holds, by its index, for every format.</summary>
    public AddressRanges Held { get; }

    /// <summary>The committed region that holds <paramref name="address"/>, or null.</summary>
    public MapRegion? RegionAt(ulong address) => AnyRegionAt(address) is { Committed: true } region ? region : null;

    /// <summary>The region that holds <paramref name="address"/>, committed or only reserved, or null.</summary>
    public MapRegion? AnyRegionAt(ulong address)
    {
        IReadOnlyList<MapRegion> regions = Regions;
        int low = 0, high = regions.Count - 1;
        while (low <= high)
        {
            int middle = low + ((high - low) / 2);
            if (address < regions[middle].Range.Start)
            {
                high = middle - 1;
            }
            else if (address >= regions[middle].Range.End)
            {
                low = middle + 1;
            }
            else
            {
                return regions[middle];
            }
        }

        return null;
    }

    /// <summary>The process counters the dump records, or null.</summary>
    public ProcessMemoryCounters? Counters { get; }

    /// <summary>
    /// The thread pointer (x64 fs base) of each thread of an x64 ELF core, by thread ID. Linux C libraries put the
    /// thread's control block at the top of its stack mapping, which marks where the stack ends when the core merged
    /// the stack with the memory above it.
    /// </summary>
    public IReadOnlyDictionary<uint, ulong> ThreadPointers { get; }

    /// <summary>
    /// The CPU time each thread used, by thread ID: from a minidump's thread information list, with when each thread
    /// started, or from the status notes of an ELF core, without. Empty when the file records none: createdump, which
    /// the .NET runtime runs to write a dump on Linux, leaves the times of its notes zero, and a Mach-O core has none.
    /// An ELF core gives its first thread, the process's main thread, the CPU time of the whole process, so that thread
    /// is left out.
    /// </summary>
    public IReadOnlyDictionary<uint, ThreadCpuTime> ThreadTimes { get; }

    /// <summary>
    /// The size of the process's memory pages: what an ELF core's auxiliary vector records, up to 64 KiB, 16 KiB for an
    /// arm64 Mach-O core, otherwise 4 KiB.
    /// </summary>
    public ulong PageSize { get; }

    /// <summary>
    /// Where the Linux kernel mapped its own shared object, the vDSO, whose code answers calls such as
    /// <c>clock_gettime</c> without entering the kernel, as an ELF core's auxiliary vector records it; null when none does.
    /// </summary>
    public ulong? KernelImage { get; }

    /// <summary>
    /// Whether a region's protection can be that of a page before it. createdump, which writes the .NET runtime's dumps on
    /// Linux, copies ranges of pages and gives each the protection of its first page, whatever the others have: for the
    /// code a thread runs the first is the page before, and where that one is not mapped, it writes <c>rwx</c>.
    /// </summary>
    public bool ProtectionIsOfRangeStart { get; }

    /// <summary>Whether the description includes reserved (uncommitted) regions.</summary>
    public bool KnowsReserved => Source == MemoryMapKind.MinidumpMemoryInfo;

    /// <summary>Reads the map of a Windows minidump, a 64-bit ELF core or a 64-bit Mach-O core; null for any other file or a damaged index.</summary>
    public static DumpMemoryMap? Read(string path)
    {
        using SafeFileHandle file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Span<byte> header = stackalloc byte[64];
        if (!DumpFormat.TryRead(file, 0, header))
        {
            return null;
        }

        try
        {
            return BinaryPrimitives.ReadUInt32LittleEndian(header) switch
            {
                DumpFormat.MinidumpSignature => Minidump(file, header),
                DumpFormat.ElfMagic when header[4] == 2 && header[5] == 1 => Elf(file, header),
                DumpFormat.MachOMagic64 when BinaryPrimitives.ReadUInt32LittleEndian(header[12..]) == DumpFormat.MachOCore => MachO(file, header),
                _ => null,
            };
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static DumpMemoryMap Minidump(SafeFileHandle file, ReadOnlySpan<byte> header)
    {
        uint streams = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        byte[] directory = ReadBytes(file, BinaryPrimitives.ReadUInt32LittleEndian(header[12..]), 12L * streams);
        List<MapRegion>? info = null;
        var saved = new List<(ulong Start, ulong End)>();
        ProcessMemoryCounters? counters = null;
        Dictionary<uint, ThreadCpuTime>? times = null;
        for (int i = 0; i < directory.Length; i += 12)
        {
            ReadOnlySpan<byte> entry = directory.AsSpan(i, 12);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
            long rva = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
            switch (BinaryPrimitives.ReadUInt32LittleEndian(entry))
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
                case ThreadInfoListStream:
                    times = ThreadInfo(file, rva, size);
                    break;
            }
        }

        // A damaged memory information list leaves the saved memory, which does not describe the address space.
        return info is not null
            ? new DumpMemoryMap(MemoryMapKind.MinidumpMemoryInfo, info, saved, counters, threadTimes: times)
            : new DumpMemoryMap(MemoryMapKind.MinidumpSavedMemory, [.. saved.Select(static r => new MapRegion(new(r.Start, r.End), Committed: true, RegionBacking.Unknown, r.Start, null))], saved, counters, threadTimes: times);
    }

    /// <summary>
    /// MINIDUMP_THREAD_INFO_LIST: header size, entry size and count, then MINIDUMP_THREAD_INFO entries, whose times are in
    /// 100-nanosecond units, the creation time since 1601 as a FILETIME is; null when damaged. A thread whose times the
    /// writer could not read is left out.
    /// </summary>
    private static Dictionary<uint, ThreadCpuTime>? ThreadInfo(SafeFileHandle file, long rva, uint size)
    {
        if (size < 12 || size > MaxIndexBytes || rva > RandomAccess.GetLength(file) - size)
        {
            return null;
        }

        byte[] list = ReadBytes(file, rva, size);
        uint headerBytes = BinaryPrimitives.ReadUInt32LittleEndian(list);
        uint entryBytes = BinaryPrimitives.ReadUInt32LittleEndian(list.AsSpan(4));
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(list.AsSpan(8));
        if (headerBytes < 12 || headerBytes > size || entryBytes < ThreadInfoBytes || count > (size - headerBytes) / entryBytes)
        {
            return null;
        }

        var times = new Dictionary<uint, ThreadCpuTime>((int)count);
        for (long offset = headerBytes; count-- > 0; offset += entryBytes)
        {
            ReadOnlySpan<byte> entry = list.AsSpan((int)offset, ThreadInfoBytes);
            long created = BinaryPrimitives.ReadInt64LittleEndian(entry[16..]);
            ulong used = BinaryPrimitives.ReadUInt64LittleEndian(entry[32..]) + BinaryPrimitives.ReadUInt64LittleEndian(entry[40..]);
            if ((BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]) & ThreadInfoUnread) == 0 && used <= long.MaxValue)
            {
                times[BinaryPrimitives.ReadUInt32LittleEndian(entry)] = new(
                    TimeSpan.FromTicks((long)used),
                    created > 0 && created <= MaxFileTime ? DateTimeOffset.FromFileTime(created) : null);
            }
        }

        return times;
    }

    /// <summary>MINIDUMP_MEMORY_INFO_LIST: header size, entry size, 64-bit count, then MINIDUMP_MEMORY_INFO entries; null when damaged.</summary>
    private static List<MapRegion>? MemoryInfo(SafeFileHandle file, long rva, uint size)
    {
        Span<byte> header = stackalloc byte[16];
        if (size < 16 || !DumpFormat.TryRead(file, rva, header))
        {
            return null;
        }

        uint headerBytes = BinaryPrimitives.ReadUInt32LittleEndian(header);
        uint entryBytes = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        ulong count = BinaryPrimitives.ReadUInt64LittleEndian(header[8..]);
        if (headerBytes < 16 || headerBytes > size || entryBytes < MemoryInfoBytes || count > (size - headerBytes) / entryBytes || count * entryBytes > MaxIndexBytes)
        {
            return null;
        }

        byte[] entries = ReadBytes(file, rva + headerBytes, (long)(count * entryBytes));
        var regions = new List<MapRegion>((int)count);
        for (int offset = 0; offset < entries.Length; offset += (int)entryBytes)
        {
            // BaseAddress, AllocationBase, AllocationProtect, alignment, RegionSize, State, Protect, Type, alignment.
            ReadOnlySpan<byte> e = entries.AsSpan(offset, MemoryInfoBytes);
            ulong start = BinaryPrimitives.ReadUInt64LittleEndian(e);
            ulong length = BinaryPrimitives.ReadUInt64LittleEndian(e[24..]);
            uint state = BinaryPrimitives.ReadUInt32LittleEndian(e[32..]);
            if (state is MemCommit or MemReserve && length > 0 && length <= ulong.MaxValue - start)
            {
                RegionBacking backing = BinaryPrimitives.ReadUInt32LittleEndian(e[40..]) switch
                {
                    MemPrivate => RegionBacking.Private,
                    MemImage => RegionBacking.Image,
                    MemMapped => RegionBacking.Mapped,
                    _ => RegionBacking.Unknown,
                };
                regions.Add(new(new(start, start + length), state == MemCommit, backing, BinaryPrimitives.ReadUInt64LittleEndian(e[8..]), null, state == MemCommit ? Protection(BinaryPrimitives.ReadUInt32LittleEndian(e[36..])) : null));
            }
        }

        return regions;
    }

    /// <summary>What a Windows PAGE_* protection allows; null for a value that is not one.</summary>
    internal static RegionProtection? Protection(uint protect)
    {
        RegionProtection? access = (protect & 0xff) switch
        {
            0x01 => RegionProtection.None,
            0x02 => RegionProtection.Read,
            0x04 or 0x08 => RegionProtection.Read | RegionProtection.Write,
            0x10 => RegionProtection.Execute,
            0x20 => RegionProtection.Read | RegionProtection.Execute,
            0x40 or 0x80 => RegionProtection.Read | RegionProtection.Write | RegionProtection.Execute,
            _ => null,
        };
        return access is { } known && (protect & 0x100) != 0 ? known | RegionProtection.Guard : access;
    }

    private static void SavedMemory(SafeFileHandle file, long rva, uint size, int headerBytes, bool countIs64, List<(ulong Start, ulong End)> ranges)
    {
        Span<byte> header = stackalloc byte[16];
        Require(size >= headerBytes && DumpFormat.TryRead(file, rva, header[..headerBytes]));
        ulong count = countIs64 ? BinaryPrimitives.ReadUInt64LittleEndian(header) : BinaryPrimitives.ReadUInt32LittleEndian(header);
        Require(count <= (ulong)(size - headerBytes) / 16);
        byte[] descriptors = ReadBytes(file, rva + headerBytes, (long)count * 16);
        for (int offset = 0; offset < descriptors.Length; offset += 16)
        {
            // MINIDUMP_MEMORY_DESCRIPTOR(64): start, then a 32-bit size and file offset, or a 64-bit size.
            ReadOnlySpan<byte> d = descriptors.AsSpan(offset, 16);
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
    private static ProcessMemoryCounters? VmCounters(SafeFileHandle file, long rva, uint size)
    {
        Span<byte> c = stackalloc byte[0x60];
        if (size < 0x50 || !DumpFormat.TryRead(file, rva, c[..(int)Math.Min(size, 0x60)]))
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

    private static DumpMemoryMap Elf(SafeFileHandle file, ReadOnlySpan<byte> header)
    {
        // ELF64 header: e_phoff at 32, e_shoff at 40, e_phentsize at 54, e_phnum at 56. With more than 65,534
        // program headers, e_phnum is PN_XNUM and the count is section header 0's sh_info.
        long count = BinaryPrimitives.ReadUInt16LittleEndian(header[56..]);
        if (count == ManyProgramHeaders)
        {
            Span<byte> section = stackalloc byte[64];
            Require(DumpFormat.TryRead(file, Offset(BinaryPrimitives.ReadUInt64LittleEndian(header[40..])), section));
            count = BinaryPrimitives.ReadUInt32LittleEndian(section[44..]);
        }

        int entryBytes = BinaryPrimitives.ReadUInt16LittleEndian(header[54..]);
        Require(entryBytes >= DumpFormat.ElfProgramHeaderSize);
        byte[] table = ReadBytes(file, Offset(BinaryPrimitives.ReadUInt64LittleEndian(header[32..])), count * entryBytes);
        var loads = new List<(AddressRange Range, bool Accessible, RegionProtection? Protection)>();
        bool whole = true;
        var files = new List<(AddressRange Range, string Name)>();
        Dictionary<uint, ulong>? threadPointers = BinaryPrimitives.ReadUInt16LittleEndian(header[18..]) == MachineX64 ? [] : null;
        ulong? pageSize = null;
        ulong? kernelImage = null;
        var held = new List<(ulong Start, ulong End)>();
        var used = new Dictionary<uint, TimeSpan>();
        uint? processId = null;
        for (int offset = 0; offset < table.Length; offset += entryBytes)
        {
            // Elf64_Phdr: p_type, p_flags, p_offset, p_vaddr, p_paddr, p_filesz, p_memsz, p_align.
            ReadOnlySpan<byte> p = table.AsSpan(offset, DumpFormat.ElfProgramHeaderSize);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(p);
            ulong address = BinaryPrimitives.ReadUInt64LittleEndian(p[16..]);
            ulong memorySize = BinaryPrimitives.ReadUInt64LittleEndian(p[40..]);
            if (type == DumpFormat.ElfLoad && memorySize > 0 && memorySize <= ulong.MaxValue - address)
            {
                RegionProtection protection = ElfProtection(BinaryPrimitives.ReadUInt32LittleEndian(p[4..]));
                ulong fileSize = BinaryPrimitives.ReadUInt64LittleEndian(p[32..]);
                loads.Add((new(address, address + memorySize), protection != RegionProtection.None, protection));
                held.Add((address, address + Math.Min(memorySize, fileSize)));
                whole &= fileSize >= memorySize;
            }
            else if (type == DumpFormat.ElfNote)
            {
                byte[] notes = ReadBytes(file, Offset(BinaryPrimitives.ReadUInt64LittleEndian(p[8..])), Offset(BinaryPrimitives.ReadUInt64LittleEndian(p[32..])));
                Notes(notes, files, threadPointers, used, ref processId, ref pageSize, ref kernelImage);
            }
        }

        // createdump writes only pages it could read, so all of its segments are whole; a kernel-written core also lists
        // memory it leaves out. createdump marks a range with the access of the page it starts in, and for the code a
        // thread runs that is the page before. So its segment without access is memory in use, which follows a page that
        // is only reserved, and what may be done with it is not known.
        if (whole)
        {
            loads = loads.ConvertAll(static l => l.Accessible ? l : (l.Range, Accessible: true, Protection: null));
        }

        // A kernel-written core also lists the reserved (no access) mappings, such as the gaps a shared library leaves
        // between its segments, which are file mappings too. The rest of a file mapping is committed and backed by
        // the file; a loaded segment outside every file mapping is private memory.
        // The runtime reserves more of the memory that it maps twice, for its code, than it uses, and up to .NET 8
        // createdump lists all of that as file mappings: no file holds what it did not write of them.
        AddressRanges reserved = whole
            ? AddressRanges.From(files.Where(static f => f.Name.StartsWith(DoubleMapped, StringComparison.Ordinal)).Select(static f => f.Range)).Subtract(AddressRanges.From(loads.Select(static l => l.Range)))
            : AddressRanges.From(loads.Where(static l => !l.Accessible).Select(static l => l.Range));
        AddressRanges mapped = AddressRanges.From(files.Select(static f => f.Range)).Subtract(reserved);
        var regions = new List<MapRegion>();
        int cursor = 0;
        loads.Sort(static (a, b) => a.Range.Start.CompareTo(b.Range.Start));
        foreach (var (range, accessible, protection) in loads)
        {
            foreach (AddressRange part in mapped.Outside(range, ref cursor))
            {
                regions.Add(new(part, accessible, RegionBacking.Private, part.Start, null, protection));
            }
        }

        // A file mapping's protection is that of the segment the core wrote for it.
        RegionProtection? SegmentProtection(ulong address)
        {
            int index = loads.FindLastIndex(l => l.Range.Start <= address);
            return index >= 0 && address < loads[index].Range.End ? loads[index].Protection : null;
        }

        cursor = 0;
        foreach (var (range, name) in files.OrderBy(static f => f.Range.Start))
        {
            foreach (AddressRange part in reserved.Outside(range, ref cursor))
            {
                regions.Add(new(part, Committed: true, RegionBacking.Mapped, range.Start, name, SegmentProtection(part.Start)));
            }
        }

        // A core in which every thread used no CPU at all records no times, as createdump writes them.
        Dictionary<uint, ThreadCpuTime>? times = null;
        if (processId is { } leader && used.Values.Any(static t => t > TimeSpan.Zero))
        {
            used.Remove(leader);
            times = used.ToDictionary(static t => t.Key, static t => new ThreadCpuTime(t.Value, Started: null));
        }

        return new DumpMemoryMap(MemoryMapKind.ElfCore, regions, savedRanges: null, threadPointers: threadPointers, pageSize: pageSize ?? DefaultPageSize, kernelImage: kernelImage, held: held, threadTimes: times, protectionIsOfRangeStart: whole);
    }

    /// <summary>What the flags of an ELF segment (<c>p_flags</c>) let code do: PF_X is 1, PF_W is 2 and PF_R is 4.</summary>
    internal static RegionProtection ElfProtection(uint flags) =>
        ((flags & 4) != 0 ? RegionProtection.Read : 0) | ((flags & 2) != 0 ? RegionProtection.Write : 0) | ((flags & 1) != 0 ? RegionProtection.Execute : 0);

    /// <summary>
    /// Reads NT_FILE (count, page size, count × (start, end, page offset), then count NUL-terminated names), each
    /// thread's NT_PRSTATUS, for its CPU time and, on x64, its thread pointer, NT_PRPSINFO, for the process's ID, and
    /// NT_AUXV, for the page size, if a valid one, and the kernel's shared object.
    /// </summary>
    private static void Notes(
        ReadOnlySpan<byte> notes,
        List<(AddressRange Range, string Name)> files,
        Dictionary<uint, ulong>? threadPointers,
        Dictionary<uint, TimeSpan> used,
        ref uint? processId,
        ref ulong? pageSize,
        ref ulong? kernelImage)
    {
        var reader = new ElfNoteReader(notes);
        while (reader.MoveNext())
        {
            ReadOnlySpan<byte> d = reader.Description;
            if (reader.Type == DumpFormat.NoteAuxiliaryVector)
            {
                for (int offset = 0; offset + 16 <= d.Length; offset += 16)
                {
                    ulong value = BinaryPrimitives.ReadUInt64LittleEndian(d[(offset + 8)..]);
                    switch (BinaryPrimitives.ReadUInt64LittleEndian(d[offset..]))
                    {
                        case DumpFormat.AuxiliaryPageSize when value is >= DefaultPageSize and <= MaxPageSize && ulong.IsPow2(value):
                            pageSize = value;
                            break;
                        case DumpFormat.AuxiliaryKernelImage when value != 0:
                            kernelImage = value;
                            break;
                    }
                }
            }
            else if (reader.Type == DumpFormat.NoteProcessStatus && d.Length >= StatusUserTime + 32)
            {
                uint thread = BinaryPrimitives.ReadUInt32LittleEndian(d[DumpFormat.StatusThreadId..]);
                if (Time(d[StatusUserTime..]) is { } user && Time(d[(StatusUserTime + 16)..]) is { } system)
                {
                    used[thread] = user + system;
                }

                if (threadPointers is not null && d.Length >= StatusThreadPointer + 8)
                {
                    threadPointers[thread] = BinaryPrimitives.ReadUInt64LittleEndian(d[StatusThreadPointer..]);
                }
            }
            else if (reader.Type == DumpFormat.NoteProcessInfo && d.Length >= ProcessInfoId + 4)
            {
                processId = BinaryPrimitives.ReadUInt32LittleEndian(d[ProcessInfoId..]);
            }
            else if (reader.Type == DumpFormat.NoteFile)
            {
                Require(d.Length >= 16);
                ulong count = BinaryPrimitives.ReadUInt64LittleEndian(d);
                Require(count <= (ulong)(d.Length - 16) / 24);
                ReadOnlySpan<byte> entries = d.Slice(16, (int)count * 24);
                ReadOnlySpan<byte> names = d[(16 + entries.Length)..];
                for (int offset = 0; offset < entries.Length; offset += 24)
                {
                    ulong start = BinaryPrimitives.ReadUInt64LittleEndian(entries[offset..]);
                    ulong end = BinaryPrimitives.ReadUInt64LittleEndian(entries[(offset + 8)..]);
                    int length = names.IndexOf((byte)0);
                    string name = Encoding.UTF8.GetString(length < 0 ? names : names[..length]);
                    names = length < 0 ? [] : names[(length + 1)..];
                    if (end > start)
                    {
                        files.Add((new(start, end), name));
                    }
                }
            }
        }

        Require(!reader.Damaged);

        // A timeval: 64-bit seconds, then microseconds; null when out of range, which leaves the thread's time unread.
        static TimeSpan? Time(ReadOnlySpan<byte> timeval)
        {
            long seconds = BinaryPrimitives.ReadInt64LittleEndian(timeval);
            long microseconds = BinaryPrimitives.ReadInt64LittleEndian(timeval[8..]);
            return seconds is >= 0 and < long.MaxValue / TimeSpan.TicksPerSecond / 2 && microseconds is >= 0 and < 1_000_000
                ? TimeSpan.FromTicks((seconds * TimeSpan.TicksPerSecond) + (microseconds * TimeSpan.TicksPerMicrosecond))
                : null;
        }
    }

    private static DumpMemoryMap MachO(SafeFileHandle file, ReadOnlySpan<byte> header)
    {
        byte[] commands = ReadBytes(file, DumpFormat.MachOHeaderSize, BinaryPrimitives.ReadUInt32LittleEndian(header[20..]));
        List<MachOSegment> segments = DumpFormat.MachOSegments(commands, BinaryPrimitives.ReadUInt32LittleEndian(header[16..])) ?? throw Damaged();
        var regions = new List<MapRegion>();
        var saved = new List<(ulong Start, ulong End)>();
        foreach (MachOSegment segment in segments)
        {
            // The part of a segment past filesize is not in the file.
            if (segment.Size > 0 && segment.Size <= ulong.MaxValue - segment.Address)
            {
                regions.Add(new(new(segment.Address, segment.Address + segment.Size), Committed: segment.InitialProtection != 0, RegionBacking.Private, segment.Address, null));
                if (Math.Min(segment.Size, segment.FileSize) is > 0 and var fileSize)
                {
                    saved.Add((segment.Address, segment.Address + fileSize));
                }
            }
        }

        ulong pageSize = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) == DumpFormat.MachOArm64 ? MachOArm64PageSize : DefaultPageSize;
        return new DumpMemoryMap(MemoryMapKind.MachOCore, regions, saved, pageSize: pageSize);
    }

    /// <summary>Sorts regions and clips those that overlap a region starting at a lower address, so no address is described twice.</summary>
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

    /// <summary>A file offset or size from the index, which a damaged index can set past what a file offset can hold.</summary>
    private static long Offset(ulong value)
    {
        Require(value <= long.MaxValue);
        return (long)value;
    }

    private static byte[] ReadBytes(SafeFileHandle file, long offset, long length)
    {
        Require(length is >= 0 and <= MaxIndexBytes && offset >= 0 && offset <= RandomAccess.GetLength(file) - length);
        byte[] buffer = new byte[length];
        Require(DumpFormat.TryRead(file, offset, buffer));
        return buffer;
    }

    private static void Require(bool condition)
    {
        if (!condition)
        {
            throw Damaged();
        }
    }

    private static InvalidDataException Damaged() => new("The dump's index is damaged.");
}
