// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// An object with a sync block, the index of its entry in the table, the <c>System.Threading.Lock</c> behind its
/// monitor (0 when it has none), the thin lock the sync block keeps until it has one, and the object's hash code (see
/// <see cref="SyncBlockState"/>).
/// </summary>
internal readonly record struct SyncTableEntry(ulong Object, ulong LockObject, uint Index = 0, uint? ThinLock = null, uint? HashCode = null);

/// <summary>
/// What one sync block holds. <see cref="ThinLock"/> is a monitor held without a <c>System.Threading.Lock</c>, in the
/// header's thin-lock layout: the runtime moves a thin lock there when it makes a sync block for an object whose monitor
/// a thread holds (to keep the object's hash code, say), and keeps it there until a thread needs the monitor's Lock.
/// <see cref="HashCode"/> is the object's hash code, 0 when it has none. Either is null when the runtime does not
/// describe it.
/// </summary>
internal readonly record struct SyncBlockState(ulong Object, ulong LockObject, uint? ThinLock, uint? HashCode);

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
        if (Layout.TryRead(runtime) is not { } layout)
        {
            return null;
        }

        // Index 0 is never used; the runtime hands out indexes below FreeSyncTableIndex.
        uint count = Math.Min(layout.FreeIndex, MaxEntries);
        List<SyncTableEntry> entries = [];
        for (uint index = 1; index < count; index++)
        {
            if (layout.Entry(index) is { } entry)
            {
                entries.Add(new SyncTableEntry(entry.Object, entry.LockObject, index, entry.ThinLock, entry.HashCode));
            }
        }

        return entries;
    }

    /// <summary>
    /// The table as the runtime's library reads it; null when the library cannot be asked, or when it fails for entries that the
    /// dump holds, as on macOS from .NET 11 for each sync block with a <c>System.Threading.Lock</c>.
    /// </summary>
    public static DacSyncBlocks? FromLibrary(ClrRuntime runtime, DacProcess? dac) =>
        dac?.SyncBlocks() is { } read && !(read.IsDamaged && Layout.TryRead(runtime) is { IsWhole: true }) ? read : null;

    /// <summary>
    /// The sync block of the entry at <paramref name="index"/>, as an object's header gives it; null when the runtime
    /// publishes no descriptor, the dump lacks it, or the entry is free or out of range.
    /// </summary>
    public static SyncBlockState? TryReadEntry(ClrRuntime runtime, uint index) =>
        Layout.TryRead(runtime) is { } layout && index > 0 && index < Math.Min(layout.FreeIndex, MaxEntries) ? layout.Entry(index) : null;

    private sealed record Layout(
        IDataReader Memory, ulong Table, uint FreeIndex, int EntrySize, int ObjectOffset, int SyncBlockOffset, int LockOffset, int? ThinLockOffset, int? HashCodeOffset)
    {
        public static Layout? TryRead(ClrRuntime runtime)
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

            return new Layout(
                memory, table, freeIndex, entrySize, objectOffset, syncBlockOffset, lockOffset,
                descriptor.TryGetOffset("SyncBlock", "ThinLock", out int thinLockOffset) ? thinLockOffset : null,
                descriptor.TryGetOffset("SyncBlock", "HashCode", out int hashCodeOffset) ? hashCodeOffset : null);
        }

        /// <summary>Whether the dump has the memory of every entry, of its sync block and of that one's lock.</summary>
        public bool IsWhole
        {
            get
            {
                uint count = Math.Min(FreeIndex, MaxEntries);
                for (uint index = 1; index < count; index++)
                {
                    if (!Holds(index))
                    {
                        return false;
                    }
                }

                return true;
            }
        }

        public SyncBlockState? Entry(uint index)
        {
            ulong entry = AddressOf(index);

            if (!Memory.ReadPointer(entry + (ulong)ObjectOffset, out ulong obj) || IsFree(obj))
            {
                return null;
            }

            if (!Memory.ReadPointer(entry + (ulong)SyncBlockOffset, out ulong syncBlock) || syncBlock == 0)
            {
                return new SyncBlockState(obj, 0, null, null);
            }

            ulong lockObject = 0;
            if (Memory.ReadPointer(syncBlock + (ulong)LockOffset, out ulong lockHandle) && lockHandle != 0)
            {
                Memory.ReadPointer(lockHandle, out lockObject);
            }

            return new SyncBlockState(obj, lockObject, Field(syncBlock, ThinLockOffset), Field(syncBlock, HashCodeOffset));
        }

        private bool Holds(uint index)
        {
            ulong entry = AddressOf(index);
            if (!Memory.ReadPointer(entry + (ulong)ObjectOffset, out ulong obj) || !Memory.ReadPointer(entry + (ulong)SyncBlockOffset, out ulong syncBlock))
            {
                return false;
            }

            return IsFree(obj) || syncBlock == 0
                || (Memory.ReadPointer(syncBlock + (ulong)LockOffset, out ulong lockHandle)
                    && (ThinLockOffset is null || Field(syncBlock, ThinLockOffset) is not null)
                    && (HashCodeOffset is null || Field(syncBlock, HashCodeOffset) is not null)
                    && (lockHandle == 0 || (Memory.ReadPointer(lockHandle, out ulong lockObject)
                        && (lockObject == 0 || (Memory.ReadPointer(lockObject, out ulong type) && type != 0)))));
        }

        // Bit 0 of the object pointer marks a free entry.
        private static bool IsFree(ulong obj) => obj == 0 || (obj & 1) != 0;

        private ulong AddressOf(uint index) => Table + (index * (ulong)EntrySize);

        private uint? Field(ulong syncBlock, int? offset) => offset is { } at && Memory.Read(syncBlock + (ulong)at, out uint value) ? value : null;
    }
}
