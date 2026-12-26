// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Source lines of the managed methods of a dump, from the portable PDBs of its modules. A module's PDB is looked for
/// where its debug directory says it was written, next to the module, in the program's folder, embedded in the module,
/// then in the symbol cache and, for a module of the .NET runtime, on symbol servers; a PDB counts only when its ID is
/// the one the module records.
/// </summary>
internal sealed class SourceLines(DumpSession session) : IDisposable
{
    private static readonly byte[] PortableSignature = "BSJB"u8.ToArray();
    private static readonly byte[] WindowsSignature = "Microsoft C/C++ MSF 7.00"u8.ToArray();

    private readonly Dictionary<ulong, ModulePdb> _modules = [];

    /// <summary>Where the IL instruction at <paramref name="ilOffset"/> of <paramref name="method"/> comes from, or why that is not known.</summary>
    public (SourceLocation? Location, SourceNote? Note) Find(ClrMethod method, int ilOffset) => Find(method.Type.Module, method.MetadataToken, ilOffset);

    /// <summary>Where the IL instruction at <paramref name="ilOffset"/> of the method <paramref name="methodToken"/> of <paramref name="module"/> comes from, or why that is not known.</summary>
    public (SourceLocation? Location, SourceNote? Note) Find(ClrModule module, int methodToken, int ilOffset)
    {
        ModulePdb pdb = PdbOf(module);
        if (pdb.Reader is not { } reader)
        {
            return (null, pdb.Note);
        }

        int row = methodToken & 0x00FFFFFF;
        if (methodToken >> 24 != 0x06 || row == 0 || row > reader.MethodDebugInformation.Count)
        {
            return (null, SourceNote.NoSequencePoint);
        }

        // The last visible sequence point at or before the instruction, as debuggers and SOS choose it.
        SequencePoint? nearest = null;
        foreach (SequencePoint point in reader.GetMethodDebugInformation(MetadataTokens.MethodDebugInformationHandle(row)).GetSequencePoints())
        {
            if (point.Offset > ilOffset)
            {
                break;
            }

            if (!point.IsHidden)
            {
                nearest = point;
            }
        }

        return nearest is { } found
            ? (new SourceLocation(reader.GetString(reader.GetDocument(found.Document).Name), found.StartLine, found.StartColumn), null)
            : (null, SourceNote.NoSequencePoint);
    }

    /// <summary>
    /// The names the PDB gives the local variable slots of <paramref name="method"/> where the IL instruction at
    /// <paramref name="ilOffset"/> runs: in the innermost scope that holds the instruction. When the offset is not known, a
    /// slot is named only when every scope gives it the same name. A slot the compiler made for itself, which the PDB
    /// names not or hides from debuggers, has no name. Null when the module's PDB is not read, and <see cref="Find(ClrMethod, int)"/>'s
    /// note says why.
    /// </summary>
    public IReadOnlyDictionary<int, string>? LocalNames(ClrMethod method, int? ilOffset) => LocalNames(method.Type.Module, method.MetadataToken, ilOffset);

    /// <inheritdoc cref="LocalNames(ClrMethod, int?)"/>
    /// <param name="module">The module that defines the method.</param>
    /// <param name="methodToken">The method's token.</param>
    /// <param name="ilOffset">Where in the method; null when it is not known.</param>
    public IReadOnlyDictionary<int, string>? LocalNames(ClrModule module, int methodToken, int? ilOffset)
    {
        if (PdbOf(module).Reader is not { } reader)
        {
            return null;
        }

        Dictionary<int, string> names = [];
        int row = methodToken & 0x00FFFFFF;
        if (methodToken >> 24 != 0x06 || row == 0 || row > reader.MethodDebugInformation.Count)
        {
            return names;
        }

        Dictionary<int, (int Length, string Name)> innermost = [];
        HashSet<int> ambiguous = [];
        foreach (LocalScopeHandle handle in reader.GetLocalScopes(MetadataTokens.MethodDefinitionHandle(row)))
        {
            LocalScope scope = reader.GetLocalScope(handle);
            bool holds = ilOffset is { } offset && scope.StartOffset <= offset && offset < scope.EndOffset;
            foreach (LocalVariableHandle variableHandle in scope.GetLocalVariables())
            {
                System.Reflection.Metadata.LocalVariable variable = reader.GetLocalVariable(variableHandle);
                if ((variable.Attributes & LocalVariableAttributes.DebuggerHidden) != 0)
                {
                    continue;
                }

                string name = reader.GetString(variable.Name);
                if (ilOffset is null)
                {
                    if (names.TryGetValue(variable.Index, out string? other) && other != name)
                    {
                        ambiguous.Add(variable.Index);
                    }

                    names[variable.Index] = name;
                }
                else if (holds && (!innermost.TryGetValue(variable.Index, out var found) || scope.Length < found.Length))
                {
                    innermost[variable.Index] = (scope.Length, name);
                }
            }
        }

        if (ilOffset is not null)
        {
            return innermost.ToDictionary(e => e.Key, e => e.Value.Name);
        }

        foreach (int index in ambiguous)
        {
            names.Remove(index);
        }

        return names;
    }

    public void Dispose()
    {
        foreach (ModulePdb pdb in _modules.Values)
        {
            pdb.Provider?.Dispose();
        }
    }

    private ModulePdb PdbOf(ClrModule module)
    {
        if (!_modules.TryGetValue(module.Address, out ModulePdb? pdb))
        {
            pdb = Open(module);
            _modules.Add(module.Address, pdb);
        }

        return pdb;
    }

    private ModulePdb Open(ClrModule module)
    {
        PdbInfo? recorded = module.IsDynamic ? null : module.Pdb;
        bool windows = false;
        if (recorded is { Path: { Length: > 0 } recordedPath, Guid: var id })
        {
            string fileName = DacLocator.FileName(recordedPath);
            string? moduleFolder = module.Name is { } modulePath && DacLocator.IsLocalPath(modulePath) ? Path.GetDirectoryName(modulePath) : null;
            foreach (string? candidate in (string?[])[DacLocator.IsLocalPath(recordedPath) ? recordedPath : null, moduleFolder is null ? null : Path.Combine(moduleFolder, fileName), .. session.Files.Program?.Named(fileName) ?? []])
            {
                switch (candidate is null ? PdbKind.None : Classify(candidate, id))
                {
                    case PdbKind.Portable:
                        return Opened(MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(candidate!)));
                    case PdbKind.Windows:
                        windows = true;
                        break;
                }
            }
        }

        if (!module.IsDynamic && module.ImageBase != 0 && Embedded(module.ImageBase) is { } embedded)
        {
            return Opened(embedded);
        }

        if (recorded is { Path: { Length: > 0 } path, Guid: var pdbId } && module.Name is { } name &&
            session.Files.FindPortablePdb(name, DacLocator.FileName(path), pdbId, file => Classify(file, pdbId) == PdbKind.Portable ? null : "not the portable PDB the module records.") is { } fetched)
        {
            return Opened(MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(fetched)));
        }

        return new ModulePdb(null, null, windows ? SourceNote.WindowsPdb : recorded is null ? SourceNote.NoPdb : SourceNote.PdbNotFound);

        static ModulePdb Opened(MetadataReaderProvider provider) => new(provider, provider.GetMetadataReader(), null);
    }

    private MetadataReaderProvider? Embedded(ulong imageBase)
    {
        try
        {
            return PeImageRebuilder.ReadEmbeddedPdb(session.Target.DataReader.Read, imageBase);
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidDataException)
        {
            return null;
        }
    }

    // A portable PDB counts only when its ID begins with the GUID the module records.
    private static PdbKind Classify(string path, Guid id)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            Span<byte> start = stackalloc byte[WindowsSignature.Length];
            int read = stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
            if (start[..read].StartsWith(WindowsSignature))
            {
                return PdbKind.Windows;
            }

            if (!start[..read].StartsWith(PortableSignature))
            {
                return PdbKind.None;
            }

            stream.Position = 0;
            using var provider = MetadataReaderProvider.FromPortablePdbStream(stream, MetadataStreamOptions.LeaveOpen);
            return provider.GetMetadataReader().DebugMetadataHeader is { Id: { Length: >= 16 } pdbId } && new Guid(pdbId.AsSpan(0, 16)) == id
                ? PdbKind.Portable
                : PdbKind.None;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            return PdbKind.None;
        }
    }

    private enum PdbKind
    {
        None,
        Portable,
        Windows,
    }

    private sealed record ModulePdb(MetadataReaderProvider? Provider, MetadataReader? Reader, SourceNote? Note);
}
