// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Dumps;

/// <summary>
/// Reads a dump as <paramref name="dump"/> does, and gives a thread that the dump has no registers for zeros where ClrMD's
/// readers leave the buffer as it was. The runtime's data access library does not look at whether it got registers before
/// it reads what a thread's stack references: it walks from what the buffer holds, which an earlier walk can have left
/// there. From a managed method of another thread, it reports what that thread references, and misses what this one does.
/// From zeros it starts at the frame that managed code leaves on the stack before it calls native code.
/// </summary>
/// <remarks><paramref name="dump"/> is its owner's to dispose.</remarks>
internal sealed class ClearedContextReader(IDataReader dump) : IDataReader, IThreadReader, IDumpInfoProvider, IMemoryRegionReader
{
    public string DisplayName => dump.DisplayName;

    public bool IsThreadSafe => dump.IsThreadSafe;

    public OSPlatform TargetPlatform => dump.TargetPlatform;

    public Architecture Architecture => dump.Architecture;

    public int ProcessId => dump.ProcessId;

    public int PointerSize => dump.PointerSize;

    public bool IsMiniOrTriage => ((IDumpInfoProvider)dump).IsMiniOrTriage;

    public bool IsCreatedByDotNetRuntime => ((IDumpInfoProvider)dump).IsCreatedByDotNetRuntime;

    public bool GetThreadContext(uint threadID, uint contextFlags, Span<byte> context)
    {
        if (dump.GetThreadContext(threadID, contextFlags, context))
        {
            return true;
        }

        context.Clear();
        return false;
    }

    public IEnumerable<uint> EnumerateOSThreadIds() => ((IThreadReader)dump).EnumerateOSThreadIds();

    public ulong GetThreadTeb(uint osThreadId) => ((IThreadReader)dump).GetThreadTeb(osThreadId);

    public IEnumerable<ModuleInfo> EnumerateModules() => dump.EnumerateModules();

    public IEnumerable<MemoryRegion> EnumerateMemoryRegions() => ((IMemoryRegionReader)dump).EnumerateMemoryRegions();

    public void FlushCachedData() => dump.FlushCachedData();

    public int Read(ulong address, Span<byte> buffer) => dump.Read(address, buffer);

    public bool Read<T>(ulong address, out T value)
        where T : unmanaged => dump.Read(address, out value);

    public T Read<T>(ulong address)
        where T : unmanaged => dump.Read<T>(address);

    public bool ReadPointer(ulong address, out ulong value) => dump.ReadPointer(address, out value);

    public ulong ReadPointer(ulong address) => dump.ReadPointer(address);
}
