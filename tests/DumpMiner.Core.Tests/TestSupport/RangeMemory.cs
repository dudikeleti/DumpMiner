// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.TestSupport;

/// <summary>Memory of a dumped x64 process that holds only the given ranges, and the registers of <paramref name="thread"/>.</summary>
internal sealed class RangeMemory(Dictionary<ulong, byte[]> ranges, OSPlatform? platform = null, (uint Id, ulong Rip, ulong Rsp)? thread = null) : IDataReader
{
    public string DisplayName => "test";

    public bool IsThreadSafe => true;

    public OSPlatform TargetPlatform => platform ?? OSPlatform.Linux;

    public Architecture Architecture => Architecture.X64;

    public int ProcessId => 1;

    public int PointerSize => 8;

    public IEnumerable<ModuleInfo> EnumerateModules() => [];

    public bool GetThreadContext(uint threadID, uint contextFlags, Span<byte> context)
    {
        if (threadID != thread?.Id)
        {
            return false;
        }

        context.Clear();
        MemoryMarshal.AsRef<AMD64Context>(context) = new AMD64Context { ContextFlags = contextFlags, Rip = thread.Value.Rip, Rsp = thread.Value.Rsp };
        return true;
    }

    public void FlushCachedData()
    {
    }

    public int Read(ulong address, Span<byte> buffer)
    {
        foreach ((ulong start, byte[] bytes) in ranges)
        {
            if (address >= start && address < start + (ulong)bytes.Length)
            {
                int count = (int)Math.Min((ulong)buffer.Length, start + (ulong)bytes.Length - address);
                bytes.AsSpan((int)(address - start), count).CopyTo(buffer);
                return count;
            }
        }

        return 0;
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
