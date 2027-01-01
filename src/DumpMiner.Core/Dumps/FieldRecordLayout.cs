// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// Which bits of the runtime's record of a field (<c>FieldDesc</c>, field.h) say what. After the address of the type's method
/// table come two numbers: the field's row in the metadata with flags, and its offset with its element type.
/// </summary>
/// <param name="WholeRow">
/// The bit that says that the row is written in full. A row that needs few bits shares its number with a hash of the name
/// otherwise. 0 for a runtime that always writes it in full.
/// </param>
/// <param name="AccessShift">Where the three bits with the field's access start.</param>
internal sealed record FieldRecordLayout(uint WholeRow, int AccessShift)
{
    private const uint RowMask = 0xffffff, PackedRowMask = 0x1ffff, OffsetMask = 0x7ffffff;
    private const uint IsStatic = 1 << 24, IsThreadStatic = 1 << 25;
    private const int TypeShift = 27;

    // Larger numbers stand for a place that the runtime keeps elsewhere, such as that of an edited type's new field.
    private const uint LastOffset = OffsetMask - 7;

    // The versions of .NET from the first with this layout on for which it is known to be that of the runtime.
    private const int FirstWhole = 8, LastKnown = 11;

    // Enough types to tell the layouts apart: each has several fields, and one field that differs is enough.
    private const int TypesToTry = 400;

    /// <summary>The layouts of .NET 8 and later, of the versions before it, and of .NET Framework, which has a flag more, for fields of a context.</summary>
    internal static readonly FieldRecordLayout Whole = new(0, 27), Packed = new(1u << 30, 27), Framework = new(1u << 31, 28);

    /// <summary>
    /// The layout of a runtime's records. For a version that it is not known for, it is the one that reads the fields of the runtime's
    /// own types as its data access library describes them; null when none does.
    /// </summary>
    /// <param name="runtime">The runtime.</param>
    /// <param name="library">Its data access library, an <c>ISOSDacInterface</c>.</param>
    public static FieldRecordLayout? Of(ClrRuntime runtime, nint library)
    {
        if (runtime.ClrInfo.Flavor == ClrFlavor.Core && DumpSession.MajorVersion(runtime.ClrInfo) is >= FirstWhole and <= LastKnown)
        {
            return Whole;
        }

        IDataReader memory = runtime.DataTarget.DataReader;
        (ulong Field, DacProcess.FieldDescData Described)[] known = [.. KnownFields(runtime, library)];
        return known.Length == 0 ? null
            : new[] { Whole, Packed, Framework }.FirstOrDefault(layout => known.All(k => layout.Describe(memory, k.Field) is { } read && Same(read, k.Described)));
    }

    /// <summary>What the record at an address says of a field; null when the dump lacks the record.</summary>
    public DacProcess.FieldDescData? Describe(IDataReader memory, ulong field)
    {
        int pointer = memory.PointerSize;
        Span<byte> record = stackalloc byte[pointer + (2 * sizeof(uint))];
        if (memory.Read(field, record) != record.Length)
        {
            return null;
        }

        uint first = MemoryMarshal.Read<uint>(record[pointer..]);
        uint second = MemoryMarshal.Read<uint>(record[(pointer + sizeof(uint))..]);
        uint row = first & (WholeRow != 0 && (first & WholeRow) == 0 ? PackedRowMask : RowMask);
        uint offset = second & OffsetMask;
        var type = (int)(second >> TypeShift);
        return row == 0 || type == 0 ? null : new DacProcess.FieldDescData
        {
            Type = type,
            SignatureType = type,
            TokenOfType = 0x02000000,
            Field = 0x04000000 | row,
            Offset = offset > LastOffset ? uint.MaxValue : offset,
            IsStatic = (first & IsStatic) != 0 ? 1 : 0,
            IsThreadStatic = (first & IsThreadStatic) != 0 ? 1 : 0,
            NextField = field + (ulong)record.Length,
        };
    }

    /// <summary>Whether the records of <paramref name="count"/> fields, the first of which is at <paramref name="first"/>, are all of public ones.</summary>
    public bool ArePublic(IDataReader memory, ulong first, int count) =>
        Enumerable.Range(0, count).All(i => memory.Read(RecordAt(memory, first, i) + (ulong)memory.PointerSize, out uint number)
            && (FieldAttributes)((number >> AccessShift) & (uint)FieldAttributes.FieldAccessMask) == FieldAttributes.Public);

    private static ulong RecordAt(IDataReader memory, ulong first, int index) => first + ((ulong)index * ((ulong)memory.PointerSize + (2 * sizeof(uint))));

    private static IEnumerable<(ulong Field, DacProcess.FieldDescData Described)> KnownFields(ClrRuntime runtime, nint library)
    {
        if (BasicTypeTable.LacksLibrary(runtime))
        {
            yield break;
        }

        foreach ((ulong methodTable, _) in runtime.CoreLibrary?.EnumerateTypeDefToMethodTableMap().Take(TypesToTry) ?? [])
        {
            // The count of the instance fields is with those of the base types, and the records are of the type's own.
            if (DacProcess.MethodTableAt(library, methodTable) is not { FirstField: not 0 and var first, InstanceFields: { } instance, StaticFields: { } statics } table)
            {
                continue;
            }

            int inherited = table.Parent == 0 ? 0 : DacProcess.MethodTableAt(library, table.Parent)?.InstanceFields ?? instance;
            for (int i = 0; i < instance - inherited + statics; i++)
            {
                ulong field = RecordAt(runtime.DataTarget.DataReader, first, i);
                if (DacProcess.FieldAt(library, field) is { } described)
                {
                    yield return (field, described);
                }
            }
        }
    }

    private static bool Same(DacProcess.FieldDescData read, DacProcess.FieldDescData described) =>
        (read.Type, read.Field, read.Offset, read.IsStatic != 0, read.IsThreadStatic != 0) == (described.Type, described.Field, described.Offset, described.IsStatic != 0, described.IsThreadStatic != 0);
}
