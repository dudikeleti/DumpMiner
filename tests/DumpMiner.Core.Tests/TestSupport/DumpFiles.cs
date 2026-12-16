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
    /// An NT_PRSTATUS note of an x64 core: pr_cursig at 12, pr_pid (the thread ID) at 32, pr_utime and pr_stime at 48
    /// and 64, each a timeval of seconds and microseconds, then user_regs_struct at 112, whose 22nd register is fs_base,
    /// the thread pointer.
    /// </summary>
    public static byte[] Status(uint threadId, short signal = 0, ulong threadPointer = 0, TimeSpan userTime = default, TimeSpan systemTime = default)
    {
        byte[] status = new byte[336];
        BitConverter.TryWriteBytes(status.AsSpan(12), signal);
        BitConverter.TryWriteBytes(status.AsSpan(32), threadId);
        WriteTimeval(status.AsSpan(48), userTime);
        WriteTimeval(status.AsSpan(64), systemTime);
        BitConverter.TryWriteBytes(status.AsSpan(112 + (21 * 8)), threadPointer);
        return Note(type: 1, status);

        static void WriteTimeval(Span<byte> timeval, TimeSpan time)
        {
            BitConverter.TryWriteBytes(timeval, time.Ticks / TimeSpan.TicksPerSecond);
            BitConverter.TryWriteBytes(timeval[8..], time.Ticks % TimeSpan.TicksPerSecond / TimeSpan.TicksPerMicrosecond);
        }
    }

    /// <summary>An NT_PRPSINFO note of an x64 core, with pr_pid, the process ID, at 24.</summary>
    public static byte[] ProcessInfo(uint processId)
    {
        byte[] info = new byte[136];
        BitConverter.TryWriteBytes(info.AsSpan(24), processId);
        return Note(type: 3, info);
    }

    /// <summary>
    /// A MINIDUMP_THREAD_INFO_LIST stream: a 12-byte header, then 64-byte entries of the thread ID, flags, creation
    /// time at 16, kernel time at 32 and user time at 40.
    /// </summary>
    public static byte[] ThreadInfoList(params (uint Id, uint Flags, long Created, TimeSpan Kernel, TimeSpan User)[] threads)
    {
        byte[] list = new byte[12 + (64 * threads.Length)];
        BitConverter.TryWriteBytes(list.AsSpan(0), 12u);
        BitConverter.TryWriteBytes(list.AsSpan(4), 64u);
        BitConverter.TryWriteBytes(list.AsSpan(8), (uint)threads.Length);
        for (int i = 0; i < threads.Length; i++)
        {
            Span<byte> entry = list.AsSpan(12 + (64 * i), 64);
            BitConverter.TryWriteBytes(entry, threads[i].Id);
            BitConverter.TryWriteBytes(entry[4..], threads[i].Flags);
            BitConverter.TryWriteBytes(entry[16..], threads[i].Created);
            BitConverter.TryWriteBytes(entry[32..], threads[i].Kernel.Ticks);
            BitConverter.TryWriteBytes(entry[40..], threads[i].User.Ticks);
        }

        return list;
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

    /// <summary>
    /// A core as createdump writes it for a process on <paramref name="cpu"/>: <paramref name="threads"/> as its
    /// LC_THREAD commands, then a segment at <paramref name="listAddress"/> whose bytes, after the commands, list each
    /// thread's ID and stack pointer under <paramref name="signature"/>; <paramref name="lists"/> segments point at it.
    /// </summary>
    public static byte[] MachOCore(uint cpu, (uint Id, ulong StackPointer)[] list, byte[][] threads, ulong listAddress = 0x7FFF_FFF0_0000, string signature = "THREADINFO", int lists = 1)
    {
        byte[] payload = new byte[24 + (list.Length * 16)];
        System.Text.Encoding.ASCII.GetBytes(signature).CopyTo(payload, 0);
        BitConverter.TryWriteBytes(payload.AsSpan(20), (uint)list.Length);
        foreach (var (index, (id, stackPointer)) in list.Index())
        {
            BitConverter.TryWriteBytes(payload.AsSpan(24 + (index * 16)), id);
            BitConverter.TryWriteBytes(payload.AsSpan(32 + (index * 16)), stackPointer);
        }

        ulong at = (ulong)(32 + threads.Sum(static t => t.Length) + (72 * lists));
        byte[] segment = Segment(listAddress, (ulong)payload.Length, (ulong)payload.Length, fileOffset: at);
        return [.. MachO(cpu, fileType: 4, flags: 0, [.. threads, .. Enumerable.Repeat(segment, lists)]), .. payload];
    }

    /// <summary>
    /// An LC_THREAD command laid out as createdump's ThreadCommand structure on <paramref name="cpu"/>: the
    /// general-purpose registers, all zero but the stack pointer, the program counter, the status flags after them and
    /// the x64 code segment, then the floating-point state, which the compiler aligns to 16 bytes on arm64 and which is not all zero.
    /// </summary>
    public static byte[] MachOThread(uint cpu, ulong stackPointer, ulong programCounter)
    {
        (uint registers, int registerWords, uint floatingPoint, int floatingWords, int sp, int pc, int flags, int floatingAt, int size) =
            cpu == MachOX64 ? (4u, 42, 5u, 131, 56, 128, 136, 192, 720) : (6u, 68, 17u, 132, 248, 256, 264, 304, 832);
        byte[] command = Command(cmd: 4, length: size);
        command[16 + flags + 1] = 0x10;
        if (cpu == MachOX64)
        {
            command[16 + flags + 8] = 0x2B;
        }

        BitConverter.TryWriteBytes(command.AsSpan(8), registers);
        BitConverter.TryWriteBytes(command.AsSpan(12), (uint)registerWords);
        BitConverter.TryWriteBytes(command.AsSpan(16 + sp), stackPointer);
        BitConverter.TryWriteBytes(command.AsSpan(16 + pc), programCounter);
        BitConverter.TryWriteBytes(command.AsSpan(16 + (registerWords * 4)), floatingPoint);
        BitConverter.TryWriteBytes(command.AsSpan(20 + (registerWords * 4)), (uint)floatingWords);
        command[floatingAt + 32] = 0x80;
        return command;
    }

    /// <summary>An LC_THREAD command with <paramref name="states"/>, each its flavor, its size in 32-bit words, then its bytes.</summary>
    public static byte[] MachOThread(params (uint Flavor, byte[] State)[] states)
    {
        byte[] command = Command(cmd: 4, length: 8 + states.Sum(static s => 8 + s.State.Length));
        int at = 8;
        foreach ((uint flavor, byte[] state) in states)
        {
            BitConverter.TryWriteBytes(command.AsSpan(at), flavor);
            BitConverter.TryWriteBytes(command.AsSpan(at + 4), (uint)(state.Length / 4));
            state.CopyTo(command, at + 8);
            at += 8 + state.Length;
        }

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
