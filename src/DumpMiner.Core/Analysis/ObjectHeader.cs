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
    /// False when the object's sync block may hold a hash code that DumpMiner cannot read: the runtime publishes the
    /// layout of a sync block from .NET 11, and DumpMiner knows it for 64-bit .NET 8 to 10, but not for .NET Framework,
    /// earlier .NET, or 32-bit .NET 8 to 10. True otherwise.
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

    /// <summary>
    /// The entry of the runtime's sync block table at <see cref="SyncBlockIndex"/>, as <c>dumpminer sync-blocks</c> and
    /// SOS's <c>syncblk</c> read it: who holds the monitor and how often, who waits, and the interop data. Its target is
    /// another object, or it is free, when the header is damaged. Null when the header holds no sync block index or the
    /// table has no entry there.
    /// Null also in a document older than version 1.1, which lacks it.
    /// </summary>
    public SyncBlockEntry? SyncBlock { get; init; }

    /// <summary>
    /// For a string on .NET Framework or .NET Core up to 3.1, what the runtime noted of its characters in bits 30 and 31
    /// of the header word, which those runtimes give a string in place of the finalizer flag (a string has no finalizer);
    /// null for any other object, and on later runtimes, which dropped the note.
    /// Null also in a document older than version 1.1, which lacks it.
    /// </summary>
    public StringCharsState? StringChars { get; init; }
}

/// <summary>
/// What .NET Framework and .NET Core up to 3.1 noted of a string's characters in its header word
/// (<c>STRING_STATE_*</c> in the runtime's object.h), to take faster paths in comparisons and case changes. New states
/// may be added; treat an unknown state as opaque.
/// </summary>
[JsonConverter(typeof(KebabCaseEnumConverter<StringCharsState>))]
public enum StringCharsState
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Not examined: the runtime has not checked its characters (<c>STRING_STATE_UNDETERMINED</c>, bits 31-30 = 00).</summary>
    Undetermined,

    /// <summary>It holds a character from 0x80 up (<c>STRING_STATE_HIGH_CHARS</c>, bits 31-30 = 01).</summary>
    HighChars,

    /// <summary>
    /// No character from 0x80 up and none that sorts specially, so comparisons and case changes can work on it as ASCII
    /// (<c>STRING_STATE_FAST_OPS</c>, bits 31-30 = 10).
    /// </summary>
    FastOps,

    /// <summary>
    /// No character from 0x80 up, but one that culture-aware sorting treats specially, such as an apostrophe or a hyphen
    /// (<c>STRING_STATE_SPECIAL_SORT</c>, bits 31-30 = 11).
    /// </summary>
    SpecialSort,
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
    /// <summary>.NET 7.0.11, 8.0 and later: the thread ID in bits 0-15, the recursion level in bits 16-21.</summary>
    Wide,

    /// <summary>
    /// .NET Framework, .NET Core and .NET up to 7.0.10, and the .NET 8 previews: the thread ID in bits 0-9, the recursion
    /// level in bits 10-15.
    /// </summary>
    Narrow,
}

/// <summary>Reads and decodes object headers.</summary>
internal static class ObjectHeaders
{
    // The layout the runtime's syncblk.h defines (and the cDAC's SyncBlock* globals of .NET 11). Only the thin lock's part
    // changed: .NET 7.0.11 and 8.0 rc.1 widened the thread ID from bits 0-9 to bits 0-15 and moved the recursion level
    // from bits 10-15 to bits 16-21. Every earlier runtime keeps the narrow layout.
    private const uint FinalizerRun = 0x40000000;
    private const uint StringCharsMask = 0xC0000000;
    private const uint IsHashOrSyncBlockIndex = 0x08000000;
    private const uint IsHashCode = 0x04000000;
    private const uint IndexMask = 0x03FFFFFF;
    private const int FirstWideThinLockPatchOf7 = 11;
    private const int FirstMajorVersionWithoutStringChars = 5;

    /// <summary>The header of <paramref name="obj"/>; null when the dump lacks the memory in front of it.</summary>
    /// <param name="session">The open dump, whose heap is in the dump.</param>
    /// <param name="obj">The object.</param>
    /// <param name="type">The object's type.</param>
    public static ObjectHeader? Read(DumpSession session, ClrObject obj, ClrType type)
    {
        // The header is the 32 bits just before the object: on 64-bit, the upper half of a pointer-sized slot.
        ClrRuntime runtime = session.Runtime!;
        if (!runtime.DataTarget.DataReader.Read(obj.Address - sizeof(uint), out uint value))
        {
            return null;
        }

        bool stringChars = type.IsString && KeepsStringChars(runtime.ClrInfo);
        ThinLockLayout layout = ThinLockLayoutOf(runtime.ClrInfo);
        (HeaderContent content, uint payload) = Decode(value, layout);
        uint? syncBlockHash = null;
        ObjectMonitor? monitor = content switch
        {
            HeaderContent.ThinLock => ThinLock(runtime, value, layout),
            HeaderContent.SyncBlock => SyncBlockMonitor(runtime, obj, payload, layout, out syncBlockHash),
            _ => null,
        };

        // The entry tells the hash code where the data descriptor does not (.NET 8 to 10), if it is this object's.
        SyncBlockEntry? entry = content == HeaderContent.SyncBlock ? SyncBlockTable.EntryAt(session, payload) : null;
        SyncBlockEntry? own = entry?.Target?.Address == Hex.Address(obj.Address) ? entry : null;
        return new ObjectHeader
        {
            Address = Hex.Address(obj.Address - (ulong)runtime.DataTarget.DataReader.PointerSize),
            Value = string.Create(CultureInfo.InvariantCulture, $"0x{value:x8}"),
            Content = content,
            HashCode = content switch
            {
                HeaderContent.HashCode => (int)payload,
                HeaderContent.SyncBlock when syncBlockHash is uint hash and not 0 => (int)hash,
                HeaderContent.SyncBlock when syncBlockHash is null => own?.HashCode,
                _ => null,
            },
            HashCodeKnown = content != HeaderContent.SyncBlock || syncBlockHash is not null || own is { HashCodeKnown: true },
            SyncBlockIndex = content == HeaderContent.SyncBlock ? (int)payload : null,
            FinalizerSuppressed = !stringChars && (value & FinalizerRun) != 0,
            Monitor = monitor,
            SyncBlock = entry,
            StringChars = stringChars ? StringCharsOf(value) : null,
        };
    }

    /// <summary>What a string's header word notes of its characters, on a runtime that keeps the note (bits 30 and 31).</summary>
    internal static StringCharsState StringCharsOf(uint value) => (value & StringCharsMask) switch
    {
        0x40000000 => StringCharsState.HighChars,
        0x80000000 => StringCharsState.FastOps,
        0xC0000000 => StringCharsState.SpecialSort,
        _ => StringCharsState.Undetermined,
    };

    /// <summary>Whether the runtime <paramref name="clr"/> describes notes a string's characters in its header word.</summary>
    internal static bool KeepsStringChars(ClrInfo clr) =>
        KeepsStringChars(clr.Flavor == ClrFlavor.Desktop, DumpSession.ProductVersion(clr.ModuleInfo.FileName), clr.Version);

    /// <summary>
    /// Whether a runtime notes a string's characters in bits 30 and 31 of its header word: .NET Framework and .NET Core up
    /// to 3.1 (file versions 4.x), whose syncblk.h defines <c>BIT_SBLK_STRING_HIGH_CHAR_MASK</c>; .NET 5 dropped it. A
    /// runtime of unknown version is taken to be a later one.
    /// </summary>
    internal static bool KeepsStringChars(bool framework, string? productVersion, Version? fileVersion) =>
        framework || MajorVersion(productVersion, fileVersion) < FirstMajorVersionWithoutStringChars;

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
    /// The thin-lock layout of a runtime: syncblk.h widened it in .NET 7.0.11 and 8.0 rc.1, so .NET 7.0.0 to 7.0.10, the
    /// .NET 8 previews and every earlier runtime keep the narrow one. The version is the product version, known for a
    /// runtime loaded from a shared framework folder, or else the file version, which ClrMD reads as 0.0 on Linux and
    /// macOS: .NET Core 1 to 3.1 have file versions 4.x; .NET 5 and later the product's major version, and as the build
    /// the patch times 100 plus the year (7.0.1123 is 7.0.11), which cannot tell a .NET 8 preview from 8.0.0. A runtime
    /// of unknown version is taken to be a later one.
    /// </summary>
    internal static ThinLockLayout ThinLockLayoutOf(bool framework, string? productVersion, Version? fileVersion)
    {
        if (framework)
        {
            return ThinLockLayout.Narrow;
        }

        if (Version.TryParse(productVersion?.Split('-', 2)[0], out Version? product))
        {
            bool release = !productVersion!.Contains('-', StringComparison.Ordinal);
            return product.Major > 8
                || (product.Major == 8 && (release || productVersion.Contains("-rc.", StringComparison.Ordinal)))
                || (product.Major == 7 && product.Build >= FirstWideThinLockPatchOf7)
                ? ThinLockLayout.Wide
                : ThinLockLayout.Narrow;
        }

        return fileVersion is { Major: > 0 } file && (file.Major < 7 || (file.Major == 7 && file.Build / 100 < FirstWideThinLockPatchOf7))
            ? ThinLockLayout.Narrow
            : ThinLockLayout.Wide;
    }

    /// <summary>The bits the header word of the runtime <paramref name="clr"/> describes gives a thin lock.</summary>
    internal static HeaderWordLayout HeaderWordLayoutOf(ClrInfo clr)
    {
        bool framework = clr.Flavor == ClrFlavor.Desktop;
        string? product = DumpSession.ProductVersion(clr.ModuleInfo.FileName);
        return ThinLockLayoutOf(framework, product, clr.Version) == ThinLockLayout.Wide ? HeaderWordLayout.Wide
            : KeepsAppDomainIndex(framework, product, clr.Version) ? HeaderWordLayout.NarrowWithAppDomain
            : HeaderWordLayout.Narrow;
    }

    /// <summary>
    /// Whether a runtime keeps an app domain index in bits 16-26 of a header word (syncblk.h's
    /// <c>SBLK_MASK_APPDOMAININDEX</c>): .NET Framework and .NET Core up to 2.2, whose file versions are 4.6.x; .NET Core
    /// 3.0 (file version 4.700.x) dropped it.
    /// </summary>
    internal static bool KeepsAppDomainIndex(bool framework, string? productVersion, Version? fileVersion) =>
        framework
        || (Version.TryParse(productVersion?.Split('-', 2)[0], out Version? product) ? product.Major < 3
            : fileVersion is { Major: 4, Minor: < 700 });

    /// <summary>
    /// The major version of a .NET runtime, by its product version or else its file version (4 for .NET Core 1 to 3.1);
    /// <see cref="int.MaxValue"/> when neither is known.
    /// </summary>
    internal static int MajorVersion(string? productVersion, Version? fileVersion) =>
        Version.TryParse(productVersion?.Split('-', 2)[0], out Version? product) ? product.Major
        : fileVersion is { Major: > 0 } file ? file.Major
        : int.MaxValue;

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
