// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;

namespace DumpMiner.Dumps;

/// <summary>
/// The bodies a profiler gave methods of a module with <c>ICorProfilerInfo::SetILFunctionBody</c>, as the runtime keeps
/// them in the module's hash table of dynamic IL, laid out as the runtime's description of its data structures says;
/// only .NET 11 and later describe it.
/// </summary>
internal static class DynamicILTable
{
    private const uint MaxEntries = 1 << 20;

    /// <summary>
    /// The method definition token and IL header address of each body in the table of the module at
    /// <paramref name="module"/>; empty when it has none, null with <paramref name="failure"/> saying why when it could not
    /// be read.
    /// </summary>
    public static IReadOnlyList<(uint Token, ulong IL)>? Read(RuntimeDataDescriptor descriptor, ReadMemory read, ulong module, out string? failure)
    {
        if (!descriptor.TryGetOffset("Module", "DynamicILBlobTable", out int field)
            || !descriptor.TryGetOffset("DynamicILBlobTable", "Table", out int table)
            || !descriptor.TryGetOffset("DynamicILBlobTable", "TableSize", out int tableSize)
            || !descriptor.TryGetOffset("DynamicILBlobTable", "EntryMethodToken", out int token)
            || !descriptor.TryGetOffset("DynamicILBlobTable", "EntryIL", out int il)
            || !descriptor.TryGetSize("DynamicILBlobTable", out int stride) || stride < Math.Max(token + 4, il + 8))
        {
            failure = "The runtime does not describe where it keeps the bodies a profiler gave methods: only .NET 11 and later do.";
            return null;
        }

        failure = "The dump lacks the module's table of the bodies a profiler gave its methods.";
        if (read.UInt64(module + (ulong)field) is not { } hash)
        {
            return null;
        }

        if (hash == 0)
        {
            failure = null;
            return [];
        }

        if (read.UInt64(hash + (ulong)table) is not { } entries || read.UInt32(hash + (ulong)tableSize) is not { } count || count > MaxEntries)
        {
            return null;
        }

        byte[] bytes = new byte[(int)count * stride];
        if (entries != 0 && read(entries, bytes) != bytes.Length)
        {
            return null;
        }

        // An entry whose token is 0 is an empty slot of the open-addressed table.
        List<(uint Token, ulong IL)> bodies = [];
        for (int at = 0; entries != 0 && at < bytes.Length; at += stride)
        {
            ReadOnlySpan<byte> entry = bytes.AsSpan(at, stride);
            if (BinaryPrimitives.ReadUInt32LittleEndian(entry[token..]) is not 0 and var method)
            {
                bodies.Add((method, BinaryPrimitives.ReadUInt64LittleEndian(entry[il..])));
            }
        }

        failure = null;
        return bodies;
    }
}
