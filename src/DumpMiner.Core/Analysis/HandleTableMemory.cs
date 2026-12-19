// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Where a GC handle lies in the runtime's handle table, read from the table's own memory: the segment that holds it,
/// its block, the type the segment's header gives that block, and what its slot holds.
/// </summary>
public sealed record HandleSlot
{
    /// <summary>The first byte of the handle table segment that holds the handle: 64 KB, starting with a 4 KB header.</summary>
    public required string Segment { get; init; }

    /// <summary>The handle's number in its segment, counted from the first slot after the header.</summary>
    public required int Index { get; init; }

    /// <summary>The block of 64 handles the handle is in, counted from the segment's first: one type for all of them.</summary>
    public required int Block { get; init; }

    /// <summary>
    /// The type the segment's header gives the handle's block, as the runtime numbers handle types (HNDTYPE_ values: 0
    /// weak short, 1 weak long, 2 strong, 3 pinned, 5 reference-counted, 6 dependent, 7 async pinned, 8 sized, 9 weak
    /// WinRT).
    /// </summary>
    public required int BlockType { get; init; }

    /// <summary>Where the segment's header stores the block's type: one byte of its array of block types.</summary>
    public required string BlockTypeAddress { get; init; }

    /// <summary>The pointer the handle's slot holds: its object's address, or 0 when it refers to none.</summary>
    public required string Value { get; init; }

    /// <summary>
    /// For a handle whose block keeps data of its own, such as a dependent handle's second object: the block that
    /// holds that data, a slot for each of the block's handles; null when the block keeps none.
    /// </summary>
    public required int? DataBlock { get; init; }

    /// <summary>The slot of <see cref="DataBlock"/> that belongs to this handle; null when the block keeps no data.</summary>
    public required string? DataSlot { get; init; }

    /// <summary>
    /// The pointer <see cref="DataSlot"/> holds: a dependent handle's second object, or the address of the pointer that a
    /// weak interior pointer handle keeps up to date; null when there is no data slot.
    /// </summary>
    public required string? DataValue { get; init; }
}

/// <summary>A segment of the runtime's handle table: the type and data block of each of its blocks, as its header stores them.</summary>
/// <param name="Address">Its first byte, a multiple of 64 KB.</param>
/// <param name="BlockTypes">
/// The type of each block, as the runtime numbers handle types; 255 for a block no handle uses yet. A block that holds
/// another block's data has the runtime's own type for data blocks.
/// </param>
/// <param name="DataBlocks">For each block, the block that holds its handles' data; 255 when it has none.</param>
public sealed record HandleTableSegment(string Address, IReadOnlyList<int> BlockTypes, IReadOnlyList<int> DataBlocks);

/// <summary>
/// Reads the runtime's handle table from the dump's memory, as handletablepriv.h lays it out in every runtime from .NET
/// Framework to .NET 11: 64 KB segments aligned to 64 KB, each a 4 KB header and then pointer-sized slots, one per
/// handle, in blocks of 64 slots of one type. The header starts with a generation byte for each 16 slots, the block
/// allocation chains, a free bit for each slot, then a type byte for each block and the index of its data block.
/// </summary>
internal sealed class HandleTableMemory(IDataReader memory)
{
    internal const ulong SegmentSize = 0x10000;
    internal const ulong HeaderSize = 0x1000;
    internal const int HandlesPerBlock = 64;

    private readonly int _pointer = memory.PointerSize;
    private readonly Dictionary<ulong, (byte[] Types, byte[] Data)?> _segments = [];

    /// <summary>Blocks in a segment with pointers of <paramref name="pointer"/> bytes: 120 on 64-bit, 240 on 32-bit.</summary>
    internal static int BlocksPerSegment(int pointer) => (int)((SegmentSize - HeaderSize) / (ulong)pointer) / HandlesPerBlock;

    /// <summary>
    /// Offset of the block types in a segment's header, after a generation byte for each 16 slots (rgGeneration), an
    /// allocation chain byte for each block (rgAllocation) and a free bit for each slot (rgFreeMask): 1560 on 64-bit,
    /// 3120 on 32-bit. The data block of each block follows its type (rgUserData).
    /// </summary>
    internal static ulong BlockTypesOffset(int pointer)
    {
        int blocks = BlocksPerSegment(pointer);
        return (ulong)((blocks * sizeof(uint)) + blocks + (blocks * HandlesPerBlock / 32 * sizeof(uint)));
    }

    /// <summary>
    /// The slot of <paramref name="handle"/>, or null when the table's memory does not agree with what the runtime said
    /// of it: its slot must hold <paramref name="target"/>, its block's type must be <paramref name="kind"/>'s, and a
    /// dependent handle's data slot must hold <paramref name="dependent"/>. A handle the memory contradicts is not
    /// described, rather than described wrongly.
    /// </summary>
    public HandleSlot? Slot(ulong handle, ClrHandleKind kind, ulong target, ulong dependent)
    {
        ulong segment = handle & ~(SegmentSize - 1);
        ulong offset = handle - segment;
        if (offset < HeaderSize || (offset - HeaderSize) % (ulong)_pointer != 0 || Segment(segment) is not ({ } types, { } data))
        {
            return null;
        }

        int index = (int)((offset - HeaderSize) / (ulong)_pointer);
        int block = index / HandlesPerBlock;
        if (types[block] != (byte)kind || !memory.ReadPointer(handle, out ulong value) || value != target)
        {
            return null;
        }

        // Only the types objecthandle.cpp flags HNDF_EXTRAINFO keep data for each handle: HNDTYPE_DEPENDENT,
        // HNDTYPE_SIZEDREF, HNDTYPE_WEAK_NATIVE_COM, HNDTYPE_WEAK_INTERIOR_POINTER, HNDTYPE_CROSSREFERENCE, and
        // HNDTYPE_VARIABLE, which ClrMD does not list. A data block is another block of the same segment; an index past
        // the segment's blocks is not one.
        ulong? dataSlot = kind is not (ClrHandleKind.Dependent or ClrHandleKind.SizedRef or ClrHandleKind.WeakWinRT or HandleTable.WeakInteriorPointer or HandleTable.CrossReference)
            || data[block] >= types.Length ? null
            : segment + HeaderSize + (ulong)(((data[block] * HandlesPerBlock) + (index % HandlesPerBlock)) * _pointer);
        ulong dataValue = 0;
        if (dataSlot is { } slot && (!memory.ReadPointer(slot, out dataValue) || (kind == ClrHandleKind.Dependent && dataValue != dependent)))
        {
            return null;
        }

        return new HandleSlot
        {
            Segment = Hex.Address(segment),
            Index = index,
            Block = block,
            BlockType = types[block],
            BlockTypeAddress = Hex.Address(segment + BlockTypesOffset(_pointer) + (ulong)block),
            Value = Hex.Address(value),
            DataBlock = dataSlot is null ? null : data[block],
            DataSlot = dataSlot is { } at ? Hex.Address(at) : null,
            DataValue = dataSlot is null ? null : Hex.Address(dataValue),
        };
    }

    /// <summary>The block types and data blocks of the segment at <paramref name="address"/>, as its header stores them.</summary>
    public HandleTableSegment? Describe(ulong address) =>
        Segment(address) is ({ } types, { } data) ? new HandleTableSegment(Hex.Address(address), [.. types.Select(static t => (int)t)], [.. data.Select(static d => (int)d)]) : null;

    private (byte[] Types, byte[] Data)? Segment(ulong address)
    {
        if (!_segments.TryGetValue(address, out (byte[] Types, byte[] Data)? read))
        {
            int blocks = BlocksPerSegment(_pointer);
            byte[] header = new byte[2 * blocks];
            read = memory.Read(address + BlockTypesOffset(_pointer), header) == header.Length ? (header[..blocks], header[blocks..]) : null;
            _segments[address] = read;
        }

        return read;
    }
}
