// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class FreeMemoryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("dumpminer-cgroup-").FullName;

    [Fact]
    public void The_runtime_and_the_machine_have_some_memory_free()
    {
        Assert.InRange(FreeMemory.Runtime(), 1, long.MaxValue);
        Assert.InRange(FreeMemory.System(), 1, long.MaxValue);
    }

    [Fact]
    public void Available_memory_is_read_from_meminfo()
    {
        Assert.Equal(14_501_880L * 1024, FreeMemory.MemAvailable("MemTotal:       16473200 kB\nMemFree:         1000 kB\nMemAvailable:   14501880 kB\n"));
        Assert.Null(FreeMemory.MemAvailable("MemTotal:       16473200 kB\n"));
    }

    [Fact]
    public void A_cgroup_v2_leaves_the_smallest_room_of_its_levels_with_the_file_cache_counted_free()
    {
        Write("app/service", ("memory.max", "max"), ("memory.current", "500"), ("memory.stat", "anon 400\nfile 100\n"));
        Write("app", ("memory.max", "3000"), ("memory.current", "2500"), ("memory.stat", "anon 1500\ninactive_file 700\nactive_file 300\n"));
        Write("", ("memory.max", "100000"), ("memory.current", "10000"));

        Assert.Equal(3000 - 2500 + 700 + 300, FreeMemory.CgroupFree("0::/app/service", _root));
    }

    [Fact]
    public void A_cgroup_v2_without_limits_sets_none() =>
        Assert.Null(FreeMemory.CgroupFree("0::/", _root));

    [Fact]
    public void A_cgroup_v1_uses_the_hierarchical_limit()
    {
        Write("memory/jobs/run", ("memory.limit_in_bytes", "9223372036854771712"), ("memory.usage_in_bytes", "2000"),
            ("memory.stat", "cache 900\nhierarchical_memory_limit 3221225472\ntotal_inactive_file 600\ntotal_active_file 250\n"));

        Assert.Equal(3_221_225_472 - 2000 + 600 + 250, FreeMemory.CgroupFree("4:memory:/jobs/run", _root));
        Assert.Null(FreeMemory.CgroupFree("5:cpu,cpuacct:/jobs/run", _root));
    }

    [Fact]
    public void A_cgroup_v1_without_a_limit_sets_none()
    {
        Write("memory", ("memory.limit_in_bytes", "9223372036854771712"), ("memory.usage_in_bytes", "2000"), ("memory.stat", "hierarchical_memory_limit 9223372036854771712\n"));

        // A container sees its own cgroup as the root, under the path its host gave it.
        Assert.Null(FreeMemory.CgroupFree("4:memory:/docker/abc", _root));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string folder, params (string Name, string Text)[] files)
    {
        string path = Directory.CreateDirectory(Path.Join(_root, folder)).FullName;
        foreach ((string name, string text) in files)
        {
            File.WriteAllText(Path.Join(path, name), text);
        }
    }
}
