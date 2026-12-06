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
    public static byte[] ElfCore(params byte[][] notes) => ElfCore([], notes);

    /// <summary>An x64 ELF core with a PT_NOTE segment holding <paramref name="notes"/>, then a PT_LOAD for each load.</summary>
    public static byte[] ElfCore((ulong Start, ulong Size, uint Flags)[] loads, params byte[][] notes)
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
}
