// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;

namespace DumpMiner.Dumps;

/// <summary>
/// The metadata the runtime keeps of a module once something changed it while the process ran: a profiler that defined
/// type and member references, signatures or strings with <c>IMetaDataEmit</c>, which instrumented IL uses, or a
/// debugger's Edit and Continue. The runtime then keeps the module's metadata in writable tables of its own rather than
/// in the module's image, and neither the image nor the runtime's data access library shows what was added.
/// </summary>
/// <remarks>
/// The tables are rebuilt into one ECMA-335 metadata image as dotnet/runtime's EcmaMetadata data contract does it
/// (docs/design/datacontracts/EcmaMetadata.md), with the field offsets the runtime publishes in its contract
/// descriptor; only runtimes whose descriptor lists those structures, .NET 11 and later, are read.
/// </remarks>
internal static class RuntimeMetadata
{
    private const int MaxPoolBytes = 100_000_000;
    private const int MaxSegments = 1 << 16;
    private const int MaxVersionLength = 255;
    private const byte LargeStrings = 0x01;
    private const byte LargeGuids = 0x02;
    private const byte LargeBlobs = 0x04;

    /// <summary>Whether the module at <paramref name="module"/> keeps writable metadata; null when the descriptor or the dump does not tell.</summary>
    public static bool? IsWritable(RuntimeDataDescriptor descriptor, ReadMemory read, ulong module) =>
        PEAssembly(descriptor, read, module) is { } peAssembly && descriptor.TryGetOffset("PEAssembly", "MDImportIsRW", out int isRW)
        && ReadUInt32(read, peAssembly + (ulong)isRW) is { } flag
            ? flag != 0
            : null;

    /// <summary>
    /// The writable metadata of the module at <paramref name="module"/>, rebuilt into one ECMA-335 metadata image; null,
    /// with <paramref name="failure"/> saying why, when it keeps none or it could not be read.
    /// </summary>
    public static byte[]? Read(RuntimeDataDescriptor descriptor, ReadMemory read, ulong module, out string? failure)
    {
        if (IsWritable(descriptor, read, module) is not true)
        {
            failure = "The runtime keeps no changed metadata of the module, or its description of its data structures does not say where it is.";
            return null;
        }

        if (Layout.Of(descriptor) is not { } layout)
        {
            failure = "The runtime does not describe where it keeps changed metadata: only .NET 11 and later do.";
            return null;
        }

        try
        {
            ulong peAssembly = PEAssembly(descriptor, read, module)!.Value;
            ulong import = Pointer(read, peAssembly + layout.MDImport);
            ulong stgdb = Pointer(read, import + layout.Stgdb);
            ulong miniMd = stgdb + layout.MiniMd;
            ulong root = Pointer(read, stgdb + layout.MetadataAddress);
            ulong schema = miniMd + layout.Schema;
            uint tableCount = UInt32(read, miniMd + layout.TableCount);
            if (tableCount > MetadataTokens.TableCount)
            {
                failure = $"The runtime's changed metadata of the module lists {tableCount} tables, more than metadata has.";
                return null;
            }

            int[] rows = new int[tableCount];
            for (int i = 0; i < rows.Length; i++)
            {
                rows[i] = checked((int)UInt32(read, schema + layout.RecordCounts + (ulong)(i * sizeof(uint))));
            }

            byte[][] tables = new byte[tableCount][];
            for (int i = 0; i < tables.Length; i++)
            {
                tables[i] = Pool(read, layout, miniMd + layout.Tables + (ulong)i * layout.TableStride);
            }

            var image = new Image(
                Version(read, root),
                Byte(read, schema + layout.Heaps),
                UInt64(read, schema + layout.Sorted),
                UInt32(read, miniMd + layout.All4ByteColumns) != 0,
                rows,
                tables,
                Pool(read, layout, miniMd + layout.StringHeap),
                Pool(read, layout, miniMd + layout.BlobHeap),
                Pool(read, layout, miniMd + layout.GuidHeap),
                Pool(read, layout, miniMd + layout.UserStringHeap));
            byte[] built = Build(image);

            // A torn or misread table would give no image a reader accepts: check it here, not where it is used.
            unsafe
            {
                fixed (byte* start = built)
                {
                    _ = new MetadataReader(start, built.Length).GetModuleDefinition();
                }
            }

            failure = null;
            return built;
        }
        catch (Exception ex) when (ex is UnreadableException or BadImageFormatException or OverflowException or InvalidOperationException)
        {
            failure = $"The runtime's changed metadata of the module could not be read: {ex.Message}";
            return null;
        }
    }

    private static ulong? PEAssembly(RuntimeDataDescriptor descriptor, ReadMemory read, ulong module) =>
        descriptor.TryGetOffset("Module", "PEAssembly", out int offset) && ReadUInt64(read, module + (ulong)offset) is { } peAssembly and not 0 ? peAssembly : null;

    // A pool of the writable metadata: a chain of segments, each with its data and how much of it is used.
    private static byte[] Pool(ReadMemory read, Layout layout, ulong pool)
    {
        List<(ulong Data, uint Size)> segments = [];
        long total = 0;
        ulong data = Pointer(read, pool + layout.PoolData);
        uint size = UInt32(read, pool + layout.PoolSize);
        ulong next = Pointer(read, pool + layout.PoolNext);
        while (true)
        {
            if (size > MaxPoolBytes || total + size > MaxPoolBytes || segments.Count > MaxSegments)
            {
                throw new UnreadableException("a pool of it is larger than metadata can be.");
            }

            if (size > 0)
            {
                segments.Add((data, size));
                total += size;
            }

            if (next == 0)
            {
                break;
            }

            data = Pointer(read, next + layout.SegmentData);
            size = UInt32(read, next + layout.SegmentSize);
            next = Pointer(read, next + layout.SegmentNext);
        }

        byte[] bytes = new byte[total];
        int at = 0;
        foreach ((ulong start, uint length) in segments)
        {
            if (read(start, bytes.AsSpan(at, (int)length)) != length)
            {
                throw new UnreadableException($"the dump lacks part of it, at 0x{start:x}.");
            }

            at += (int)length;
        }

        return bytes;
    }

    private static string Version(ReadMemory read, ulong root)
    {
        if (root == 0)
        {
            return string.Empty;
        }

        // ECMA-335 II.24.2.1: signature, major, minor, reserved (12 bytes), then the version's length and its bytes.
        uint length = UInt32(read, root + 12);
        byte[] bytes = new byte[Math.Min(length, MaxVersionLength)];
        return read(root + 16, bytes) == bytes.Length ? Encoding.UTF8.GetString(bytes).TrimEnd('\0') : string.Empty;
    }

    // ECMA-335 II.24.2: the metadata root, stream headers, the four heaps, then the uncompressed tables stream "#-",
    // which allows the pointer tables the runtime's writable metadata can have. When the runtime widened every
    // variable-size column to 4 bytes, the "#JTD" stream tells readers so.
    private static byte[] Build(Image image)
    {
        var builder = new BlobBuilder();
        builder.WriteUInt32(0x424A5342);
        builder.WriteUInt16(1);
        builder.WriteUInt16(1);
        builder.WriteUInt32(0);
        builder.WriteInt32(Align4(Encoding.UTF8.GetByteCount(image.Version) + 1));
        WriteName(builder, image.Version);
        builder.WriteUInt16(0);
        builder.WriteUInt16((ushort)(image.AllColumnsWide ? 6 : 5));
        if (image.AllColumnsWide)
        {
            var offset = new BlobWriter(builder.ReserveBytes(sizeof(int)));
            builder.WriteInt32(0);
            WriteName(builder, "#JTD");
            offset.WriteInt32(0);
        }

        (string Name, byte[] Data)[] heaps = [("#Strings", image.Strings), ("#Blob", image.Blobs), ("#GUID", image.Guids), ("#US", image.UserStrings)];
        var heapOffsets = new BlobWriter[heaps.Length];
        for (int i = 0; i < heaps.Length; i++)
        {
            heapOffsets[i] = new BlobWriter(builder.ReserveBytes(sizeof(int)));
            builder.WriteInt32(Align4(heaps[i].Data.Length));
            WriteName(builder, heaps[i].Name);
        }

        var tablesOffset = new BlobWriter(builder.ReserveBytes(sizeof(int)));
        var tablesSize = new BlobWriter(builder.ReserveBytes(sizeof(int)));
        WriteName(builder, "#-");
        for (int i = 0; i < heaps.Length; i++)
        {
            heapOffsets[i].WriteInt32(builder.Count);
            builder.WriteBytes(heaps[i].Data);
            builder.Align(4);
        }

        int tablesStart = builder.Count;
        tablesOffset.WriteInt32(tablesStart);
        builder.WriteInt32(0);
        builder.WriteByte(2);
        builder.WriteByte(0);
        builder.WriteByte((byte)(image.HeapSizes & (LargeStrings | LargeGuids | LargeBlobs)));
        builder.WriteByte(1);
        ulong valid = 0;
        for (int i = 0; i < image.Rows.Length; i++)
        {
            valid |= image.Rows[i] != 0 ? 1UL << i : 0;
        }

        builder.WriteUInt64(valid);
        builder.WriteUInt64(image.Sorted);
        foreach (int rows in image.Rows)
        {
            if (rows != 0)
            {
                builder.WriteInt32(rows);
            }
        }

        foreach (byte[] table in image.Tables)
        {
            builder.WriteBytes(table);
        }

        tablesSize.WriteInt32(builder.Count - tablesStart);
        return builder.ToArray();

        static void WriteName(BlobBuilder builder, string name)
        {
            int start = builder.Count;
            builder.WriteUTF8(name);
            builder.WriteByte(0);
            builder.WriteBytes(0, Align4(builder.Count - start) - (builder.Count - start));
        }
    }

    private static int Align4(int value) => (value + 3) & ~3;

    private static ulong Pointer(ReadMemory read, ulong address) => ReadUInt64(read, address) ?? throw new UnreadableException($"the dump lacks memory at 0x{address:x}.");

    private static uint UInt32(ReadMemory read, ulong address) => ReadUInt32(read, address) ?? throw new UnreadableException($"the dump lacks memory at 0x{address:x}.");

    private static ulong UInt64(ReadMemory read, ulong address) => Pointer(read, address);

    private static byte Byte(ReadMemory read, ulong address)
    {
        Span<byte> value = stackalloc byte[1];
        return read(address, value) == 1 ? value[0] : throw new UnreadableException($"the dump lacks memory at 0x{address:x}.");
    }

    private static ulong? ReadUInt64(ReadMemory read, ulong address)
    {
        Span<byte> value = stackalloc byte[sizeof(ulong)];
        return read(address, value) == value.Length ? BinaryPrimitives.ReadUInt64LittleEndian(value) : null;
    }

    private static uint? ReadUInt32(ReadMemory read, ulong address)
    {
        Span<byte> value = stackalloc byte[sizeof(uint)];
        return read(address, value) == value.Length ? BinaryPrimitives.ReadUInt32LittleEndian(value) : null;
    }

    private sealed record Image(
        string Version, byte HeapSizes, ulong Sorted, bool AllColumnsWide, int[] Rows, byte[][] Tables, byte[] Strings, byte[] Blobs, byte[] Guids, byte[] UserStrings);

    // The offsets the walk needs, all from the descriptor; null when it lacks any of them.
    private sealed record Layout(
        ulong MDImport, ulong Stgdb, ulong MiniMd, ulong MetadataAddress, ulong Schema, ulong TableCount, ulong All4ByteColumns, ulong Tables, ulong TableStride,
        ulong StringHeap, ulong BlobHeap, ulong UserStringHeap, ulong GuidHeap, ulong Heaps, ulong Sorted, ulong RecordCounts,
        ulong PoolData, ulong PoolSize, ulong PoolNext, ulong SegmentData, ulong SegmentSize, ulong SegmentNext)
    {
        public static Layout? Of(RuntimeDataDescriptor d)
        {
            bool missing = false;
            var layout = new Layout(
                At("PEAssembly", "MDImport"), At("MDInternalRW", "Stgdb"), At("CLiteWeightStgdbRW", "MiniMd"), At("CLiteWeightStgdbRW", "MetadataAddress"),
                At("CMiniMdRW", "Schema"), At("CMiniMdRW", "TableCount"), At("CMiniMdRW", "All4ByteColumns"), At("CMiniMdRW", "Tables"), SizeOf("TableRW"),
                At("CMiniMdRW", "StringHeap"), At("CMiniMdRW", "BlobHeap"), At("CMiniMdRW", "UserStringHeap"), At("CMiniMdRW", "GuidHeap"),
                At("CMiniMdSchema", "Heaps"), At("CMiniMdSchema", "Sorted"), At("CMiniMdSchema", "RecordCounts"),
                At("StgPool", "SegData"), At("StgPool", "DataSize"), At("StgPool", "NextSegment"),
                At("StgPoolSeg", "SegData"), At("StgPoolSeg", "DataSize"), At("StgPoolSeg", "NextSegment"));
            return missing ? null : layout;

            ulong At(string type, string field) => d.TryGetOffset(type, field, out int offset) ? (ulong)offset : Missing();

            ulong SizeOf(string type) => d.TryGetSize(type, out int size) ? (ulong)size : Missing();

            ulong Missing()
            {
                missing = true;
                return 0;
            }
        }
    }

    private sealed class UnreadableException(string message) : Exception(message);
}
