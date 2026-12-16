// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class LargeArrayTests
{
    [Fact]
    public void A_small_array_stays_in_memory()
    {
        LargeArray<int> array = LargeArray<int>.Create(1000);
        using IDisposable owner = array;

        Assert.False(array.IsMapped);
        Assert.All(array.Span.ToArray(), static value => Assert.Equal(0, value));
    }

    [Fact]
    public void A_large_array_in_memory_has_every_page_written_at_once_so_the_next_placement_counts_it()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The test reads the page table in /proc/self/pagemap.");
        LargeArray<int> array;
        using (LargeArrays.MapFrom(long.MaxValue))
        {
            array = LargeArray<int>.Create((int)(LargeArrays.LargeBytes / sizeof(int)));
        }

        using IDisposable owner = array;
        using MemoryHandle pin = array.Pin();
        long start = Unsafe.ByteOffset(ref Unsafe.NullRef<int>(), ref array.Span[0]);
        int page = Environment.SystemPageSize;
        long first = start / page;
        long last = (start + LargeArrays.LargeBytes - 1) / page;
        byte[] entries = new byte[(last - first + 1) * sizeof(ulong)];
        using (FileStream pagemap = File.OpenRead("/proc/self/pagemap"))
        {
            pagemap.Position = first * sizeof(ulong);
            pagemap.ReadExactly(entries);
        }

        // Bit 63 marks a page in memory, bit 62 one swapped out; neither, a page never written.
        int unwritten = 0;
        for (int i = 0; i < entries.Length; i += sizeof(ulong))
        {
            unwritten += BinaryPrimitives.ReadUInt64LittleEndian(entries.AsSpan(i)) >> 62 == 0 ? 1 : 0;
        }

        Assert.False(array.IsMapped);
        Assert.Equal(0, unwritten);
    }

    [Fact]
    public void A_large_array_is_mapped_zeroed_and_keeps_its_values_when_resized()
    {
        string[] before = TemporaryFiles();
        using (LargeArrays.MapFrom(0))
        {
            LargeArray<long> array = LargeArray<long>.Create(1 << 20);
            Assert.True(array.IsMapped);
            Assert.Equal(1 << 20, array.Span.Length);
            Assert.All(array.Span[..1000].ToArray(), static value => Assert.Equal(0, value));
            for (int i = 0; i < array.Length; i++)
            {
                array.Span[i] = i * 3L;
            }

            LargeArray<long> resized = array.Resize(1 << 21);
            Assert.True(resized.IsMapped);
            Assert.Equal(3L * ((1 << 20) - 1), resized.Span[(1 << 20) - 1]);
            Assert.Equal(0, resized.Span[1 << 20]);
            Assert.Equal(6L, resized.Memory.Span[2]);
            ((IDisposable)resized).Dispose();
        }

        // The backing files are gone once the arrays are disposed (at once on Linux and macOS).
        Assert.Equal(before, TemporaryFiles());
    }

    [Fact]
    public void A_list_grows_past_its_first_storage_into_a_mapped_array()
    {
        using (LargeArrays.MapFrom(4096))
        {
            using LargeList<long> list = new();
            for (long i = 0; i < 10_000; i++)
            {
                list.Add(i * 7);
            }

            Assert.Equal(10_000, list.Count);
            Assert.Equal(9_999 * 7L, list[9_999]);
            list[5] = -1;
            list.RemoveLast();
            Assert.Equal(9_999, list.Span.Length);
            Assert.Equal(-1, list.Span[5]);
            Assert.Throws<ArgumentOutOfRangeException>(() => list[9_999]);

            LargeArray<long> detached = list.Detach();
            using IDisposable owner = detached;
            Assert.True(detached.IsMapped);
            Assert.Equal(9_998 * 7L, detached.Span[9_998]);
            Assert.Equal(0, list.Count);
        }
    }

    private static string[] TemporaryFiles() => [.. Directory.GetFiles(Path.GetTempPath(), $"dumpminer-{Environment.ProcessId}-*.tmp").Order()];
}
