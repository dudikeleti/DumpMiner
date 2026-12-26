// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DumpMiner.Corpus.Scenarios.Planograms;

/// <summary>Sorts a shop's shelves in the order that an optional extension of the program defines.</summary>
internal sealed unsafe partial class ShelfSorter
{
    private readonly nint _compare;

    // The defect: no extension exports the function, and the result, which says so, is not looked at.
    public ShelfSorter() => NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "shelf_compare", out _compare);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Sort(int[] shelves)
    {
        fixed (int* first = shelves)
        {
            // Windows' own qsort checks what it is given to call, and ends the process without a dump.
            if (OperatingSystem.IsWindows())
            {
                if (((delegate* unmanaged<int*, int*, int>)_compare)(first, first + 1) > 0)
                {
                    (first[0], first[1]) = (first[1], first[0]);
                }
            }
            else
            {
                QuickSort(first, (nuint)shelves.Length, sizeof(int), _compare);
            }
        }
    }

    [LibraryImport("libc", EntryPoint = "qsort")]
    private static partial void QuickSort(int* items, nuint count, nuint size, nint compare);
}
