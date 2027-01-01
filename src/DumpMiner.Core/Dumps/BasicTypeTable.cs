// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// The runtime's table of the types that a signature names by a number alone, such as <c>int</c> and <c>string</c>. The heap
/// dumps that .NET 10 writes on Windows lack it, though not the types, and without it ClrMD knows no field as a string and
/// has no type for a field of a structure over such types.
/// </summary>
internal static class BasicTypeTable
{
    private const string Segments = "_segments";

    // A method table leads to the runtime's record of its class, which leads back to it, both among their first words.
    private const int Words = 16;

    /// <summary>
    /// Whether the dump lacks the table: every exception has a message, which is a string. Not known, so false, where the dump
    /// <see cref="LacksLibrary"/>, and on Linux and macOS, whose dumps have the table, where it lost any type: the library can end the
    /// process when it looks for the type of a field then.
    /// </summary>
    public static bool IsMissing(ClrRuntime runtime) =>
        !LacksLibrary(runtime)
        && (runtime.DataTarget.DataReader is not WalkContextReader { Repairs.ModulesWithLostTypes.Count: > 0 } reader || reader.TargetPlatform == OSPlatform.Windows)
        && runtime.Heap.ExceptionType.GetFieldByName("_message") is { ElementType: not ClrElementType.String };

    /// <summary>
    /// Whether a damaged dump lacks the runtime's record of its own library: ClrMD then gives the library's types no module, and
    /// cannot read their fields.
    /// </summary>
    public static bool LacksLibrary(ClrRuntime runtime) => runtime.Heap.ExceptionType.Module is null;

    /// <summary>
    /// Gives ClrMD's memory-mapped reader the entries of the table: each is the address of a method table, so it is read from
    /// a place in the dump that holds the same one. Any other reader stays as it is.
    /// </summary>
    public static void Supply(ClrRuntime runtime, DacProcess dac)
    {
        IDataReader reader = runtime.DataTarget.DataReader is WalkContextReader walks ? walks.Dump : runtime.DataTarget.DataReader;
        if (reader.GetType().GetField(Segments, BindingFlags.Instance | BindingFlags.NonPublic) is not { FieldType: { IsSZArray: true } type } field
            || type.GetElementType() is not { IsValueType: true } element
            || !element.GetFields().Select(static f => (f.Name, f.FieldType)).SequenceEqual(typeof(Segment).GetFields().Select(static f => (f.Name, f.FieldType)))
            || field.GetValue(reader) is not Array { Length: > 0 } segments)
        {
            return;
        }

        List<Segment> all = [.. Read(segments)];
        foreach ((ulong entry, ulong methodTable) in dac.LackingBasicTypes())
        {
            if (PlaceOf(methodTable, reader, Read(segments)) is { } offset)
            {
                all.Add(new Segment { VirtualAddress = entry, Size = sizeof(ulong), FileOffset = offset });
            }
        }

        if (all.Count == segments.Length)
        {
            return;
        }

        all.Sort(static (a, b) => a.VirtualAddress.CompareTo(b.VirtualAddress));
        var supplied = Array.CreateInstance(element, all.Count);
        CollectionsMarshal.AsSpan(all).CopyTo(Read(supplied));
        field.SetValue(reader, supplied);

        // What ClrMD and the runtime's library read without the table.
        runtime.FlushCachedData();
    }

    /// <summary>Where the dump file holds the address of the method table; null when no such place is found.</summary>
    private static ulong? PlaceOf(ulong methodTable, IDataReader reader, ReadOnlySpan<Segment> segments)
    {
        Span<ulong> words = stackalloc ulong[Words];
        Span<ulong> record = stackalloc ulong[Words];
        foreach (ulong word in words[..(reader.Read(methodTable, MemoryMarshal.AsBytes(words)) / sizeof(ulong))])
        {
            int found = record[..(reader.Read(word, MemoryMarshal.AsBytes(record)) / sizeof(ulong))].IndexOf(methodTable);
            if (found < 0)
            {
                continue;
            }

            ulong at = word + ((ulong)found * sizeof(ulong));
            foreach (Segment segment in segments)
            {
                if (at >= segment.VirtualAddress && at - segment.VirtualAddress + sizeof(ulong) <= segment.Size)
                {
                    return segment.FileOffset + (at - segment.VirtualAddress);
                }
            }
        }

        return null;
    }

    private static Span<Segment> Read(Array segments) =>
        MemoryMarshal.CreateSpan(ref Unsafe.As<byte, Segment>(ref MemoryMarshal.GetArrayDataReference(segments)), segments.Length);

    // As ClrMD's reader declares a range of memory and its place in the dump file.
    private struct Segment
    {
        public ulong VirtualAddress;
        public ulong Size;
        public ulong FileOffset;
    }
}
