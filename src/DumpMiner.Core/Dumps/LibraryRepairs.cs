// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// What the runtime's data access library has to read in place of what a damaged dump has, where it would end the process or never
/// come back: its hash tables as they were (<see cref="HashChains"/>), and no type where the record of one is something else.
/// </summary>
/// <remarks>
/// Asked for a type, the library finds out itself when the memory there is none (<see cref="MethodTableCheck"/>). It does not for
/// one that it comes to on its own, as the type that a field is declared with.
/// </remarks>
internal sealed class LibraryRepairs
{
    // The library is read up to this version. Before .NET 8 the tables are others.
    private const int FirstVersion = 8;

    private readonly ulong[] _addresses;
    private readonly ulong[] _values;
    private readonly int _pointerSize;

    private LibraryRepairs(SortedDictionary<ulong, ulong> values, IReadOnlySet<ulong> modules, int pointerSize)
    {
        _addresses = [.. values.Keys];
        _values = [.. values.Values];
        _pointerSize = pointerSize;
        Values = values;
        ModulesWithLostTypes = modules;
    }

    /// <summary>Gets what to read, by address.</summary>
    public IReadOnlyDictionary<ulong, ulong> Values { get; }

    /// <summary>Gets the addresses of the modules that define a type whose record the dump lost.</summary>
    public IReadOnlySet<ulong> ModulesWithLostTypes { get; }

    /// <summary>Null when the library can read the dump as it is, as most.</summary>
    public static LibraryRepairs? Find(ClrRuntime runtime, CancellationToken cancellationToken)
    {
        if (runtime.ClrInfo.Flavor != ClrFlavor.Core || !(DumpSession.MajorVersion(runtime.ClrInfo) >= FirstVersion) || FieldRecords.LibraryOf(runtime) is not (not 0 and var library))
        {
            return null;
        }

        var memory = new LibraryMemory(runtime);
        IDataReader dump = runtime.DataTarget.DataReader;
        SortedDictionary<ulong, ulong> values = [];
        HashSet<ulong> modules = [];
        Dictionary<ulong, bool?> known = [];
        foreach (ClrModule module in runtime.EnumerateModules())
        {
            cancellationToken.ThrowIfCancellationRequested();
            HashChains.Repair(dump, module.Address, IsType, values);
            foreach (int list in (ReadOnlySpan<int>)[ModuleMaps.Defined, ModuleMaps.Referred])
            {
                foreach ((ulong place, ulong methodTable) in ModuleMaps.Types(library, memory, list, module.Address).Where(t => IsType(t.MethodTable) == false))
                {
                    if (dump.ReadPointer(place, out ulong there) && (there & ~ModuleMaps.Flags) == methodTable)
                    {
                        values[place] = 0;
                    }

                    if (list == ModuleMaps.Defined)
                    {
                        modules.Add(module.Address);
                    }
                }
            }
        }

        return values.Count + modules.Count == 0 ? null : new LibraryRepairs(values, modules, dump.PointerSize);

        // Where the dump lacks the record, the library says so itself.
        bool? IsType(ulong methodTable) =>
            known.TryGetValue(methodTable, out bool? isType) ? isType
            : known[methodTable] = dump.ReadPointer(methodTable, out _) ? MethodTableCheck.IsType(memory, methodTable) : null;
    }

    /// <summary>Puts what is in the memory from <paramref name="address"/> on into <paramref name="memory"/>.</summary>
    public void Put(ulong address, Span<byte> memory)
    {
        int next = Array.BinarySearch(_addresses, address);
        for (int i = next < 0 ? ~next : next; i < _addresses.Length && _addresses[i] - address + (uint)_pointerSize <= (uint)memory.Length; i++)
        {
            Span<byte> place = memory[(int)(_addresses[i] - address)..];
            if (_pointerSize == sizeof(ulong))
            {
                MemoryMarshal.Write(place, _values[i]);
            }
            else
            {
                MemoryMarshal.Write(place, (uint)_values[i]);
            }
        }
    }
}
