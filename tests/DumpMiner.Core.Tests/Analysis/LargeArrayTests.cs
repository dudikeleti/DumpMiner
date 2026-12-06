// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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

    private static string[] TemporaryFiles() => [.. Directory.GetFiles(Path.GetTempPath(), $"dumpminer-{Environment.ProcessId}-*.tmp").Order()];
}
