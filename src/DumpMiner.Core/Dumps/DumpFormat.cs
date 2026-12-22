// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DumpMiner.Dumps;

/// <summary>Constants of the dump file formats DumpMiner reads without ClrMD.</summary>
internal static class DumpFormat
{
    public const uint MinidumpSignature = 0x504D_444D; // "MDMP"
    public const uint ElfMagic = 0x464C_457F; // "\x7FELF"
    public const uint MachOMagic64 = 0xFEED_FACF;

    /// <summary>Mach-O file type of a core.</summary>
    public const uint MachOCore = 4;

    /// <summary>LC_SEGMENT_64.</summary>
    public const uint MachOSegment64 = 0x19;

    /// <summary>LC_THREAD: a thread's registers.</summary>
    public const uint MachOThread = 0x4;

    /// <summary>Size of a mach_header_64, which the load commands follow.</summary>
    public const int MachOHeaderSize = 32;

    /// <summary>CPU_TYPE_ARM64, whose pages on macOS are 16 KiB.</summary>
    public const uint MachOArm64 = 0x0100_000C;

    /// <summary>CPU_TYPE_X86_64.</summary>
    public const uint MachOX64 = 0x0100_0007;

    /// <summary>ELF e_type of a core.</summary>
    public const ushort ElfCore = 4;

    /// <summary>Size of an Elf64_Phdr.</summary>
    public const int ElfProgramHeaderSize = 56;

    public const uint ElfLoad = 1;
    public const uint ElfNote = 4;

    /// <summary>NT_PRSTATUS: elf_prstatus, one per thread.</summary>
    public const uint NoteProcessStatus = 1;

    /// <summary>NT_PRPSINFO: elf_prpsinfo, the process's ID and command line.</summary>
    public const uint NoteProcessInfo = 3;

    /// <summary>NT_FILE: the mapped files.</summary>
    public const uint NoteFile = 0x4649_4C45;

    /// <summary>NT_SIGINFO: the siginfo_t of the signal that ended the process.</summary>
    public const uint NoteSignalInfo = 0x5349_4749;

    /// <summary>NT_AUXV: the auxiliary vector the kernel passed the process, pairs of 64-bit type and value.</summary>
    public const uint NoteAuxiliaryVector = 6;

    /// <summary>AT_PAGESZ: the page size, in the auxiliary vector.</summary>
    public const ulong AuxiliaryPageSize = 6;

    /// <summary>AT_SYSINFO_EHDR: where the kernel mapped its own shared object, the vDSO, in the auxiliary vector.</summary>
    public const ulong AuxiliaryKernelImage = 33;

    /// <summary>Offset of pr_pid, the thread's ID, in a 64-bit elf_prstatus.</summary>
    public const int StatusThreadId = 32;

    /// <summary>Fills <paramref name="buffer"/> from <paramref name="offset"/> in the file; false when the file ends first.</summary>
    public static bool TryRead(SafeFileHandle file, long offset, Span<byte> buffer)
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

    /// <summary>
    /// The LC_SEGMENT_64 commands among the first <paramref name="count"/> load commands in <paramref name="commands"/>,
    /// or null when a command runs past the end.
    /// </summary>
    public static List<MachOSegment>? MachOSegments(ReadOnlySpan<byte> commands, uint count)
    {
        var segments = new List<MachOSegment>();
        for (uint i = 0; i < count; i++)
        {
            if (commands.Length < 8)
            {
                return null;
            }

            uint length = BinaryPrimitives.ReadUInt32LittleEndian(commands[4..]);
            if (length < 8 || length > commands.Length)
            {
                return null;
            }

            // segment_command_64: cmd, cmdsize, segname[16], vmaddr, vmsize, fileoff, filesize, maxprot, initprot, ...
            if (BinaryPrimitives.ReadUInt32LittleEndian(commands) == MachOSegment64 && length >= 72)
            {
                ReadOnlySpan<byte> name = commands.Slice(8, 16);
                int end = name.IndexOf((byte)0);
                segments.Add(new(
                    Encoding.ASCII.GetString(end < 0 ? name : name[..end]),
                    BinaryPrimitives.ReadUInt64LittleEndian(commands[24..]),
                    BinaryPrimitives.ReadUInt64LittleEndian(commands[32..]),
                    BinaryPrimitives.ReadUInt64LittleEndian(commands[40..]),
                    BinaryPrimitives.ReadUInt64LittleEndian(commands[48..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(commands[56..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(commands[60..])));
            }

            commands = commands[(int)length..];
        }

        return segments;
    }
}

/// <summary>A Mach-O LC_SEGMENT_64 load command.</summary>
/// <param name="Name">The segment's name, such as __TEXT.</param>
/// <param name="Address">Where the segment was linked to load (vmaddr), before an image's slide.</param>
/// <param name="Size">Its size in memory (vmsize).</param>
/// <param name="FileOffset">Where its bytes start in the file (fileoff).</param>
/// <param name="FileSize">How many of its bytes the file holds (filesize); the rest of it is not in the file.</param>
/// <param name="MaxProtection">The most access the segment may ever have (maxprot); none for __PAGEZERO.</param>
/// <param name="InitialProtection">Its access when loaded (initprot); none for memory that is only reserved.</param>
internal readonly record struct MachOSegment(string Name, ulong Address, ulong Size, ulong FileOffset, ulong FileSize, uint MaxProtection, uint InitialProtection);

/// <summary>Walks the notes of an ELF note segment.</summary>
/// <param name="notes">The segment's bytes.</param>
internal ref struct ElfNoteReader(ReadOnlySpan<byte> notes)
{
    private ReadOnlySpan<byte> _rest = notes;

    /// <summary>The current note's type.</summary>
    public uint Type { get; private set; }

    /// <summary>The current note's name, with its terminating NUL, such as <c>CORE\0</c> or <c>GNU\0</c>.</summary>
    public ReadOnlySpan<byte> Name { get; private set; }

    /// <summary>The current note's description.</summary>
    public ReadOnlySpan<byte> Description { get; private set; }

    /// <summary>Whether the walk stopped at a note that runs past the end of the segment.</summary>
    public bool Damaged { get; private set; }

    /// <summary>Moves to the next note; false at the end of the segment or at a damaged note.</summary>
    public bool MoveNext()
    {
        if (_rest.Length < 12)
        {
            return false;
        }

        uint nameSize = BinaryPrimitives.ReadUInt32LittleEndian(_rest);
        uint descriptionSize = BinaryPrimitives.ReadUInt32LittleEndian(_rest[4..]);
        ulong descriptionStart = 12 + Align4(nameSize);
        if (descriptionStart + descriptionSize > (ulong)_rest.Length)
        {
            Damaged = true;
            return false;
        }

        Type = BinaryPrimitives.ReadUInt32LittleEndian(_rest[8..]);
        Name = _rest.Slice(12, (int)nameSize);
        Description = _rest.Slice((int)descriptionStart, (int)descriptionSize);
        ulong next = descriptionStart + Align4(descriptionSize);
        _rest = next < (ulong)_rest.Length ? _rest[(int)next..] : [];
        return true;
    }

    private static ulong Align4(uint size) => (size + 3UL) & ~3UL;
}
