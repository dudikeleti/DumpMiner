// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>An object with a sync block, and the <c>System.Threading.Lock</c> behind its monitor (0 when it has none).</summary>
internal readonly record struct SyncTableEntry(ulong Object, ulong LockObject);

/// <summary>
/// Reads the runtime's sync block table through its data descriptor. From .NET 11 a monitor is a
/// <c>System.Threading.Lock</c> held by the object's sync block, and the table is how to find the object a waited-for
/// lock belongs to: ClrMD 4.2 lists no sync blocks in .NET 11 dumps from Linux, and on Windows it lists them without
/// their locks.
/// </summary>
internal static class SyncTable
{
    // Each entry costs a few reads; this bounds the work on a damaged or hostile dump.
    private const uint MaxEntries = 1 << 22;

    /// <summary>The entries that have an object; null when the runtime publishes no descriptor or the dump lacks it.</summary>
    public static IReadOnlyList<SyncTableEntry>? TryRead(ClrRuntime runtime)
    {
        IDataReader memory = runtime.DataTarget.DataReader;
        if (RuntimeDataDescriptor.TryRead(memory, runtime.ClrInfo.ContractDescriptorAddress) is not { } descriptor ||
            !descriptor.TryGetGlobal("SyncTableEntries", out ulong tableVariable) ||
            !descriptor.TryGetGlobal("SyncBlockCache", out ulong cacheVariable) ||
            !descriptor.TryGetSize("SyncTableEntry", out int entrySize) ||
            !descriptor.TryGetOffset("SyncTableEntry", "Object", out int objectOffset) ||
            !descriptor.TryGetOffset("SyncTableEntry", "SyncBlock", out int syncBlockOffset) ||
            !descriptor.TryGetOffset("SyncBlock", "Lock", out int lockOffset) ||
            !descriptor.TryGetOffset("SyncBlockCache", "FreeSyncTableIndex", out int freeIndexOffset) ||
            !memory.ReadPointer(tableVariable, out ulong table) || table == 0 ||
            !memory.ReadPointer(cacheVariable, out ulong cache) || cache == 0 ||
            !memory.Read(cache + (ulong)freeIndexOffset, out uint freeIndex))
        {
            return null;
        }

        // Index 0 is never used; the runtime hands out indexes below FreeSyncTableIndex.
        uint count = Math.Min(freeIndex, MaxEntries);
        List<SyncTableEntry> entries = [];
        for (uint index = 1; index < count; index++)
        {
            ulong entry = table + (index * (ulong)entrySize);

            // Bit 0 of the object pointer marks a free entry.
            if (!memory.ReadPointer(entry + (ulong)objectOffset, out ulong obj) || obj == 0 || (obj & 1) != 0)
            {
                continue;
            }

            ulong lockObject = 0;
            if (memory.ReadPointer(entry + (ulong)syncBlockOffset, out ulong syncBlock) && syncBlock != 0 &&
                memory.ReadPointer(syncBlock + (ulong)lockOffset, out ulong lockHandle) && lockHandle != 0)
            {
                memory.ReadPointer(lockHandle, out lockObject);
            }

            entries.Add(new SyncTableEntry(obj, lockObject));
        }

        return entries;
    }
}
