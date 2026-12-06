// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Tests.TestSupport;

/// <summary>Builds minimal dump files with just the structures that DumpMiner reads without ClrMD.</summary>
internal static class DumpFiles
{
    /// <summary>A minidump header and stream directory, followed by each stream's data.</summary>
    public static byte[] Minidump(params (uint Type, byte[] Data)[] streams)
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

    /// <summary>An x64 ELF core with one PT_NOTE segment holding <paramref name="notes"/>.</summary>
    public static byte[] ElfCore(params byte[][] notes) => ElfCore(Array.Empty<(ulong Start, ulong Size, uint Flags)>(), notes);

    /// <summary>An x64 ELF core with a PT_NOTE segment holding <paramref name="notes"/>, then a PT_LOAD for each load, which the file holds whole.</summary>
    public static byte[] ElfCore((ulong Start, ulong Size, uint Flags)[] loads, params byte[][] notes) =>
        ElfCore([.. loads.Select(static l => (l.Start, l.Size, l.Flags, l.Size))], [[.. notes.SelectMany(static n => n)]]);

    /// <summary>
    /// An x64 ELF core with a PT_NOTE segment for each of <paramref name="noteSegments"/>, then a PT_LOAD for each load,
    /// of which the file holds <c>FileSize</c> bytes.
    /// </summary>
    public static byte[] ElfCore((ulong Start, ulong Size, uint Flags, ulong FileSize)[] loads, byte[][] noteSegments)
    {
        const int HeaderSize = 64, EntrySize = 56;
        int headers = loads.Length + noteSegments.Length;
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
        ulong offset = (ulong)(HeaderSize + (EntrySize * headers));
        foreach (byte[] notes in noteSegments)
        {
            writer.Write(4u);
            writer.Write(0u);
            writer.Write(offset);
            writer.Write(0UL);
            writer.Write(0UL);
            writer.Write((ulong)notes.Length);
            writer.Write(0UL);
            writer.Write(4UL);
            offset += (ulong)notes.Length;
        }

        foreach (var (start, size, flags, fileSize) in loads)
        {
            writer.Write(1u);
            writer.Write(flags);
            writer.Write(0UL);
            writer.Write(start);
            writer.Write(0UL);
            writer.Write(fileSize);
            writer.Write(size);
            writer.Write(0x1000UL);
        }

        foreach (byte[] notes in noteSegments)
        {
            writer.Write(notes);
        }

        return stream.ToArray();
    }

    /// <summary>An ELF note named CORE.</summary>
    public static byte[] Note(uint type, byte[] description)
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

    /// <summary>
    /// An NT_PRSTATUS note of an x64 core: pr_cursig at 12, pr_pid (the thread ID) at 32, then user_regs_struct at
    /// 112, whose 22nd register is fs_base, the thread pointer.
    /// </summary>
    public static byte[] Status(uint threadId, short signal = 0, ulong threadPointer = 0)
    {
        byte[] status = new byte[336];
        BitConverter.TryWriteBytes(status.AsSpan(12), signal);
        BitConverter.TryWriteBytes(status.AsSpan(32), threadId);
        BitConverter.TryWriteBytes(status.AsSpan(112 + (21 * 8)), threadPointer);
        return Note(type: 1, status);
    }

    public const uint MachOArm64 = 0x0100_000C;
    public const uint MachOX64 = 0x0100_0007;

    /// <summary>A 64-bit Mach-O core of an arm64 process with <paramref name="commands"/> as its load commands.</summary>
    public static byte[] MachO(params byte[][] commands) => MachO(MachOArm64, fileType: 4, flags: 0, commands);

    /// <summary>A 64-bit Mach-O header of <paramref name="fileType"/>, followed by <paramref name="commands"/>.</summary>
    public static byte[] MachO(uint cpu, uint fileType, uint flags, params byte[][] commands)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0xFEEDFACFu);
        writer.Write(cpu);
        writer.Write(0u);
        writer.Write(fileType);
        writer.Write((uint)commands.Length);
        writer.Write((uint)commands.Sum(c => c.Length));
        writer.Write(flags);
        writer.Write(0u);
        foreach (byte[] command in commands)
        {
            writer.Write(command);
        }

        return stream.ToArray();
    }

    /// <summary>An LC_SEGMENT_64 load command.</summary>
    public static byte[] Segment(ulong address, ulong vmSize, ulong fileSize, uint protection = 1, string name = "", ulong fileOffset = 0, uint maxProtection = 7)
    {
        byte[] command = Command(cmd: 0x19, length: 72);
        System.Text.Encoding.ASCII.GetBytes(name).CopyTo(command.AsSpan(8, 16));
        BitConverter.TryWriteBytes(command.AsSpan(24), address);
        BitConverter.TryWriteBytes(command.AsSpan(32), vmSize);
        BitConverter.TryWriteBytes(command.AsSpan(40), fileOffset);
        BitConverter.TryWriteBytes(command.AsSpan(48), fileSize);
        BitConverter.TryWriteBytes(command.AsSpan(56), maxProtection);
        BitConverter.TryWriteBytes(command.AsSpan(60), protection);
        return command;
    }

    /// <summary>A load command of <paramref name="length"/> bytes that declares <paramref name="declared"/> bytes, or its length.</summary>
    public static byte[] Command(uint cmd, int length, int? declared = null)
    {
        byte[] command = new byte[length];
        BitConverter.TryWriteBytes(command.AsSpan(0), cmd);
        BitConverter.TryWriteBytes(command.AsSpan(4), (uint)(declared ?? length));
        return command;
    }
}
