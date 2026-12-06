// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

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

    private static JsonObject Windows(int pid)
    {
        using var process = Process.GetProcessById(pid);
        return new JsonObject
        {
            ["privateBytes"] = process.PrivateMemorySize64,
            ["workingSetBytes"] = process.WorkingSet64,
            ["virtualBytes"] = process.VirtualMemorySize64,
            ["pagedBytes"] = process.PagedMemorySize64,
        };
    }

    /// <summary>The task's resident size and physical footprint (Activity Monitor's "Memory"), from proc_pid_rusage.</summary>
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

        return counters;
    }

    [LibraryImport("libproc", EntryPoint = "proc_pid_rusage")]
    private static partial int ProcPidRusage(int pid, int flavor, ref ulong buffer);
}
