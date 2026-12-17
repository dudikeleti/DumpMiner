// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Native;

/// <summary>A module's functions by address, as one source names them: its exports, its symbol table, its debug file or its PDB.</summary>
internal sealed class SymbolTable
{
    private readonly ulong[] _starts;
    private readonly ulong[] _ends;
    private readonly string[] _names;

    /// <summary>Makes a table of <paramref name="symbols"/>, each with its end, or 0 when its source does not record its size.</summary>
    public SymbolTable(List<(ulong Start, ulong End, string Name)> symbols, NativeSymbolSource source)
    {
        symbols.Sort(static (a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : Preference(a.Name).CompareTo(Preference(b.Name)));
        _starts = [.. symbols.Select(s => s.Start)];
        _ends = [.. symbols.Select(s => s.End)];
        _names = [.. symbols.Select(s => s.Name)];
        Source = source;
    }

    /// <summary>Where the names come from.</summary>
    public NativeSymbolSource Source { get; }

    /// <summary>The number of functions the table names.</summary>
    public int Count => _starts.Length;

    /// <summary>
    /// The function that holds <paramref name="address"/>, and the address's offset in it. A symbol that records its
    /// size, as ELF symbols do, names it exactly; one that does not, as PE exports and PDB public symbols, is the nearest
    /// before the address, exact when the module's function table says the function holding the address starts at
    /// the symbol, and otherwise only when no function the table records starts between the two.
    /// </summary>
    public NativeSymbol? Find(ulong address, UnwindTable? unwind)
    {
        int index = Array.BinarySearch(_starts, address);
        if (index < 0)
        {
            index = ~index - 1;
        }
        else
        {
            // Several names for one address: the first is the preferred one.
            while (index > 0 && _starts[index - 1] == address)
            {
                index--;
            }
        }

        if (index < 0)
        {
            return null;
        }

        ulong start = _starts[index];
        if (_ends[index] != 0)
        {
            // Sized symbols can nest (aliases of different sizes); take the innermost that holds the address.
            for (int i = index; i >= 0 && i > index - 64; i--)
            {
                if (_ends[i] != 0 && address >= _starts[i] && address < _ends[i])
                {
                    int first = i;
                    while (first > 0 && _starts[first - 1] == _starts[i])
                    {
                        first--;
                    }

                    return Symbol(first, address - _starts[i], exact: true);
                }
            }

            return null;
        }

        if (unwind?.FunctionStart(address) is { } functionStart)
        {
            return functionStart == start ? Symbol(index, address - start, exact: true) : null;
        }

        // A function with no table entry calls nothing; it is the symbol's only if no recorded function starts between them.
        if (unwind?.AnyFunctionStartsIn(start + 1, address) ?? false)
        {
            return null;
        }

        return Symbol(index, address - start, exact: false);
    }

    private NativeSymbol Symbol(int index, ulong offset, bool exact) =>
        new(NativeSymbolNames.Readable(_names[index]), offset, exact, Source);

    // Among names for one address: public names before internal ones (fewer leading underscores), then shorter.
    private static (int, int, string) Preference(string name) => (name.Length - name.TrimStart('_').Length, name.Length, name);
}

/// <summary>The function that holds an address.</summary>
/// <param name="Name">The function's name, made readable where its compiler encoded it.</param>
/// <param name="Offset">The address's offset from the function's start.</param>
/// <param name="Exact">
/// Whether the module records that the function holds the address; false when the name is the nearest symbol
/// before it, which is the function's only if the function between them has no symbol.
/// </param>
/// <param name="From">Where the name comes from.</param>
internal sealed record NativeSymbol(string Name, ulong Offset, bool Exact, NativeSymbolSource From);
