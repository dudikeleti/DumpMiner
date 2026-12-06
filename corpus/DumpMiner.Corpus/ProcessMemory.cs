// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;

namespace DumpMiner.Corpus;

/// <summary>
/// The memory counters the operating system reports for a scenario process, recorded next to its dump so that the
/// totals DumpMiner reads from the dump can be checked against the system's own numbers.
/// </summary>
internal static partial class ProcessMemory
{
    /// <summary>The counters of process <paramref name="pid"/>, in bytes, or null when the system does not report them.</summary>
    public static JsonObject? Read(int pid)
    {
        try
        {
            return OperatingSystem.IsLinux() ? Linux(pid) : OperatingSystem.IsMacOS() ? MacOS(pid) : Windows(pid);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or Win32Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// /proc/[pid]/status counters, and the sizes of the mappings in /proc/[pid]/maps: accessible ones (any of read,
    /// write or execute) and reserved ones (no access).
    /// </summary>
    private static JsonObject Linux(int pid)
    {
        var counters = new JsonObject();
        foreach (string line in File.ReadLines($"/proc/{pid}/status"))
        {
            string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts is [var name, var value, "kB"] && name.TrimEnd(':') is "VmSize" or "VmRSS" or "RssAnon" or "RssFile" or "RssShmem" or "VmData" or "VmStk" or "VmSwap")
            {
                counters[char.ToLowerInvariant(name[0]) + name[1..^1] + "Bytes"] = long.Parse(value, CultureInfo.InvariantCulture) * 1024;
            }
        }

        long accessible = 0, reserved = 0;
        foreach (string line in File.ReadLines($"/proc/{pid}/maps"))
        {
            // start-end perms offset dev inode [path]
            string[] parts = line.Split(' ', 3);
            string[] range = parts[0].Split('-');
            long size = long.Parse(range[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture) - long.Parse(range[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (parts[1].StartsWith("---", StringComparison.Ordinal))
            {
                reserved += size;
            }
            else
            {
                accessible += size;
            }
        }

        counters["mappedAccessibleBytes"] = accessible;
        counters["mappedReservedBytes"] = reserved;
        return counters;
    }

    /// <summary>
    /// The process's counters (private bytes is the commit charge, which also counts copy-on-write pages of images),
    /// and the address space as VirtualQueryEx walks it: committed regions, the private ones among them, and reserved ones.
    /// </summary>
    private static JsonObject Windows(int pid)
    {
        using var process = Process.GetProcessById(pid);
        var counters = new JsonObject
        {
            ["privateBytes"] = process.PrivateMemorySize64,
            ["workingSetBytes"] = process.WorkingSet64,
            ["virtualBytes"] = process.VirtualMemorySize64,
            ["pagedBytes"] = process.PagedMemorySize64,
        };

        // The walk ends where VirtualQueryEx fails with ERROR_INVALID_PARAMETER, past the last user address; any other
        // failure leaves it incomplete, and its sums are left out.
        const uint Commit = 0x1000, Reserve = 0x2000, Private = 0x2_0000;
        const int InvalidParameter = 87;
        long committed = 0, committedPrivate = 0, reserved = 0, regions = 0;
        nuint address = 0;
        while (VirtualQueryEx(process.SafeHandle, address, out MemoryBasicInformation region, (nuint)Marshal.SizeOf<MemoryBasicInformation>()) != 0)
        {
            regions++;
            long size = (long)region.RegionSize;
            if (region.State == Commit)
            {
                committed += size;
                committedPrivate += region.Type == Private ? size : 0;
            }
            else if (region.State == Reserve)
            {
                reserved += size;
            }

            nuint next = region.BaseAddress + region.RegionSize;
            if (next <= address)
            {
                break;
            }

            address = next;
        }

        if (regions > 0 && Marshal.GetLastPInvokeError() == InvalidParameter)
        {
            counters["committedBytes"] = committed;
            counters["committedPrivateBytes"] = committedPrivate;
            counters["reservedBytes"] = reserved;
        }

        return counters;
    }

    /// <summary>
    /// The task's resident size and physical footprint (Activity Monitor's "Memory"), from proc_pid_rusage, and its
    /// writable regions as proc_pidinfo walks them: those private to the process (SM_PRIVATE), and those the process
    /// maps twice itself (SM_PRIVATE_ALIASED), such as the runtime's executable memory. Together they are what vmmap
    /// reports as "Writable regions".
    /// </summary>
    private static JsonObject MacOS(int pid)
    {
        using var process = Process.GetProcessById(pid);
        var counters = new JsonObject
        {
            ["workingSetBytes"] = process.WorkingSet64,
            ["virtualBytes"] = process.VirtualMemorySize64,
        };

        // rusage_info_v2: uuid[16], user time, system time, idle wakeups, interrupt wakeups, page-ins, wired size,
        // resident size, phys_footprint, ...
        Span<ulong> usage = stackalloc ulong[24];
        if (ProcPidRusage(pid, 2, ref MemoryMarshal.GetReference(usage)) == 0)
        {
            counters["residentBytes"] = (long)usage[8];
            counters["physFootprintBytes"] = (long)usage[9];
        }

        // The walk ends where proc_pidinfo fails with EINVAL, past the last region; any other failure leaves it
        // incomplete, and its sums are left out.
        const int RegionInfoFlavor = 7, Write = 2, SharePrivate = 2, SharePrivateAliased = 6, InvalidArgument = 22;
        long privateWritable = 0, aliasedWritable = 0, regions = 0;
        int size = Marshal.SizeOf<RegionInfo>();
        ulong address = 0;
        while (ProcPidInfo(pid, RegionInfoFlavor, address, out RegionInfo region, size) == size)
        {
            regions++;
            if ((region.Protection & Write) != 0)
            {
                privateWritable += region.ShareMode == SharePrivate ? (long)region.Size : 0;
                aliasedWritable += region.ShareMode == SharePrivateAliased ? (long)region.Size : 0;
            }

            ulong next = region.Address + region.Size;
            if (next <= address)
            {
                break;
            }

            address = next;
        }

        if (regions > 0 && Marshal.GetLastPInvokeError() == InvalidArgument)
        {
            counters["privateWritableBytes"] = privateWritable;
            counters["aliasedWritableBytes"] = aliasedWritable;
        }

        return counters;
    }

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial nuint VirtualQueryEx(SafeProcessHandle process, nuint address, out MemoryBasicInformation buffer, nuint length);

    [LibraryImport("libproc", EntryPoint = "proc_pid_rusage")]
    private static partial int ProcPidRusage(int pid, int flavor, ref ulong buffer);

    [LibraryImport("libproc", EntryPoint = "proc_pidinfo", SetLastError = true)]
    private static partial int ProcPidInfo(int pid, int flavor, ulong argument, out RegionInfo buffer, int size);

    /// <summary>MEMORY_BASIC_INFORMATION of a 64-bit process.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryBasicInformation
    {
        public nuint BaseAddress;
        public nuint AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public nuint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    /// <summary>proc_regioninfo from sys/proc_info.h.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct RegionInfo
    {
        public uint Protection;
        public uint MaxProtection;
        public uint Inheritance;
        public uint Flags;
        public ulong Offset;
        public uint Behavior;
        public uint UserWiredCount;
        public uint UserTag;
        public uint PagesResident;
        public uint PagesSharedNowPrivate;
        public uint PagesSwappedOut;
        public uint PagesDirtied;
        public uint ReferenceCount;
        public uint ShadowDepth;
        public uint ShareMode;
        public uint PrivatePagesResident;
        public uint SharedPagesResident;
        public uint ObjectId;
        public uint Depth;
        public ulong Address;
        public ulong Size;
    }
}
