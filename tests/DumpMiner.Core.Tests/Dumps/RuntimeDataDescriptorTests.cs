// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Dumps;

public sealed class RuntimeDataDescriptorTests
{
    // The shape .NET 11 publishes: typed and untyped fields, sizes, and direct, indirect and string globals.
    private static readonly byte[] Json = """
        {
          "version": 2,
          "baseline": "empty",
          "types": {
            "SyncTableEntry": { "!": 16, "SyncBlock": 0, "Object": [8, "pointer"] },
            "SyncBlock": { "Lock": 0 }
          },
          "globals": {
            "OperatingSystem": "Unix",
            "SyncBlockValueToObjectOffset": 24,
            "HexValue": "0x1f",
            "TypedValue": [40, "uint32"],
            "SyncTableEntries": [[1], "pointer"],
            "SyncBlockCache": [0]
          }
        }
        """u8.ToArray();

    [Fact]
    public void Field_offsets_and_type_sizes_are_read()
    {
        var descriptor = RuntimeDataDescriptor.Parse(Json, [0x1000, 0x2000]);

        Assert.True(descriptor.TryGetOffset("SyncTableEntry", "Object", out int objectOffset));
        Assert.True(descriptor.TryGetOffset("SyncTableEntry", "SyncBlock", out int syncBlockOffset));
        Assert.True(descriptor.TryGetSize("SyncTableEntry", out int size));
        Assert.Equal((8, 0, 16), (objectOffset, syncBlockOffset, size));
        Assert.False(descriptor.TryGetSize("SyncBlock", out _));
        Assert.False(descriptor.TryGetOffset("SyncTableEntry", "!", out _));
        Assert.False(descriptor.TryGetOffset("Thread", "Id", out _));
    }

    [Theory]
    [InlineData("SyncBlockValueToObjectOffset", 24UL)]
    [InlineData("HexValue", 0x1fUL)]
    [InlineData("TypedValue", 40UL)]
    [InlineData("SyncTableEntries", 0x2000UL)]
    [InlineData("SyncBlockCache", 0x1000UL)]
    public void Globals_are_read_directly_or_through_the_pointer_data(string name, ulong expected)
    {
        var descriptor = RuntimeDataDescriptor.Parse(Json, [0x1000, 0x2000]);

        Assert.True(descriptor.TryGetGlobal(name, out ulong value));
        Assert.Equal(expected, value);
    }

    [Fact]
    public void Globals_that_are_not_numbers_are_skipped()
    {
        var descriptor = RuntimeDataDescriptor.Parse(Json, [0x1000, 0x2000]);

        Assert.False(descriptor.TryGetGlobal("OperatingSystem", out _));
    }

    [Fact]
    public void An_index_past_the_pointer_data_is_skipped()
    {
        var descriptor = RuntimeDataDescriptor.Parse(Json, [0x1000]);

        Assert.False(descriptor.TryGetGlobal("SyncTableEntries", out _));
        Assert.True(descriptor.TryGetGlobal("SyncBlockCache", out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_descriptor_is_read_from_memory_through_its_header(bool pointers32)
    {
        const ulong Base = 0x1000;
        byte[] memory = new byte[0x1000];
        int pointer = pointers32 ? 4 : 8;
        BinaryPrimitives.WriteUInt64LittleEndian(memory, 0x0043414443434e44);
        BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(8), pointers32 ? 2u : 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(12), (uint)Json.Length);
        WritePointer(16, Base + 0x100);
        BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(16 + pointer), 2);
        WritePointer(16 + pointer + 8, Base + 0x80);
        WritePointer(0x80, 0x1000);
        WritePointer(0x80 + pointer, 0x2000);
        Json.CopyTo(memory, 0x100);

        RuntimeDataDescriptor? descriptor = RuntimeDataDescriptor.TryRead(Read, Base);

        Assert.NotNull(descriptor);
        Assert.True(descriptor.TryGetOffset("SyncTableEntry", "Object", out int offset));
        Assert.True(descriptor.TryGetGlobal("SyncTableEntries", out ulong entries));
        Assert.Equal((8, 0x2000ul), (offset, entries));
        Assert.Null(RuntimeDataDescriptor.TryRead(Read, Base + 8));
        Assert.Null(RuntimeDataDescriptor.TryRead(Read, 0));

        void WritePointer(int at, ulong value)
        {
            if (pointers32)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(at), (uint)value);
            }
            else
            {
                BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(at), value);
            }
        }

        int Read(ulong address, Span<byte> buffer)
        {
            if (address < Base || address >= Base + (ulong)memory.Length)
            {
                return 0;
            }

            int count = Math.Min(buffer.Length, memory.Length - (int)(address - Base));
            memory.AsSpan((int)(address - Base), count).CopyTo(buffer);
            return count;
        }
    }
}
