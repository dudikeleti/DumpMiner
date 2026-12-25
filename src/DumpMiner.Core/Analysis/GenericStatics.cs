// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Finds the types that the program made of generic types and whose static fields hold objects, such as
/// <c>Cache&lt;Order&gt;</c>. A module lists each generic type once, without its arguments, and a static class has no
/// object that leads to the type. From .NET 9 on the runtime keeps the values of a type's static fields in an
/// <c>Object[]</c> that a handle holds, and next to its record of the type an address in that array, one of the other
/// static fields, and the type. That triple is what this looks for, and the type must have a field at the address.
/// </summary>
internal static class GenericStatics
{
    // The lowest bit of the address says that the type's static constructor has not run.
    private const ulong Flags = 1;

    // Where the runtime's record of a type, its method table, has the address of what it keeps apart from it, which
    // follows the triple. The data access library can crash on memory read as a method table that is none.
    private const int AuxiliaryDataOffset = 0x20;

    public static IReadOnlyList<ClrType> Types(ClrRuntime runtime, CancellationToken cancellationToken)
    {
        int size = runtime.DataTarget.DataReader.PointerSize;
        (ulong Start, ulong End)[] arrays =
        [
            .. runtime.EnumerateHandles().Where(static h => HandleTable.IsRoot(h) && h.Object.Type is { IsArray: true, DisplayName: "System.Object[]" }).Select(static h => h.Object)
                .DistinctBy(static a => a.Address).Select(a => (Start: a.Address, End: a.Address + a.Size)).OrderBy(static a => a.Start),
        ];
        if (size != sizeof(ulong) || arrays.Length == 0)
        {
            return [];
        }

        Dictionary<ulong, ClrType> types = [];
        MemoryRange[] heaps =
        [
            .. runtime.AppDomains.Append(runtime.SystemDomain).Append(runtime.SharedDomain).OfType<ClrAppDomain>().DistinctBy(static d => d.Address)
                .SelectMany(static d => d.EnumerateLoaderAllocatorHeaps()).Where(static h => h.Kind == NativeHeapKind.HighFrequencyHeap).Select(static h => h.MemoryRange).Distinct(),
        ];
        foreach (MemoryRange heap in heaps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] buffer = ArrayPool<byte>.Shared.Rent((int)Math.Min(heap.Length, int.MaxValue / 2));
            try
            {
                int read = runtime.DataTarget.DataReader.Read(heap.Start, buffer.AsSpan(0, (int)Math.Min(heap.Length, (ulong)buffer.Length)));
                ReadOnlySpan<ulong> words = MemoryMarshal.Cast<byte, ulong>(buffer.AsSpan(0, read / size * size));
                for (int i = 0; i + 2 < words.Length; i++)
                {
                    ulong slot = words[i] & ~Flags;
                    ulong methodTable = words[i + 2];
                    if (InArray(slot) && methodTable != 0 && !types.ContainsKey(methodTable) &&
                        runtime.DataTarget.DataReader.ReadPointer(methodTable + AuxiliaryDataOffset, out ulong auxiliary) && auxiliary == heap.Start + (ulong)((i + 3) * size) &&
                        runtime.GetTypeByMethodTable(methodTable) is { DisplayName: { } name } type && name.Contains('<') && HasFieldFrom(type, slot))
                    {
                        types.Add(methodTable, type);
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        return [.. types.Values];

        // A method of its own, so that not every word of the heaps allocates what the lambdas capture.
        bool HasFieldFrom(ClrType type, ulong slot) =>
            type.StaticFields.Any(f => f.IsObjectReference && runtime.AppDomains.Any(d => f.GetAddress(d) is var address && address >= slot && InArray(address)));

        bool InArray(ulong address)
        {
            int low = 0;
            int high = arrays.Length - 1;
            while (low <= high)
            {
                int middle = (low + high) / 2;
                if (address < arrays[middle].Start)
                {
                    high = middle - 1;
                }
                else if (address >= arrays[middle].End)
                {
                    low = middle + 1;
                }
                else
                {
                    return true;
                }
            }

            return false;
        }
    }
}
