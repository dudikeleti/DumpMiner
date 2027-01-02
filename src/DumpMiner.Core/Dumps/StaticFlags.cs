// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// Reads a dump as <paramref name="dump"/> does, and says that a type's static fields are there where the dump lacks the flag
/// that tells.
/// <para>
/// Up to .NET 8 the runtime keeps a flag of each type for a whole module, followed by the static fields that hold no object.
/// The objects are in an array on the heap. A heap dump that .NET 7 or 8 writes on Windows has that array, and says where in it
/// a module's objects are, but lacks the flags. ClrMD takes that for a type that the program never used: no static field
/// holds anything, and there is no thread pool.
/// </para>
/// Where the runtime has not come to a type, its places in the array are null, so nothing is made up.
/// </summary>
internal sealed class StaticFlags(IDataReader dump, IReadOnlyList<StaticFlags.Flags> modules) : IDataReader
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    // The number of the last type of a module that the runtime loaded, by where the module's flags start.
    private readonly ConcurrentDictionary<ulong, uint> _counts = [];

    public string DisplayName => dump.DisplayName;

    public bool IsThreadSafe => dump.IsThreadSafe;

    public OSPlatform TargetPlatform => dump.TargetPlatform;

    public Architecture Architecture => dump.Architecture;

    public int ProcessId => dump.ProcessId;

    public int PointerSize => dump.PointerSize;

    /// <summary>
    /// Has ClrMD read the static fields of types whose flag the dump lacks; to be called before a static field is read. Changes
    /// nothing for a runtime that keeps the flags elsewhere, and when this version of ClrMD does not read them the way that is
    /// known.
    /// </summary>
    public static void Assume(ClrRuntime runtime)
    {
        nint library = FieldRecords.LibraryOf(runtime);
        if (library == 0 || runtime.ClrInfo.Flavor != ClrFlavor.Core || DacProcess.HasStaticsByType(library)
            || FieldRecords.Services(runtime) is not IServiceProvider services
            || typeof(ClrRuntime).Assembly.GetType("Microsoft.Diagnostics.Runtime.AbstractDac.IAbstractTypeHelpers") is not { } service
            || services.GetService(service) is not { } types
            || types.GetType().GetField("_dataReader", Hidden) is not { } field || field.GetValue(types) is not IDataReader dump)
        {
            return;
        }

        field.SetValue(types, new StaticFlags(dump,
        [
            .. from module in runtime.EnumerateModules()
            let flags = DacProcess.StaticsOf(library, module.Address)?.Flags ?? 0
            where flags != 0
            orderby flags
            select new Flags(flags, module),
        ]));
    }

    /// <summary>Where the flag of a type is in its module's, from where they start.</summary>
    public static ulong Of(ulong flags, int typeToken) => flags + ((uint)typeToken & 0xFFFFFF) - 1;

    public IEnumerable<ModuleInfo> EnumerateModules() => dump.EnumerateModules();

    public bool GetThreadContext(uint threadID, uint contextFlags, Span<byte> context) => dump.GetThreadContext(threadID, contextFlags, context);

    public void FlushCachedData() => dump.FlushCachedData();

    public int Read(ulong address, Span<byte> buffer) => dump.Read(address, buffer);

    public bool Read<T>(ulong address, out T value)
        where T : unmanaged
    {
        if (dump.Read(address, out value))
        {
            return true;
        }

        if (typeof(T) != typeof(byte) || !IsFlag(address))
        {
            return false;
        }

        value = (T)(object)(byte)1;
        return true;
    }

    public T Read<T>(ulong address)
        where T : unmanaged => Read(address, out T value) ? value : default;

    public bool ReadPointer(ulong address, out ulong value) => dump.ReadPointer(address, out value);

    public ulong ReadPointer(ulong address) => dump.ReadPointer(address);

    private bool IsFlag(ulong address)
    {
        int low = 0;
        int high = modules.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            (low, high) = modules[middle].Start <= address ? (middle + 1, high) : (low, middle);
        }

        return low > 0 && modules[low - 1] is var flags &&
            address - flags.Start < _counts.GetOrAdd(flags.Start, static (_, module) => module.EnumerateTypeDefToMethodTableMap().Select(static t => (uint)t.Token & 0xFFFFFF).DefaultIfEmpty().Max(), flags.Module);
    }

    /// <summary>The flags of a module's types.</summary>
    internal readonly record struct Flags(ulong Start, ClrModule Module);
}
