// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.InteropServices;

namespace DumpMiner.Analysis;

/// <summary>
/// The memory free for this process, by the two limits that can stop it: the .NET runtime's (<see cref="Runtime"/>) and
/// the operating system's, within the process's container (<see cref="System"/>).
/// </summary>
internal static partial class FreeMemory
{
    private const string CgroupRoot = "/sys/fs/cgroup";

    // cgroup v1 reports no limit as a number near 2^63.
    private const long NoLimit = 1L << 62;

    /// <summary>
    /// The bytes the garbage collector can still allocate before it throws <see cref="OutOfMemoryException"/>: its
    /// limit (a container's sets one) less the managed memory allocated. Exact for managed arrays from the moment they
    /// are allocated.
    /// </summary>
    public static long Runtime() =>
        GC.GetGCMemoryInfo().TotalAvailableMemoryBytes - GC.GetTotalMemory(forceFullCollection: false);

    /// <summary>
    /// The bytes the operating system could give the process without paging out anything but its file cache, within
    /// the process's container. The pages of a file the process reads, such as the dump, count as free, as do the
    /// pages of memory allocated but not written yet.
    /// </summary>
    public static long System()
    {
        long? free = OperatingSystem.IsLinux() ? Linux() : OperatingSystem.IsWindows() ? Windows() : null;
        if (free is { } bytes)
        {
            return bytes;
        }

        GCMemoryInfo gc = GC.GetGCMemoryInfo();
        return gc.TotalAvailableMemoryBytes - gc.MemoryLoadBytes;
    }

    /// <summary>MemAvailable of <c>/proc/meminfo</c>, in bytes; null when it has none.</summary>
    internal static long? MemAvailable(string meminfo) =>
        Field(meminfo, "MemAvailable:") is { } kilobytes ? kilobytes * 1024 : null;

    /// <summary>
    /// The bytes a cgroup line of <c>/proc/self/cgroup</c> leaves free: its memory limit (and its parents', with cgroup
    /// v2) less the memory used, the file cache not counted as used, as MemAvailable does not count it; null when the line
    /// sets no memory limit.
    /// </summary>
    /// <param name="line">A line of <c>/proc/self/cgroup</c>: hierarchy ID, controllers and path, separated by colons.</param>
    /// <param name="root">Where the cgroup file systems are mounted.</param>
    internal static long? CgroupFree(string line, string root = CgroupRoot)
    {
        string[] parts = line.Split(':', 3);
        if (parts.Length != 3)
        {
            return null;
        }

        string path = parts[2].TrimStart('/');
        if (parts[0] == "0" && parts[1].Length == 0)
        {
            // cgroup v2: every level up to the root can set a limit.
            long? free = null;
            for (string? folder = Existing(Path.Join(root, path), root); folder is not null && folder.StartsWith(root, StringComparison.Ordinal); folder = Path.GetDirectoryName(folder))
            {
                if (Number(Path.Join(folder, "memory.max")) is { } limit && Number(Path.Join(folder, "memory.current")) is { } used)
                {
                    string stat = Read(Path.Join(folder, "memory.stat"));
                    long level = limit - used + (Field(stat, "active_file") ?? 0) + (Field(stat, "inactive_file") ?? 0);
                    free = free is { } f ? Math.Min(f, level) : level;
                }
            }

            return free;
        }

        if (parts[1].Split(',').Contains("memory"))
        {
            // cgroup v1: memory.stat gives the limit with the parents' applied.
            string memory = Path.Join(root, "memory");
            string folder = Existing(Path.Join(memory, path), memory) ?? memory;
            string stat = Read(Path.Join(folder, "memory.stat"));
            long? limit = Field(stat, "hierarchical_memory_limit") ?? Number(Path.Join(folder, "memory.limit_in_bytes"));
            if (limit is { } bytes && bytes < NoLimit && Number(Path.Join(folder, "memory.usage_in_bytes")) is { } used)
            {
                return bytes - used + (Field(stat, "total_active_file") ?? 0) + (Field(stat, "total_inactive_file") ?? 0);
            }
        }

        return null;
    }

    private static long? Linux()
    {
        try
        {
            long? free = MemAvailable(File.ReadAllText("/proc/meminfo"));
            foreach (string line in File.ReadLines("/proc/self/cgroup"))
            {
                if (CgroupFree(line) is { } limited)
                {
                    free = free is { } f ? Math.Min(f, limited) : limited;
                }
            }

            return free;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static long? Windows()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? (long)Math.Min(status.AvailablePhysical, long.MaxValue) : null;
    }

    // The folder itself or, in a container that shows its own cgroup as the root, the root.
    private static string? Existing(string folder, string root) =>
        Directory.Exists(folder) ? Path.TrimEndingDirectorySeparator(folder) : Directory.Exists(root) ? root : null;

    private static string Read(string file) => File.Exists(file) ? File.ReadAllText(file) : "";

    // A file holding one number; null when missing or not a number ("max" in cgroup v2).
    private static long? Number(string file) =>
        long.TryParse(Read(file).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long value) ? value : null;

    // The number after a name at the start of a line, as in /proc/meminfo and memory.stat.
    private static long? Field(string text, string name)
    {
        foreach (string line in text.Split('\n'))
        {
            if (line.StartsWith(name, StringComparison.Ordinal) && line.Length > name.Length && (name.EndsWith(':') || line[name.Length] == ' '))
            {
                string value = line[name.Length..].Trim();
                int end = value.IndexOf(' ', StringComparison.Ordinal);
                return long.TryParse(end < 0 ? value : value[..end], NumberStyles.None, CultureInfo.InvariantCulture, out long number) ? number : null;
            }
        }

        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
