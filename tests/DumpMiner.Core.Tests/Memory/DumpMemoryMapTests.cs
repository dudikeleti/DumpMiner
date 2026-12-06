// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Memory;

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

        Assert.Equal(MemoryMapSource.MinidumpSavedMemory, map.Source);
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

        Assert.Equal(MemoryMapSource.MinidumpMemoryInfo, map.Source);
        Assert.True(map.KnowsReserved);
        Assert.Equal(
            [
                new MapRegion(new(0x1_0000, 0x1_1000), true, RegionBacking.Private, 0x1_0000, null),
                new MapRegion(new(0x1_1000, 0x1_4000), false, RegionBacking.Private, 0x1_0000, null),
                new MapRegion(new(0x4_0000, 0x4_2000), true, RegionBacking.Image, 0x4_0000, null),
                new MapRegion(new(0x6_0000, 0x6_1000), true, RegionBacking.Mapped, 0x6_0000, null),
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

        Assert.Equal(new DumpProcessCounters(0x3000, 0x2000, null), DumpMemoryMap.Read(_file)!.Counters);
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

        Assert.Equal(new DumpProcessCounters(privateBytes, workingSet, virtualBytes), DumpMemoryMap.Read(_file)!.Counters);
    }

    [Fact]
    public void An_elf_core_splits_its_segments_at_the_files_it_maps()
    {
        Write(ElfCore(
            loads:
            [
                (Start: 0x1_0000, Size: 0x4000, Flags: 6),
                (Start: 0x2_0000, Size: 0x2000, Flags: 0),
                (Start: 0x3_0000, Size: 0x1000, Flags: 5),
            ],
            Note(1, Status(threadId: 77, fsBase: 0x1_3f00)),
            Note(0x4649_4C45, FileNote((Start: 0x1_1000, End: 0x1_2000, Name: "/data/a.bin"), (Start: 0x3_0000, End: 0x3_1000, Name: "/lib/b.so")))));

        DumpMemoryMap map = DumpMemoryMap.Read(_file)!;

        Assert.Equal(MemoryMapSource.ElfCore, map.Source);
        Assert.Null(map.SavedRanges);
        Assert.Equal(
            [
                new MapRegion(new(0x1_0000, 0x1_1000), true, RegionBacking.Private, 0x1_0000, null),
                new MapRegion(new(0x1_1000, 0x1_2000), true, RegionBacking.Mapped, 0x1_1000, "/data/a.bin"),
                new MapRegion(new(0x1_2000, 0x1_4000), true, RegionBacking.Private, 0x1_2000, null),
                new MapRegion(new(0x2_0000, 0x2_2000), false, RegionBacking.Private, 0x2_0000, null),
                new MapRegion(new(0x3_0000, 0x3_1000), true, RegionBacking.Mapped, 0x3_0000, "/lib/b.so"),
            ],
            map.Regions);
        Assert.Equal(0x1_3f00UL, map.ThreadPointers[77]);
    }

    [Fact]
    public void An_elf_core_with_a_damaged_note_has_no_map()
    {
        byte[] note = Note(0x4649_4C45, FileNote((Start: 0x1000, End: 0x2000, Name: "/a")));
        BitConverter.TryWriteBytes(note.AsSpan(4), 0x7fff_0000u);
        Write(ElfCore([(Start: 0x1000, Size: 0x1000, Flags: 4)], note));

        Assert.Null(DumpMemoryMap.Read(_file));
    }

    [Fact]
    public void A_mach_o_segment_without_access_is_reserved()
    {
        Write(MachO(
            Segment(address: 0x1_0000_0000, vmSize: 0x4000, fileSize: 0x1000, protection: 3),
            Segment(address: 0x2_0000_0000, vmSize: 0x4000, fileSize: 0, protection: 0)));

        DumpMemoryMap map = DumpMemoryMap.Read(_file)!;

        Assert.Equal(MemoryMapSource.MachOCore, map.Source);
        Assert.Equal([true, false], map.Regions.Select(r => r.Committed));
        Assert.Equal([0x4000UL, 0x4000UL], map.Regions.Select(r => r.Range.Length));
    }

    private void Write(byte[] content) => File.WriteAllBytes(_file, content);

    private static byte[] Minidump(params (uint Type, byte[] Data)[] streams)
    {
        const int HeaderSize = 32;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0x504D444Du);
        writer.Write(0xA793u);
        writer.Write((uint)streams.Length);
        writer.Write((uint)HeaderSize);
        writer.Write(new byte[HeaderSize - 16]);
        uint rva = (uint)(HeaderSize + (12 * streams.Length));
        foreach (var (type, data) in streams)
        {
            writer.Write(type);
            writer.Write((uint)data.Length);
            writer.Write(rva);
            rva += (uint)data.Length;
        }

        foreach (var (_, data) in streams)
        {
            writer.Write(data);
        }

        return stream.ToArray();
    }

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

    /// <summary>An x64 ELF core with a PT_LOAD for each load and one PT_NOTE holding <paramref name="notes"/>.</summary>
    private static byte[] ElfCore((ulong Start, ulong Size, uint Flags)[] loads, params byte[][] notes)
    {
        const int HeaderSize = 64, EntrySize = 56;
        int headers = loads.Length + 1;
        byte[] noteBytes = [.. notes.SelectMany(static n => n)];
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write([0x7f, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        writer.Write((ushort)4);
        writer.Write((ushort)62);
        writer.Write(1u);
        writer.Write(0UL);
        writer.Write((ulong)HeaderSize);
        writer.Write(0UL);
        writer.Write(0u);
        writer.Write((ushort)HeaderSize);
        writer.Write((ushort)EntrySize);
        writer.Write((ushort)headers);
        writer.Write((ushort)64);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write(4u);
        writer.Write(0u);
        writer.Write((ulong)(HeaderSize + (EntrySize * headers)));
        writer.Write(0UL);
        writer.Write(0UL);
        writer.Write((ulong)noteBytes.Length);
        writer.Write(0UL);
        writer.Write(4UL);
        foreach (var (start, size, flags) in loads)
        {
            writer.Write(1u);
            writer.Write(flags);
            writer.Write(0UL);
            writer.Write(start);
            writer.Write(0UL);
            writer.Write(0UL);
            writer.Write(size);
            writer.Write(0x1000UL);
        }

        writer.Write(noteBytes);
        return stream.ToArray();
    }

    private static byte[] Note(uint type, byte[] description)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(5u);
        writer.Write((uint)description.Length);
        writer.Write(type);
        writer.Write("CORE\0\0\0\0"u8);
        writer.Write(description);
        writer.Write(new byte[(4 - (description.Length % 4)) % 4]);
        return stream.ToArray();
    }

    /// <summary>elf_prstatus on x64: the thread ID at 32, then user_regs_struct at 112, whose 22nd register is fs_base.</summary>
    private static byte[] Status(uint threadId, ulong fsBase)
    {
        byte[] status = new byte[336];
        BitConverter.TryWriteBytes(status.AsSpan(32), threadId);
        BitConverter.TryWriteBytes(status.AsSpan(112 + (21 * 8)), fsBase);
        return status;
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

    private static byte[] MachO(params byte[][] commands)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0xFEEDFACFu);
        writer.Write(0x0100000Cu);
        writer.Write(0u);
        writer.Write(4u);
        writer.Write((uint)commands.Length);
        writer.Write((uint)commands.Sum(c => c.Length));
        writer.Write(0u);
        writer.Write(0u);
        foreach (byte[] command in commands)
        {
            writer.Write(command);
        }

        return stream.ToArray();
    }

    private static byte[] Segment(ulong address, ulong vmSize, ulong fileSize, uint protection = 1)
    {
        byte[] command = Command(cmd: 0x19, length: 72);
        BitConverter.TryWriteBytes(command.AsSpan(24), address);
        BitConverter.TryWriteBytes(command.AsSpan(32), vmSize);
        BitConverter.TryWriteBytes(command.AsSpan(48), fileSize);
        BitConverter.TryWriteBytes(command.AsSpan(60), protection);
        return command;
    }

    private static byte[] Command(uint cmd, int length, int? declared = null)
    {
        byte[] command = new byte[length];
        BitConverter.TryWriteBytes(command.AsSpan(0), cmd);
        BitConverter.TryWriteBytes(command.AsSpan(4), (uint)(declared ?? length));
        return command;
    }
}
