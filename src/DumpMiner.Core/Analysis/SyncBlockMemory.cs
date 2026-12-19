// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// What a runtime <c>SyncBlock</c> of .NET 8 to 10 holds that the data access library does not report, read from its
/// memory: the object's hash code (<c>m_dwHashCode</c>), and the threads in <c>Monitor.Wait</c> on the object, the list
/// of <c>WaitEventLink</c>s that <c>m_Link</c> heads. The library's own count of those threads
/// (<c>DacpSyncBlockData.AdditionalThreadCount</c>) never moves past the first link and reads 1,000 whenever one thread
/// waits.
/// </summary>
/// <param name="HashCode">The object's hash code; 0 when it has none.</param>
/// <param name="WaitingThreads">
/// The runtime <c>Thread</c> objects of the threads in <c>Monitor.Wait</c>, in list order; null when the list cannot be
/// read to its end. Each <c>WaitEventLink</c> lives on its thread's stack, which a dump can leave out.
/// </param>
internal sealed record SyncBlockMemory(uint HashCode, IReadOnlyList<ulong>? WaitingThreads)
{
    // syncblk.h of .NET 8, 9 and 10 on 64-bit, where EnC is compiled in (every 64-bit target): AwareLock m_Monitor
    // (0x38 bytes, its m_dwSyncIndex at 0x1C), m_pInteropInfo at 0x38, m_pEnCInfo at 0x40, SLink m_Link at 0x48,
    // m_dwHashCode at 0x50. A WaitEventLink is m_WaitSB, m_EventWait, m_Thread, m_Next, then SLink m_LinkSB at 0x20,
    // the link the sync block's list chains.
    private const int SyncIndexOffset = 0x1C;
    private const int LinkOffset = 0x48;
    private const int HashCodeOffset = 0x50;
    private const int LinkInWaitEventLink = 0x20;
    private const int ThreadInWaitEventLink = 0x10;
    private const uint PreciousBit = 0x80000000;
    private const int FirstMajorVersion = 8;
    private const int LastMajorVersion = 10;

    // Bounds the walk of the list, as the library bounds its count.
    private const int MaxWaitingThreads = 1000;

    /// <summary>
    /// The contents of the sync block at <paramref name="address"/>, whose index is <paramref name="index"/>; null for a
    /// runtime whose layout this does not know, or when the memory does not check out as that sync block: its own index
    /// must be <paramref name="index"/>. The list of waiting threads is left unknown when a link does not name the sync
    /// block as the one it waits on, comes round twice, or is the 1,001st.
    /// </summary>
    public static SyncBlockMemory? Read(ClrRuntime runtime, ulong address, uint index)
    {
        IDataReader memory = runtime.DataTarget.DataReader;
        if (address == 0 || !Layouts.GetValue(runtime, static r => new(KnowsLayout(r))).Value
            || !memory.Read(address + SyncIndexOffset, out uint syncIndex) || (syncIndex & ~PreciousBit) != index
            || !memory.Read(address + HashCodeOffset, out uint hashCode) || !memory.ReadPointer(address + LinkOffset, out ulong link))
        {
            return null;
        }

        List<ulong> threads = [];
        HashSet<ulong> seen = [];
        while (link != 0)
        {
            if (threads.Count == MaxWaitingThreads || !seen.Add(link)
                || !memory.ReadPointer(link - LinkInWaitEventLink, out ulong waitedOn) || waitedOn != address
                || !memory.ReadPointer(link - LinkInWaitEventLink + ThreadInWaitEventLink, out ulong thread) || !memory.ReadPointer(link, out link))
            {
                return new SyncBlockMemory(hashCode, null);
            }

            threads.Add(thread);
        }

        return new SyncBlockMemory(hashCode, threads);
    }

    // Whether each runtime's sync blocks have the layout above, decided once a runtime: a table can have millions.
    private static readonly ConditionalWeakTable<ClrRuntime, StrongBox<bool>> Layouts = new();

    private static bool KnowsLayout(ClrRuntime runtime) =>
        runtime.DataTarget.DataReader.PointerSize == 8 && runtime.ClrInfo.Flavor == ClrFlavor.Core
        && ObjectHeaders.MajorVersion(DumpSession.ProductVersion(runtime.ClrInfo.ModuleInfo.FileName), runtime.ClrInfo.Version) is >= FirstMajorVersion and <= LastMajorVersion;
}
