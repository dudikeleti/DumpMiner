// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The header word the runtime keeps in front of an object, decoded: what it holds, and the monitor of the object when
/// a thread holds it.
/// </summary>
public sealed record ObjectHeader
{
    /// <summary>
    /// Where the object's bytes start: the pointer-sized slot in front of it that holds the header word, the upper half
    /// of the slot on 64-bit. The object's size counts the slot.
    /// </summary>
    public required string Address { get; init; }

    /// <summary>The 32-bit header word as <c>0x</c> and 8 hexadecimal digits.</summary>
    public required string Value { get; init; }

    /// <summary>What the low 28 bits of the word hold.</summary>
    public required HeaderContent Content { get; init; }

    /// <summary>
    /// The object's hash code, as <c>RuntimeHelpers.GetHashCode</c> returns it, when the header or the object's sync block
    /// holds one; null when it has none or <see cref="HashCodeKnown"/> is false.
    /// </summary>
    public required int? HashCode { get; init; }

    /// <summary>
    /// False when the object's sync block may hold a hash code that the dump does not describe: sync blocks of .NET 10
    /// and earlier, whose layout dumps do not publish. True otherwise.
    /// </summary>
    public required bool HashCodeKnown { get; init; }

    /// <summary>The index of the object's sync block in the runtime's sync block table; null when it has none.</summary>
    public required int? SyncBlockIndex { get; init; }

    /// <summary>
    /// Whether the finalizer will not run: <c>GC.SuppressFinalize</c> was called, and not followed by
    /// <c>GC.ReRegisterForFinalize</c>. Meaningful only for an object whose type has a finalizer.
    /// </summary>
    public required bool FinalizerSuppressed { get; init; }

    /// <summary>The object's monitor (<c>lock</c>, <c>Monitor.Enter</c>) when a thread holds it; null otherwise.</summary>
    public required ObjectMonitor? Monitor { get; init; }
}

/// <summary>What an object's header word holds. New kinds may be added; treat an unknown kind as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<HeaderContent>))]
public enum HeaderContent
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Nothing: no hash code, no sync block, and no thread holds the monitor.</summary>
    Empty,

    /// <summary>The monitor, held by the thread whose managed ID it holds, without a sync block.</summary>
    ThinLock,

    /// <summary>The object's hash code.</summary>
    HashCode,

    /// <summary>The index of the object's sync block, which holds its monitor, hash code or interop data.</summary>
    SyncBlock,
}

/// <summary>A monitor that a thread holds.</summary>
/// <param name="OwnerThreadId">
/// The managed thread ID of the thread that holds it; null when the dump names the thread only by an address that no
/// thread of the dump has.
/// </param>
/// <param name="Owner">The thread that holds it; null when the dump has no thread with that ID.</param>
/// <param name="Acquisitions">How many times the thread entered it without leaving: 1 when it was taken once.</param>
/// <param name="Lock">
/// The address of the <c>System.Threading.Lock</c> that implements it (.NET 11 and later, once the monitor needed more
/// than the header); null when there is none.
/// </param>
public sealed record ObjectMonitor(int? OwnerThreadId, ThreadRef? Owner, int Acquisitions, string? Lock);

/// <summary>Where a header word's thin lock keeps the owner's managed thread ID and the recursion level.</summary>
internal enum ThinLockLayout
{
    /// <summary>.NET 7 and later: the thread ID in bits 0-15, the recursion level in bits 16-21.</summary>
    Wide,

    /// <summary>.NET Framework and .NET Core up to 6: the thread ID in bits 0-9, the recursion level in bits 10-15.</summary>
    Narrow,
}

/// <summary>Reads and decodes object headers.</summary>
internal static class ObjectHeaders
{
    // The layout the runtime's syncblk.h defines (and the cDAC's SyncBlock* globals of .NET 11). Only the thin lock's part
    // changed: .NET 7 widened the thread ID from bits 0-9 to bits 0-15 and moved the recursion level from bits 10-15 to
    // bits 16-21. .NET Framework and .NET Core up to 6 keep the narrow layout.
    private const uint FinalizerRun = 0x40000000;
    private const uint IsHashOrSyncBlockIndex = 0x08000000;
    private const uint IsHashCode = 0x04000000;
    private const uint IndexMask = 0x03FFFFFF;
    private const int FirstWideThinLockMajorVersion = 7;

    /// <summary>The header of <paramref name="obj"/>; null when the dump lacks the memory in front of it.</summary>
    public static ObjectHeader? Read(ClrRuntime runtime, ClrObject obj)
    {
        // The header is the 32 bits just before the object: on 64-bit, the upper half of a pointer-sized slot.
        if (!runtime.DataTarget.DataReader.Read(obj.Address - sizeof(uint), out uint value))
        {
            return null;
        }

        ThinLockLayout layout = ThinLockLayoutOf(runtime.ClrInfo);
        (HeaderContent content, uint payload) = Decode(value, layout);
        uint? syncBlockHash = null;
        ObjectMonitor? monitor = content switch
        {
            HeaderContent.ThinLock => ThinLock(runtime, value, layout),
            HeaderContent.SyncBlock => SyncBlockMonitor(runtime, obj, payload, layout, out syncBlockHash),
            _ => null,
        };

        return new ObjectHeader
        {
            Address = Hex.Address(obj.Address - (ulong)runtime.DataTarget.DataReader.PointerSize),
            Value = string.Create(CultureInfo.InvariantCulture, $"0x{value:x8}"),
            Content = content,
            HashCode = content switch
            {
                HeaderContent.HashCode => (int)payload,
                HeaderContent.SyncBlock when syncBlockHash is uint hash and not 0 => (int)hash,
                _ => null,
            },
            HashCodeKnown = content != HeaderContent.SyncBlock || syncBlockHash is not null,
            SyncBlockIndex = content == HeaderContent.SyncBlock ? (int)payload : null,
            FinalizerSuppressed = (value & FinalizerRun) != 0,
            Monitor = monitor,
        };
    }

    /// <summary>What a header word holds, and the hash code or sync block index when it holds one.</summary>
    internal static (HeaderContent Content, uint Payload) Decode(uint value, ThinLockLayout layout) =>
        (value & IsHashOrSyncBlockIndex) != 0
            ? ((value & IsHashCode) != 0 ? HeaderContent.HashCode : HeaderContent.SyncBlock, value & IndexMask)
            : (value & ThreadIdMask(layout)) != 0 ? (HeaderContent.ThinLock, 0u) : (HeaderContent.Empty, 0u);

    /// <summary>The owner and acquisitions of a monitor held in the thin-lock layout: a managed thread ID and the extra acquisitions.</summary>
    internal static (int ThreadId, int Acquisitions) ThinLockOf(uint value, ThinLockLayout layout)
    {
        int shift = layout == ThinLockLayout.Wide ? 16 : 10;
        return ((int)(value & ThreadIdMask(layout)), (int)((value >> shift) & 0x3F) + 1);
    }

    /// <summary>The thin-lock layout of the runtime <paramref name="clr"/> describes.</summary>
    internal static ThinLockLayout ThinLockLayoutOf(ClrInfo clr) =>
        ThinLockLayoutOf(clr.Flavor == ClrFlavor.Desktop, DumpSession.ProductVersion(clr.ModuleInfo.FileName), clr.Version);

    /// <summary>
    /// The thin-lock layout of a runtime, by its product version (known for a runtime loaded from a shared framework
    /// folder) or else its file version, which ClrMD reads as 0.0 on Linux and macOS: .NET Core 1 to 3.1 have file
    /// versions 4.x, .NET 5 and later the product's major version. A runtime of unknown version is taken to be .NET 7 or
    /// later.
    /// </summary>
    internal static ThinLockLayout ThinLockLayoutOf(bool framework, string? productVersion, Version? fileVersion)
    {
        if (framework)
        {
            return ThinLockLayout.Narrow;
        }

        int major = Version.TryParse(productVersion?.Split('-', 2)[0], out Version? product) ? product.Major
            : fileVersion is { Major: > 0 } file ? file.Major
            : FirstWideThinLockMajorVersion;
        return major >= FirstWideThinLockMajorVersion ? ThinLockLayout.Wide : ThinLockLayout.Narrow;
    }

    private static uint ThreadIdMask(ThinLockLayout layout) => layout == ThinLockLayout.Wide ? 0x0000FFFFu : 0x000003FFu;

    private static ObjectMonitor ThinLock(ClrRuntime runtime, uint value, ThinLockLayout layout)
    {
        (int threadId, int acquisitions) = ThinLockOf(value, layout);
        return new ObjectMonitor(threadId, ThreadOf(runtime, threadId), acquisitions, null);
    }

    /// <summary>
    /// The monitor the sync block at <paramref name="index"/> holds, read through the runtime's data descriptor from .NET
    /// 11 and through ClrMD before; <paramref name="hashCode"/> receives the hash code it holds, when the dump says.
    /// </summary>
    private static ObjectMonitor? SyncBlockMonitor(ClrRuntime runtime, ClrObject obj, uint index, ThinLockLayout layout, out uint? hashCode)
    {
        if (SyncTable.TryReadEntry(runtime, index) is { } entry && entry.Object == obj.Address)
        {
            hashCode = entry.HashCode;
            if (entry.LockObject != 0)
            {
                return LockMonitor(runtime, entry.LockObject);
            }

            return entry.ThinLock is { } thin && (thin & ThreadIdMask(layout)) != 0 ? ThinLock(runtime, thin, layout) : null;
        }

        hashCode = null;
        if (obj.SyncBlock is not { IsMonitorHeld: true } syncBlock)
        {
            return null;
        }

        ClrThread? owner = runtime.Threads.FirstOrDefault(t => t.Address == syncBlock.HoldingThreadAddress);
        return new ObjectMonitor(owner?.ManagedThreadId, owner is null ? null : ClrMapping.Thread(owner), syncBlock.RecursionCount, null);
    }

    /// <summary>
    /// The monitor a <c>System.Threading.Lock</c> implements, read as the runtime reads it: held while bit 0 of
    /// <c>_state</c> is set, by the managed thread in <c>_owningThreadId</c>, entered <c>_recursionCount</c> extra times.
    /// </summary>
    private static ObjectMonitor? LockMonitor(ClrRuntime runtime, ulong address) =>
        ThreadingLockState.Read(runtime.Heap, address) is { Held: true, OwnerIsManagedId: true } state
            ? new ObjectMonitor((int)state.OwnerId, ThreadOf(runtime, (int)state.OwnerId), state.Recursion, Hex.Address(address))
            : null;

    private static ThreadRef? ThreadOf(ClrRuntime runtime, int managedThreadId) =>
        runtime.Threads.FirstOrDefault(t => t.ManagedThreadId == managedThreadId) is { } thread ? ClrMapping.Thread(thread) : null;
}
