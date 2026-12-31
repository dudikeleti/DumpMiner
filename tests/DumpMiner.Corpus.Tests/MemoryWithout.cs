// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>The dump that <paramref name="memory"/> reads, without its memory in some ranges.</summary>
internal sealed class MemoryWithout(IDataReader memory, MemoryRange[] missing) : IDataReader
{
    public string DisplayName => memory.DisplayName;

    public bool IsThreadSafe => memory.IsThreadSafe;

    public OSPlatform TargetPlatform => memory.TargetPlatform;

    public Architecture Architecture => memory.Architecture;

    public int ProcessId => memory.ProcessId;

    public int PointerSize => memory.PointerSize;

    public IEnumerable<ModuleInfo> EnumerateModules() => memory.EnumerateModules();

    public bool GetThreadContext(uint threadID, uint contextFlags, Span<byte> context) => memory.GetThreadContext(threadID, contextFlags, context);

    public void FlushCachedData() => memory.FlushCachedData();

    public int Read(ulong address, Span<byte> buffer) => missing.Any(m => m.Contains(address)) ? 0 : memory.Read(address, buffer);

    public bool Read<T>(ulong address, out T value)
        where T : unmanaged
    {
        value = default;
        return !missing.Any(m => m.Contains(address)) && memory.Read(address, out value);
    }

    public T Read<T>(ulong address)
        where T : unmanaged => Read(address, out T value) ? value : default;

    public bool ReadPointer(ulong address, out ulong value) => Read(address, out value);

    public ulong ReadPointer(ulong address) => Read<ulong>(address);
}
