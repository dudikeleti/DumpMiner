// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Analysis;

/// <summary>One region of readable 64-bit memory, zeroed but for the words a test writes.</summary>
internal sealed class FakeMemory(ulong start, int length) : IMemoryReader
{
    private readonly byte[] _bytes = new byte[length];

    public int PointerSize => 8;

    public void Word(ulong address, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(_bytes.AsSpan((int)(address - start)), value);

    public int Read(ulong address, Span<byte> buffer)
    {
        if (address < start || address >= start + (ulong)_bytes.Length)
        {
            return 0;
        }

        ReadOnlySpan<byte> available = _bytes.AsSpan((int)(address - start));
        int count = Math.Min(available.Length, buffer.Length);
        available[..count].CopyTo(buffer);
        return count;
    }

    public bool Read<T>(ulong address, out T value)
        where T : unmanaged
    {
        value = default;
        return Read(address, MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref value, 1))) == Unsafe.SizeOf<T>();
    }

    public T Read<T>(ulong address)
        where T : unmanaged => Read(address, out T value) ? value : default;

    public bool ReadPointer(ulong address, out ulong value) => Read(address, out value);

    public ulong ReadPointer(ulong address) => Read<ulong>(address);
}
