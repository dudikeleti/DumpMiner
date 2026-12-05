// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;

namespace DumpMiner.Tests.Dumps;

public sealed class DumpFileRangesTests : IDisposable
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
            DumpFileRanges.Read(_file));
    }

    [Fact]
    public void A_mach_o_core_holds_each_segment_up_to_its_file_size()
    {
        Write(MachO(
            Segment(address: 0x1_0000_0000, vmSize: 0x4000, fileSize: 0x1000),
            Segment(address: 0x2_0000_0000, vmSize: 0x4000, fileSize: 0),
            Command(cmd: 4, length: 16),
            Segment(address: 0x3_0000_0000, vmSize: 0x2000, fileSize: 0x2000)));

        Assert.Equal([(0x1_0000_0000UL, 0x1_0000_1000UL), (0x3_0000_0000UL, 0x3_0000_2000UL)], DumpFileRanges.Read(_file));
    }

    [Fact]
    public void Other_formats_have_no_ranges()
    {
        Write([0x7f, (byte)'E', (byte)'L', (byte)'F', .. new byte[60]]);

        Assert.Null(DumpFileRanges.Read(_file));
    }

    [Fact]
    public void A_file_shorter_than_a_header_has_no_ranges()
    {
        Write([(byte)'M', (byte)'D', (byte)'M', (byte)'P']);

        Assert.Null(DumpFileRanges.Read(_file));
    }

    [Fact]
    public void A_memory_list_that_claims_more_ranges_than_its_stream_holds_is_not_trusted()
    {
        byte[] list = Memory64List((0x1000, 0x1000));
        BitConverter.TryWriteBytes(list.AsSpan(0, 8), ulong.MaxValue / 2);
        Write(Minidump((Type: 9u, Data: list)));

        Assert.Null(DumpFileRanges.Read(_file));
    }

    [Fact]
    public void A_stream_directory_past_the_end_of_the_file_is_not_trusted()
    {
        byte[] dump = Minidump((Type: 5u, Data: MemoryList((0x1000, 0x1000))));
        BitConverter.TryWriteBytes(dump.AsSpan(12, 4), 0x7fff_0000u);
        Write(dump);

        Assert.Null(DumpFileRanges.Read(_file));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(4096)]
    public void A_mach_o_command_with_an_impossible_size_is_not_trusted(int length)
    {
        Write(MachO(Segment(address: 0x1000, vmSize: 0x1000, fileSize: 0x1000), Command(cmd: 4, length: 16, declared: length)));

        Assert.Null(DumpFileRanges.Read(_file));
    }

    [Fact]
    public void A_mach_o_header_that_claims_more_commands_than_the_file_holds_is_not_trusted()
    {
        byte[] core = MachO(Segment(address: 0x1000, vmSize: 0x1000, fileSize: 0x1000));
        BitConverter.TryWriteBytes(core.AsSpan(20, 4), 0x10000u);
        Write(core);

        Assert.Null(DumpFileRanges.Read(_file));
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

    private static byte[] Segment(ulong address, ulong vmSize, ulong fileSize)
    {
        byte[] command = Command(cmd: 0x19, length: 72);
        BitConverter.TryWriteBytes(command.AsSpan(24), address);
        BitConverter.TryWriteBytes(command.AsSpan(32), vmSize);
        BitConverter.TryWriteBytes(command.AsSpan(48), fileSize);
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
