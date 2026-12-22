// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Symbols;

namespace DumpMiner.Native;

/// <summary>
/// Finds the names of a module's own functions, beyond those it exports, where native debuggers find them: for an ELF
/// module, the full symbol table of its file, else its separate debug file, found by its build ID in the debug folders
/// and the symbol cache, or by the name its file records next to the module or in the program's folder; for a Windows
/// module, the public symbols of its PDB, at the path its build recorded, next to the module, in the program's folder, or
/// in the symbol cache. Symbol servers are asked
/// only for the debug files of a runtime installation's modules, as for every other file, so that no name of the
/// application's own files leaves the machine, and only for the parts that name functions.
/// </summary>
/// <param name="files">The program's folder, the symbol cache and servers; null to look only where debuggers do on this machine.</param>
/// <param name="debugFolders">Where debug files are installed, by build ID and by path, as <c>/usr/lib/debug</c>.</param>
internal sealed class NativeSymbolFiles(SymbolStoreFileLocator? files, IReadOnlyList<string> debugFolders)
{
    private const int MaxSymbols = 1 << 22;

    /// <summary>The debug folder that Linux distributions install debug files in, and that GDB reads by default.</summary>
    public static IReadOnlyList<string> DefaultDebugFolders { get; } = ["/usr/lib/debug"];

    /// <summary>The names of <paramref name="module"/>'s functions from its best source beyond its exports; null when none was found.</summary>
    public SymbolTable? Find(NativeModule module) => module.IsElf ? Elf(module) : module.IsPE ? Pe(module) : null;

    private SymbolTable? Elf(NativeModule module)
    {
        ImmutableArray<byte> buildId = module.Info.BuildId;
        if (buildId.IsDefaultOrEmpty || ElfHeaders.TryRead(module) is not { LoadBias: var bias })
        {
            return null;
        }

        string id = Convert.ToHexString(buildId.AsSpan());
        string? image = module.ImagePath;
        ElfSymbolFile? own = image is null ? null : ElfSymbolFile.TryRead(image);
        if (own is { Functions.Count: > 0 })
        {
            return Table(own.Functions, bias, NativeSymbolSource.SymbolTable);
        }

        foreach (string candidate in DebugFileCandidates(module.Info.FileName, image, id, own?.DebugLink))
        {
            if (DebugFileOf(candidate, id, own?.DebugLink) is { } debug)
            {
                return Table(debug.Functions, bias, NativeSymbolSource.DebugFile);
            }
        }

        return files?.FindElfDebugFile(module.Info.FileName, buildId, path => DebugFileOf(path, id, link: null) is null ? $"not the debug file of build {id}." : null) is { } cached
            && DebugFileOf(cached, id, link: null) is { } fromCache
            ? Table(fromCache.Functions, bias, NativeSymbolSource.DebugFile)
            : null;
    }

    // The places GDB looks, in its order: by build ID in each debug folder, then by the name the module's file records,
    // next to the module, in a .debug folder next to it, and under each debug folder at the module's folder. The .NET
    // runtime's own debug files, as dotnet-symbol downloads them, lie next to the module with .dbg added to its name.
    private IEnumerable<string> DebugFileCandidates(string recordedPath, string? image, string id, (string Name, uint Crc)? link)
    {
        string idPath = Path.Combine(id[..2].ToLowerInvariant(), $"{id[2..].ToLowerInvariant()}.debug");
        foreach (string folder in debugFolders)
        {
            yield return Path.Combine(folder, ".build-id", idPath);
        }

        List<string> moduleFolders = [];
        if (DacLocator.IsLocalPath(recordedPath) && Path.GetDirectoryName(recordedPath) is { Length: > 0 } recordedFolder)
        {
            moduleFolders.Add(recordedFolder);
        }

        if (image is not null && Path.GetDirectoryName(image) is { Length: > 0 } imageFolder && !moduleFolders.Contains(imageFolder))
        {
            moduleFolders.Add(imageFolder);
        }

        // The name comes from a file: only a plain file name is followed, never a path.
        if (link is { Name: var name } && PortableFileName.IsValid(name))
        {
            foreach (string folder in moduleFolders)
            {
                yield return Path.Combine(folder, name);
                yield return Path.Combine(folder, ".debug", name);
                foreach (string debugFolder in debugFolders)
                {
                    yield return Path.Join(debugFolder, folder, name);
                }
            }

            foreach (string file in files?.Program?.Named(name) ?? [])
            {
                yield return file;
            }
        }

        string fileName = DacLocator.FileName(recordedPath);
        if (PortableFileName.IsValid(fileName))
        {
            foreach (string folder in moduleFolders)
            {
                yield return Path.Combine(folder, $"{fileName}.dbg");
            }

            foreach (string file in files?.Program?.Named($"{fileName}.dbg") ?? [])
            {
                yield return file;
            }
        }
    }

    // A debug file of the module's build: one that records the same build ID, or when it records none, whose CRC-32 is
    // the one the module's file records for it. It must hold a symbol table.
    private static ElfSymbolFile? DebugFileOf(string path, string id, (string Name, uint Crc)? link)
    {
        if (!File.Exists(path) || ElfSymbolFile.TryRead(path) is not { Functions.Count: > 0 } debug)
        {
            return null;
        }

        bool same = debug.BuildId is { } recorded
            ? string.Equals(recorded, id, StringComparison.OrdinalIgnoreCase)
            : link is { Crc: var crc } && Crc32.OfFile(path) == crc;
        return same ? debug : null;
    }

    private static SymbolTable? Table(IReadOnlyList<(ulong Address, ulong Size, string Name)> functions, ulong bias, NativeSymbolSource source) =>
        functions.Count is 0 or > MaxSymbols
            ? null
            : new SymbolTable([.. functions.Select(f => (bias + f.Address, bias + f.Address + f.Size, f.Name))], source);

    private SymbolTable? Pe(NativeModule module)
    {
        if (PeHeaders.TryRead(module) is not { Sections.Count: > 0 } headers || headers.CodeViewPdb(module) is not var (recorded, id, age))
        {
            return null;
        }

        string pdbName = DacLocator.FileName(recorded);
        if (!PortableFileName.IsValid(pdbName))
        {
            return null;
        }

        List<string> candidates = [];
        if (DacLocator.IsLocalPath(recorded) && Path.IsPathFullyQualified(recorded))
        {
            candidates.Add(recorded);
        }

        foreach (string? folder in new[] { DacLocator.IsLocalPath(module.Info.FileName) ? Path.GetDirectoryName(module.Info.FileName) : null, module.ImagePath is { } image ? Path.GetDirectoryName(image) : null })
        {
            if (folder is { Length: > 0 } && Path.Combine(folder, pdbName) is var next && !candidates.Contains(next))
            {
                candidates.Add(next);
            }
        }

        candidates.AddRange((files?.Program?.Named(pdbName) ?? []).Except(candidates));

        string? Check(string path) => PdbFile.TryRead(path, withFunctions: false) is { } pdb && pdb.Id == id && pdb.Age == age
            ? null
            : $"not the PDB of build {id:N} age {age}.";

        string? found = candidates.FirstOrDefault(c => File.Exists(c) && Check(c) is null)
            ?? files?.FindPdb(pdbName, id, age, Check);
        if (found is null || PdbFile.TryRead(found) is not { } pdbFile || pdbFile.Functions.Count + pdbFile.Procedures.Count is 0 or > MaxSymbols)
        {
            return null;
        }

        // The compiler's procedures name every function with its size; public symbols name the rest, as in a PDB
        // stripped of private symbols. A public symbol inside a procedure is an alias of it, or a label in its code.
        IReadOnlyList<uint> sections = headers.Sections;
        ulong? Address(ushort section, uint offset) => section >= 1 && section <= sections.Count ? module.Base + sections[section - 1] + offset : null;
        List<(ulong Start, ulong End, string Name)> symbols = [];
        foreach ((ushort section, uint offset, uint size, string name) in pdbFile.Procedures)
        {
            if (Address(section, offset) is { } start)
            {
                symbols.Add((start, start + size, name));
            }
        }

        ulong[] starts = [.. symbols.Select(s => s.Start).Order()];
        ulong[] ends = [.. symbols.OrderBy(s => s.Start).Select(s => s.End)];
        foreach ((ushort section, uint offset, string name) in pdbFile.Functions)
        {
            if (Address(section, offset) is { } start && !InsideProcedure(starts, ends, start))
            {
                symbols.Add((start, 0, name));
            }
        }

        return symbols.Count == 0 ? null : new SymbolTable(symbols, NativeSymbolSource.Pdb);
    }

    private static bool InsideProcedure(ulong[] starts, ulong[] ends, ulong address)
    {
        int index = Array.BinarySearch(starts, address);
        index = index < 0 ? ~index - 1 : index;
        return index >= 0 && address < ends[index];
    }
}
