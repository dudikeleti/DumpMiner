// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;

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

    /// <summary>ELF e_type of a core.</summary>
    public const ushort ElfCore = 4;

    /// <summary>Size of an Elf64_Phdr.</summary>
    public const int ElfProgramHeaderSize = 56;

    public const uint ElfLoad = 1;
    public const uint ElfNote = 4;

    /// <summary>NT_PRSTATUS: elf_prstatus, one per thread.</summary>
    public const uint NoteProcessStatus = 1;

    /// <summary>NT_FILE: the mapped files.</summary>
    public const uint NoteFile = 0x4649_4C45;

    /// <summary>Offset of pr_pid, the thread's ID, in a 64-bit elf_prstatus.</summary>
    public const int StatusThreadId = 32;
}

/// <summary>Walks the notes of an ELF note segment.</summary>
/// <param name="notes">The segment's bytes.</param>
internal ref struct ElfNoteReader(ReadOnlySpan<byte> notes)
{
    private ReadOnlySpan<byte> _rest = notes;

    /// <summary>The current note's type.</summary>
    public uint Type { get; private set; }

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
        Description = _rest.Slice((int)descriptionStart, (int)descriptionSize);
        ulong next = descriptionStart + Align4(descriptionSize);
        _rest = next < (ulong)_rest.Length ? _rest[(int)next..] : [];
        return true;
    }

    private static ulong Align4(uint size) => (size + 3UL) & ~3UL;
}
