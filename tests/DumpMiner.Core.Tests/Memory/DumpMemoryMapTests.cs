// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Text;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using static DumpMiner.Tests.TestSupport.DumpFiles;

namespace DumpMiner.Tests.Memory;

public sealed class DumpMemoryMapTests : IDisposable
{
    private readonly string _file = Path.GetTempFileName();

    public void Dispose() => File.Delete(_file);

    [Fact]
    public void A_minidump_holds_the_ranges_of_both_memory_lists()
    {
        Write(Minidump(
            (Type: 4u, Data: new byte[8]),
            (Type: 5u, Data: MemoryList((0x1000, 0x2000), (0x8000, 0x10))),
            (Type: 9u, Data: Memory64List((0x7f00_0000_0000, 0x10_0000), (0x7f00_0020_0000, 0x1000)))));

        Assert.Equal(
            [(0x1000UL, 0x3000UL), (0x8000UL, 0x8010UL), (0x7f00_0000_0000UL, 0x7f00_0010_0000UL), (0x7f00_0020_0000UL, 0x7f00_0020_1000UL)],
            DumpMemoryMap.Read(_file)?.SavedRanges);
    }

    [Fact]
    public void A_mach_o_core_holds_each_segment_up_to_its_file_size()
    {
        Write(MachO(
            Segment(address: 0x1_0000_0000, vmSize: 0x4000, fileSize: 0x1000),
            Segment(address: 0x2_0000_0000, vmSize: 0x4000, fileSize: 0),
            Command(cmd: 4, length: 16),
            Segment(address: 0x3_0000_0000, vmSize: 0x2000, fileSize: 0x2000)));

        Assert.Equal([(0x1_0000_0000UL, 0x1_0000_1000UL), (0x3_0000_0000UL, 0x3_0000_2000UL)], DumpMemoryMap.Read(_file)?.SavedRanges);
    }

    [Fact]
    public void Other_formats_have_no_map()
    {
        // A 32-bit ELF file.
        Write([0x7f, (byte)'E', (byte)'L', (byte)'F', 1, 1, .. new byte[58]]);

        Assert.Null(DumpMemoryMap.Read(_file));
    }

    [Fact]
    public void A_file_shorter_than_a_header_has_no_map()
    {
        Write([(byte)'M', (byte)'D', (byte)'M', (byte)'P']);

        Assert.Null(DumpMemoryMap.Read(_file));
    }

    [Fact]
    public void A_memory_list_that_claims_more_ranges_than_its_stream_holds_is_not_trusted()
    {
        byte[] list = Memory64List((0x1000, 0x1000));
        BitConverter.TryWriteBytes(list.AsSpan(0, 8), ulong.MaxValue / 2);
        Write(Minidump((Type: 9u, Data: list)));

        Assert.Null(DumpMemoryMap.Read(_file));
    }

    [Fact]
    public void A_stream_directory_past_the_end_of_the_file_is_not_trusted()
    {
        byte[] dump = Minidump((Type: 5u, Data: MemoryList((0x1000, 0x1000))));
        BitConverter.TryWriteBytes(dump.AsSpan(12, 4), 0x7fff_0000u);
        Write(dump);

        Assert.Null(DumpMemoryMap.Read(_file));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(4096)]
    public void A_mach_o_command_with_an_impossible_size_is_not_trusted(int length)
    {
        Write(MachO(Segment(address: 0x1000, vmSize: 0x1000, fileSize: 0x1000), Command(cmd: 4, length: 16, declared: length)));

        Assert.Null(DumpMemoryMap.Read(_file));
    }

    [Fact]
    public void A_mach_o_header_that_claims_more_commands_than_the_file_holds_is_not_trusted()
    {
        byte[] core = MachO(Segment(address: 0x1000, vmSize: 0x1000, fileSize: 0x1000));
        BitConverter.TryWriteBytes(core.AsSpan(20, 4), 0x10000u);
        Write(core);

        Assert.Null(DumpMemoryMap.Read(_file));
    }

    [Fact]
    public void A_minidump_without_the_memory_information_list_describes_only_what_it_saved()
    {
        Write(Minidump((Type: 5u, Data: MemoryList((0x1000, 0x2000)))));

        DumpMemoryMap map = DumpMemoryMap.Read(_file)!;

        Assert.Equal(MemoryMapKind.MinidumpSavedMemory, map.Source);
        Assert.False(map.KnowsReserved);
        MapRegion region = Assert.Single(map.Regions);
        Assert.Equal((new AddressRange(0x1000, 0x3000), true, RegionBacking.Unknown), (region.Range, region.Committed, region.Backing));
    }

    [Fact]
    public void The_memory_information_list_gives_each_region_its_state_and_type()
    {
        const uint Commit = 0x1000, Reserve = 0x2000, Free = 0x1_0000;
        const uint Private = 0x2_0000, Mapped = 0x4_0000, Image = 0x100_0000;
        Write(Minidump(
            (Type: 9u, Data: Memory64List((0x1_0000, 0x1000))),
            (Type: 16u, Data: MemoryInfoList(
                (Start: 0x1_0000, AllocationBase: 0x1_0000, Size: 0x1000, State: Commit, Type: Private),
                (Start: 0x1_1000, AllocationBase: 0x1_0000, Size: 0x3000, State: Reserve, Type: Private),
                (Start: 0x2_0000, AllocationBase: 0x2_0000, Size: 0x1_0000, State: Free, Type: 0),
                (Start: 0x4_0000, AllocationBase: 0x4_0000, Size: 0x2000, State: Commit, Type: Image),
                (Start: 0x6_0000, AllocationBase: 0x6_0000, Size: 0x1000, State: Commit, Type: Mapped)))));

        DumpMemoryMap map = DumpMemoryMap.Read(_file)!;

        Assert.Equal(MemoryMapKind.MinidumpMemoryInfo, map.Source);
        Assert.True(map.KnowsReserved);
        Assert.Equal(
            [
                new MapRegion(new(0x1_0000, 0x1_1000), true, RegionBacking.Private, 0x1_0000, null, RegionProtection.Read | RegionProtection.Write),
                new MapRegion(new(0x1_1000, 0x1_4000), false, RegionBacking.Private, 0x1_0000, null),
                new MapRegion(new(0x4_0000, 0x4_2000), true, RegionBacking.Image, 0x4_0000, null, RegionProtection.Read | RegionProtection.Write),
                new MapRegion(new(0x6_0000, 0x6_1000), true, RegionBacking.Mapped, 0x6_0000, null, RegionProtection.Read | RegionProtection.Write),
            ],
            map.Regions);
        Assert.Equal([(0x1_0000UL, 0x1_1000UL)], map.SavedRanges);
    }

    [Fact]
    public void Version_1_process_counters_give_private_usage_and_working_set()
    {
        byte[] counters = new byte[0x50];
        BitConverter.TryWriteBytes(counters.AsSpan(0), (ushort)1);
        BitConverter.TryWriteBytes(counters.AsSpan(0x10), 0x2000UL);
        BitConverter.TryWriteBytes(counters.AsSpan(0x48), 0x3000UL);
        Write(Minidump((Type: 22u, Data: counters)));

        Assert.Equal(new ProcessMemoryCounters(0x3000, 0x2000, null), DumpMemoryMap.Read(_file)!.Counters);
    }

    [Theory]
    [InlineData(7, 0x3000UL, 0x2000UL, 0x9000UL)]
    [InlineData(1, null, 0x2000UL, null)]
    [InlineData(4, 0x3000UL, null, null)]
    public void Version_2_process_counters_give_the_groups_their_flags_name(ushort flags, ulong? privateBytes, ulong? workingSet, ulong? virtualBytes)
    {
        byte[] counters = new byte[0x60];
        BitConverter.TryWriteBytes(counters.AsSpan(0), (ushort)2);
        BitConverter.TryWriteBytes(counters.AsSpan(2), flags);
        BitConverter.TryWriteBytes(counters.AsSpan(0x10), 0x2000UL);
        BitConverter.TryWriteBytes(counters.AsSpan(0x50), 0x9000UL);
        BitConverter.TryWriteBytes(counters.AsSpan(0x58), 0x3000UL);
        Write(Minidump((Type: 22u, Data: counters)));

        Assert.Equal(new ProcessMemoryCounters(privateBytes, workingSet, virtualBytes), DumpMemoryMap.Read(_file)!.Counters);
    }

    [Fact]
    public void An_elf_core_splits_its_segments_at_the_files_it_maps()
    {
        Write(ElfCore(
            loads:
            [
                (Start: 0x1_0000, Size: 0x4000, Flags: 6, FileSize: 0x4000),
                (Start: 0x2_0000, Size: 0x2000, Flags: 0, FileSize: 0),
                (Start: 0x3_0000, Size: 0x1000, Flags: 5, FileSize: 0x1000),
            ],
            [
                Status(threadId: 77, threadPointer: 0x1_3f00),
                Note(0x4649_4C45, FileNote((Start: 0x1_1000, End: 0x1_2000, Name: "/data/a.bin"), (Start: 0x3_0000, End: 0x3_1000, Name: "/lib/b.so"))),
            ]));

        DumpMemoryMap map = DumpMemoryMap.Read(_file)!;

        Assert.Equal(MemoryMapKind.ElfCore, map.Source);
        Assert.Null(map.SavedRanges);
        Assert.Equal(
            [
                new MapRegion(new(0x1_0000, 0x1_1000), true, RegionBacking.Private, 0x1_0000, null, RegionProtection.Read | RegionProtection.Write),
                new MapRegion(new(0x1_1000, 0x1_2000), true, RegionBacking.Mapped, 0x1_1000, "/data/a.bin", RegionProtection.Read | RegionProtection.Write),
                new MapRegion(new(0x1_2000, 0x1_4000), true, RegionBacking.Private, 0x1_2000, null, RegionProtection.Read | RegionProtection.Write),
                new MapRegion(new(0x2_0000, 0x2_2000), false, RegionBacking.Private, 0x2_0000, null, RegionProtection.None),
                new MapRegion(new(0x3_0000, 0x3_1000), true, RegionBacking.Mapped, 0x3_0000, "/lib/b.so", RegionProtection.Read | RegionProtection.Execute),
            ],
            map.Regions);
        Assert.Equal(0x1_3f00UL, map.ThreadPointers[77]);
    }

    [Fact]
    public void The_thread_information_list_gives_each_thread_its_cpu_time_and_start()
    {
        var started = new DateTimeOffset(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);
        Write(Minidump((Type: 17u, Data: ThreadInfoList(
            (Id: 10, Flags: 0, Created: started.ToFileTime(), Kernel: TimeSpan.FromSeconds(2), User: TimeSpan.FromSeconds(8)),
            (Id: 11, Flags: 1, Created: started.ToFileTime(), Kernel: TimeSpan.FromSeconds(1), User: TimeSpan.FromSeconds(1)),
            (Id: 12, Flags: 8, Created: started.ToFileTime(), Kernel: TimeSpan.FromSeconds(1), User: TimeSpan.FromSeconds(1)),
            (Id: 13, Flags: 0, Created: 0, Kernel: TimeSpan.Zero, User: TimeSpan.FromMilliseconds(5))))));

        DumpMemoryMap map = DumpMemoryMap.Read(_file)!;

        Assert.Equal(
            [(10u, new ThreadCpuTime(TimeSpan.FromSeconds(10), started)), (13u, new ThreadCpuTime(TimeSpan.FromMilliseconds(5), null))],
            map.ThreadTimes.OrderBy(static t => t.Key).Select(static t => (t.Key, t.Value)));
    }

    [Theory]
    [InlineData(12u, 64u, 9u)]
    [InlineData(12u, 40u, 1u)]
    [InlineData(4u, 64u, 1u)]
    public void A_damaged_thread_information_list_gives_no_times_but_keeps_the_map(uint headerBytes, uint entryBytes, uint count)
    {
        byte[] list = ThreadInfoList((Id: 10, Flags: 0, Created: 1, Kernel: TimeSpan.FromSeconds(2), User: TimeSpan.FromSeconds(8)));
        BitConverter.TryWriteBytes(list.AsSpan(0), headerBytes);
        BitConverter.TryWriteBytes(list.AsSpan(4), entryBytes);
        BitConverter.TryWriteBytes(list.AsSpan(8), count);
        Write(Minidump((Type: 5u, Data: MemoryList((0x1000, 0x1000))), (Type: 17u, Data: list)));

        DumpMemoryMap map = DumpMemoryMap.Read(_file)!;

        Assert.Empty(map.ThreadTimes);
        Assert.Equal([(0x1000UL, 0x2000UL)], map.SavedRanges);
    }

    [Fact]
    public void An_elf_core_gives_each_thread_but_the_main_one_its_cpu_time()
    {
        Write(ElfCore(
            [(Start: 0x1000, Size: 0x1000, Flags: 4)],
            ProcessInfo(processId: 100),
            Status(threadId: 100, userTime: TimeSpan.FromSeconds(30)),
            Status(threadId: 101, userTime: TimeSpan.FromSeconds(12.5), systemTime: TimeSpan.FromMilliseconds(250)),
            Status(threadId: 102)));

        DumpMemoryMap map = DumpMemoryMap.Read(_file)!;

        Assert.Equal(
            [(101u, new ThreadCpuTime(TimeSpan.FromSeconds(12.75), null)), (102u, new ThreadCpuTime(TimeSpan.Zero, null))],
            map.ThreadTimes.OrderBy(static t => t.Key).Select(static t => (t.Key, t.Value)));
    }

    [Fact]
    public void An_elf_core_whose_threads_all_used_no_cpu_records_no_times()
    {
        // As createdump writes a core.
        Write(ElfCore([(Start: 0x1000, Size: 0x1000, Flags: 4)], ProcessInfo(processId: 100), Status(threadId: 100), Status(threadId: 101)));

        Assert.Empty(DumpMemoryMap.Read(_file)!.ThreadTimes);
    }

    [Fact]
    public void An_elf_core_without_the_process_id_records_no_times()
    {
        Write(ElfCore([(Start: 0x1000, Size: 0x1000, Flags: 4)], Status(threadId: 100, userTime: TimeSpan.FromSeconds(3)), Status(threadId: 101, userTime: TimeSpan.FromSeconds(2))));

        Assert.Empty(DumpMemoryMap.Read(_file)!.ThreadTimes);
    }

    [Fact]
    public void A_thread_status_with_an_impossible_time_leaves_that_thread_out()
    {
        byte[] damaged = Status(threadId: 101, userTime: TimeSpan.FromSeconds(1));
        BitConverter.TryWriteBytes(damaged.AsSpan(20 + 56), 2_000_000L);
        Write(ElfCore(
            [(Start: 0x1000, Size: 0x1000, Flags: 4)],
            ProcessInfo(processId: 100),
            Status(threadId: 100, userTime: TimeSpan.FromSeconds(3)),
            damaged,
            Status(threadId: 102, userTime: TimeSpan.FromSeconds(2))));

        DumpMemoryMap map = DumpMemoryMap.Read(_file)!;

        Assert.Equal([102u], map.ThreadTimes.Keys);
        Assert.Single(map.Regions);
    }

    [Fact]
    public void An_elf_core_with_a_damaged_note_has_no_map()
    {
        byte[] note = Note(0x4649_4C45, FileNote((Start: 0x1000, End: 0x2000, Name: "/a")));
        BitConverter.TryWriteBytes(note.AsSpan(4), 0x7fff_0000u);
        Write(ElfCore([(Start: 0x1000, Size: 0x1000, Flags: 4)], note));

        Assert.Null(DumpMemoryMap.Read(_file));
    }

    [Theory]
    [InlineData(MachOArm64, 0x4000UL)]
    [InlineData(MachOX64, 0x1000UL)]
    public void A_mach_o_core_has_the_page_size_of_its_architecture(uint cpu, ulong pageSize)
    {
        Write(MachO(cpu, fileType: 4, flags: 0, Segment(address: 0x1_0000_0000, vmSize: 0x4000, fileSize: 0x4000)));

        Assert.Equal(pageSize, DumpMemoryMap.Read(_file)!.PageSize);
    }

    [Theory]
    [InlineData(0x10000UL, 0x10000UL)]
    [InlineData(0x1234UL, 0x1000UL)]
    [InlineData(0x10_0000UL, 0x1000UL)]
    [InlineData(null, 0x1000UL)]
    public void An_elf_core_has_the_page_size_its_auxiliary_vector_records(ulong? recorded, ulong pageSize)
    {
        // Pairs of type and value: AT_PHDR, then AT_PAGESZ when recorded, then AT_NULL.
        ulong[] vector = recorded is { } size ? [3, 0x40_0000, 6, size, 0, 0] : [3, 0x40_0000, 0, 0];
        Write(ElfCore([(Start: 0x1000, Size: 0x1000, Flags: 4)], Note(6, MemoryMarshal.AsBytes(vector.AsSpan()).ToArray())));

        Assert.Equal(pageSize, DumpMemoryMap.Read(_file)!.PageSize);
    }

    [Theory]
    [InlineData(0x7ffd_1234_5000UL, 0x7ffd_1234_5000UL)]
    [InlineData(0UL, null)]
    [InlineData(null, null)]
    public void An_elf_core_says_where_the_kernel_mapped_its_shared_object(ulong? recorded, ulong? expected)
    {
        // Pairs of type and value: AT_SYSINFO_EHDR when recorded, then AT_PAGESZ, then AT_NULL.
        ulong[] vector = recorded is { } image ? [33, image, 6, 0x1000, 0, 0] : [6, 0x1000, 0, 0];
        Write(ElfCore([(Start: 0x1000, Size: 0x1000, Flags: 4)], Note(6, MemoryMarshal.AsBytes(vector.AsSpan()).ToArray())));

        Assert.Equal(expected, DumpMemoryMap.Read(_file)!.KernelImage);
    }

    [Fact]
    public void Every_note_segment_of_an_elf_core_is_read()
    {
        ulong[] vector = [6, 0x4000, 0, 0];
        Write(ElfCore(
            [(Start: 0x10_0000, Size: 0x2000, Flags: 5, FileSize: 0x2000)],
            [Note(6, MemoryMarshal.AsBytes(vector.AsSpan()).ToArray()), Note(0x4649_4C45, FileNote((0x10_0000, 0x10_2000, "/usr/lib/libc.so.6")))]));

        DumpMemoryMap map = DumpMemoryMap.Read(_file)!;

        Assert.Equal(0x4000UL, map.PageSize);
        Assert.Equal(RegionBacking.Mapped, Assert.Single(map.Regions).Backing);
    }

    [Fact]
    public void An_elf_core_holds_each_loaded_segment_up_to_its_file_size()
    {
        Write(ElfCore([(Start: 0x10_0000, Size: 0x4000, Flags: 6, FileSize: 0x1000), (Start: 0x20_0000, Size: 0x2000, Flags: 0, FileSize: 0)], []));

        Assert.Equal([new AddressRange(0x10_0000, 0x10_1000)], DumpMemoryMap.Read(_file)!.Held.Ranges);
    }

    // createdump wrote the page of code a thread ran, with the access of the page before it, which was only reserved.
    [Fact]
    public void A_segment_without_access_in_a_core_that_holds_every_segment_whole_is_memory_in_use()
    {
        Write(ElfCore([(Start: 0x1_0000, Size: 0x1000, Flags: 5), (Start: 0x2_1000, Size: 0x1000, Flags: 0)]));

        Assert.Equal(
            [
                new MapRegion(new(0x1_0000, 0x1_1000), true, RegionBacking.Private, 0x1_0000, null, RegionProtection.Read | RegionProtection.Execute),
                new MapRegion(new(0x2_1000, 0x2_2000), true, RegionBacking.Private, 0x2_1000, null, Protection: null),
            ],
            DumpMemoryMap.Read(_file)!.Regions);
    }

    // createdump gives the pages it copies together the protection of the first; the kernel gives each mapping its own.
    [Theory]
    [InlineData(0x1000, true)]
    [InlineData(0, false)]
    public void Only_a_core_that_holds_every_segment_whole_can_give_a_page_the_protection_of_another(ulong secondHeld, bool ofRangeStart)
    {
        Write(ElfCore([(Start: 0x1_0000, Size: 0x1000, Flags: 5, FileSize: 0x1000), (Start: 0x2_0000, Size: 0x1000, Flags: 4, FileSize: secondHeld)], []));

        Assert.Equal(ofRangeStart, DumpMemoryMap.Read(_file)!.ProtectionIsOfRangeStart);
    }

    [Fact]
    public void The_load_commands_of_a_mach_o_file_give_its_segments_by_name()
    {
        byte[] commands = [.. Segment(address: 0, vmSize: 0x1_0000_0000, fileSize: 0, name: "__PAGEZERO", maxProtection: 0),
            .. Command(cmd: 4, length: 16),
            .. Segment(address: 0x1_0000_0000, vmSize: 0x8000, fileSize: 0x8000, protection: 5, name: "__TEXT", fileOffset: 0x2000)];

        List<MachOSegment>? segments = DumpFormat.MachOSegments(commands, 3);

        Assert.Equal(
            [new("__PAGEZERO", 0, 0x1_0000_0000, 0, 0, 0, 1), new("__TEXT", 0x1_0000_0000, 0x8000, 0x2000, 0x8000, 7, 5)],
            segments);
        Assert.Null(DumpFormat.MachOSegments(commands, 4));
        Assert.Null(DumpFormat.MachOSegments(commands.AsSpan(0, 100), 3));
    }

    [Fact]
    public void A_mach_o_segment_without_access_is_reserved()
    {
        Write(MachO(
            Segment(address: 0x1_0000_0000, vmSize: 0x4000, fileSize: 0x1000, protection: 3),
            Segment(address: 0x2_0000_0000, vmSize: 0x4000, fileSize: 0, protection: 0)));

        DumpMemoryMap map = DumpMemoryMap.Read(_file)!;

        Assert.Equal(MemoryMapKind.MachOCore, map.Source);
        Assert.Equal([true, false], map.Regions.Select(r => r.Committed));
        Assert.Equal([0x4000UL, 0x4000UL], map.Regions.Select(r => r.Range.Length));
    }

    [Theory]
    [InlineData(16u, 40u)]
    [InlineData(0x1000u, 48u)]
    [InlineData(8u, 48u)]
    public void A_damaged_memory_information_list_leaves_only_the_saved_memory(uint headerBytes, uint entryBytes)
    {
        byte[] info = MemoryInfoList((Start: 0x1_0000, AllocationBase: 0x1_0000, Size: 0x1000, State: 0x1000, Type: 0x2_0000));
        BitConverter.TryWriteBytes(info.AsSpan(0), headerBytes);
        BitConverter.TryWriteBytes(info.AsSpan(4), entryBytes);
        Write(Minidump((Type: 5u, Data: MemoryList((0x1000, 0x2000))), (Type: 16u, Data: info)));

        DumpMemoryMap map = DumpMemoryMap.Read(_file)!;

        Assert.Equal(MemoryMapKind.MinidumpSavedMemory, map.Source);
        Assert.Equal([new AddressRange(0x1000, 0x3000)], map.Regions.Select(static r => r.Range));
    }

    [Fact]
    public void Overlapping_regions_describe_each_address_once()
    {
        Write(Minidump((Type: 9u, Data: Memory64List((0x1000, 0x3000), (0x2000, 0x3000), (0x2000, 0x1000)))));

        Assert.Equal([new AddressRange(0x1000, 0x4000), new AddressRange(0x4000, 0x5000)], DumpMemoryMap.Read(_file)!.Regions.Select(static r => r.Range));
    }

    [Theory]
    [InlineData(0x7fff_ffff_ffff_ff00UL)]
    [InlineData(0x8000_0000_0000_0000UL)]
    [InlineData(ulong.MaxValue)]
    public void An_elf_program_header_table_past_the_end_of_the_file_is_not_trusted(ulong offset)
    {
        byte[] core = ElfCore([(Start: 0x1000, Size: 0x1000, Flags: 4)]);
        BitConverter.TryWriteBytes(core.AsSpan(32), offset);
        Write(core);

        Assert.Null(DumpMemoryMap.Read(_file));
    }

    [Fact]
    public void An_elf_core_with_more_program_headers_than_its_header_holds_takes_the_count_from_section_zero()
    {
        // PN_XNUM: e_phnum is 0xFFFF and section header 0's sh_info holds the count.
        byte[] core = ElfCore([(Start: 0x1000, Size: 0x1000, Flags: 6), (Start: 0x4000, Size: 0x2000, Flags: 4)]);
        byte[] section = new byte[64];
        BitConverter.TryWriteBytes(section.AsSpan(44), 3u);
        BitConverter.TryWriteBytes(core.AsSpan(40), (ulong)core.Length);
        BitConverter.TryWriteBytes(core.AsSpan(56), (ushort)0xFFFF);
        Write([.. core, .. section]);

        Assert.Equal([new AddressRange(0x1000, 0x2000), new AddressRange(0x4000, 0x6000)], DumpMemoryMap.Read(_file)!.Regions.Select(static r => r.Range));
    }

    [Fact]
    public void An_elf_file_note_that_claims_more_files_than_it_holds_is_not_trusted()
    {
        byte[] files = FileNote((Start: 0x1000, End: 0x2000, Name: "/a"));
        BitConverter.TryWriteBytes(files.AsSpan(0), 1_000_000UL);
        Write(ElfCore([(Start: 0x1000, Size: 0x1000, Flags: 4)], Note(0x4649_4C45, files)));

        Assert.Null(DumpMemoryMap.Read(_file));
    }

    [Fact]
    public void An_elf_note_segment_larger_than_an_index_can_be_is_not_trusted()
    {
        byte[] core = ElfCore([(Start: 0x1000, Size: 0x1000, Flags: 4)], Status(threadId: 1));

        // p_filesz of the PT_NOTE header, the first program header.
        BitConverter.TryWriteBytes(core.AsSpan(64 + 32), 1UL << 40);
        Write(core);

        Assert.Null(DumpMemoryMap.Read(_file));
    }

    [Fact]
    public void The_inaccessible_gaps_of_a_mapped_file_are_reserved()
    {
        // A shared library's mapping with a no-access gap between its segments, as the dynamic loader leaves it.
        Write(ElfCore(
            loads:
            [
                (Start: 0x1_0000, Size: 0x2000, Flags: 5, FileSize: 0x2000),
                (Start: 0x1_2000, Size: 0x3000, Flags: 0, FileSize: 0),
                (Start: 0x1_5000, Size: 0x1000, Flags: 6, FileSize: 0x1000),
            ],
            [Note(0x4649_4C45, FileNote((Start: 0x1_0000, End: 0x1_6000, Name: "/lib/c.so")))]));

        DumpMemoryMap map = DumpMemoryMap.Read(_file)!;

        Assert.Equal(
            [
                new MapRegion(new(0x1_0000, 0x1_2000), true, RegionBacking.Mapped, 0x1_0000, "/lib/c.so", RegionProtection.Read | RegionProtection.Execute),
                new MapRegion(new(0x1_2000, 0x1_5000), false, RegionBacking.Private, 0x1_2000, null, RegionProtection.None),
                new MapRegion(new(0x1_5000, 0x1_6000), true, RegionBacking.Mapped, 0x1_0000, "/lib/c.so", RegionProtection.Read | RegionProtection.Write),
            ],
            map.Regions);
    }

    private void Write(byte[] content) => File.WriteAllBytes(_file, content);

    private static byte[] MemoryList(params (ulong Start, uint Size)[] ranges)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((uint)ranges.Length);
        foreach (var (start, size) in ranges)
        {
            writer.Write(start);
            writer.Write(size);
            writer.Write(0u);
        }

        return stream.ToArray();
    }

    private static byte[] Memory64List(params (ulong Start, ulong Size)[] ranges)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((ulong)ranges.Length);
        writer.Write(0UL);
        foreach (var (start, size) in ranges)
        {
            writer.Write(start);
            writer.Write(size);
        }

        return stream.ToArray();
    }

    [Theory]
    // PAGE_* values, and what they allow as RegionProtection's bits: read 1, write 2, execute 4, guard 8.
    [InlineData(0x01u, 0)]
    [InlineData(0x02u, 1)]
    [InlineData(0x04u, 1 | 2)]
    [InlineData(0x08u, 1 | 2)]
    [InlineData(0x10u, 4)]
    [InlineData(0x20u, 1 | 4)]
    [InlineData(0x40u, 1 | 2 | 4)]
    [InlineData(0x104u, 1 | 2 | 8)]
    [InlineData(0x204u, 1 | 2)]
    public void A_windows_page_protection_says_what_the_memory_allows(uint protect, int expected) =>
        Assert.Equal((RegionProtection)expected, DumpMemoryMap.Protection(protect));

    [Fact]
    public void A_protection_that_is_not_a_windows_one_is_not_known() => Assert.Null(DumpMemoryMap.Protection(0));

    private static byte[] MemoryInfoList(params (ulong Start, ulong AllocationBase, ulong Size, uint State, uint Type)[] regions)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(16u);
        writer.Write(48u);
        writer.Write((ulong)regions.Length);
        foreach (var (start, allocationBase, size, state, type) in regions)
        {
            writer.Write(start);
            writer.Write(allocationBase);
            writer.Write(4u);
            writer.Write(0u);
            writer.Write(size);
            writer.Write(state);
            writer.Write(4u);
            writer.Write(type);
            writer.Write(0u);
        }

        return stream.ToArray();
    }

    private static byte[] FileNote(params (ulong Start, ulong End, string Name)[] files)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((ulong)files.Length);
        writer.Write(0x1000UL);
        foreach (var (start, end, _) in files)
        {
            writer.Write(start);
            writer.Write(end);
            writer.Write(0UL);
        }

        foreach (var (_, _, name) in files)
        {
            writer.Write(Encoding.UTF8.GetBytes(name));
            writer.Write((byte)0);
        }

        return stream.ToArray();
    }
}
