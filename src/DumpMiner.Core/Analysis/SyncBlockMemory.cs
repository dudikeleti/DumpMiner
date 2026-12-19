// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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
/// <param name="WaitingThreads">The runtime <c>Thread</c> objects of the threads in <c>Monitor.Wait</c>, in list order.</param>
internal sealed record SyncBlockMemory(uint HashCode, IReadOnlyList<ulong> WaitingThreads)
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

    // Bounds the walk of the list on a damaged dump, as the library bounds its count.
    private const int MaxWaitingThreads = 1000;

    /// <summary>
    /// The contents of the sync block at <paramref name="address"/>, whose index is <paramref name="index"/>; null for a
    /// runtime whose layout this does not know, or when the memory does not check out as that sync block: its own index
    /// must be <paramref name="index"/>, and each link must name it as the sync block it waits on.
    /// </summary>
    public static SyncBlockMemory? Read(ClrRuntime runtime, ulong address, uint index)
    {
        IDataReader memory = runtime.DataTarget.DataReader;
        if (address == 0 || memory.PointerSize != 8 || runtime.ClrInfo.Flavor != ClrFlavor.Core
            || ObjectHeaders.MajorVersion(DumpSession.ProductVersion(runtime.ClrInfo.ModuleInfo.FileName), runtime.ClrInfo.Version) is < FirstMajorVersion or > LastMajorVersion
            || !memory.Read(address + SyncIndexOffset, out uint syncIndex) || (syncIndex & ~PreciousBit) != index
            || !memory.Read(address + HashCodeOffset, out uint hashCode) || !memory.ReadPointer(address + LinkOffset, out ulong link))
        {
            return null;
        }

        List<ulong> threads = [];
        while (link != 0 && threads.Count < MaxWaitingThreads)
        {
            if (!memory.ReadPointer(link - LinkInWaitEventLink, out ulong waitedOn) || waitedOn != address
                || !memory.ReadPointer(link - LinkInWaitEventLink + ThreadInWaitEventLink, out ulong thread) || !memory.ReadPointer(link, out link))
            {
                return null;
            }

            threads.Add(thread);
        }

        return new SyncBlockMemory(hashCode, threads);
    }
}
