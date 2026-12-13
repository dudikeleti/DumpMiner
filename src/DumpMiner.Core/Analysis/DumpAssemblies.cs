// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection.Metadata;
using System.Text.RegularExpressions;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using ICSharpCode.Decompiler.Metadata;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The assemblies a decompiled module references, as the dump's runtime loaded them: each rebuilt from the dump, or the
/// same build of its file found outside it. A reference the process never loaded is taken from where the process would
/// have loaded it, when that is on this machine: the folder of the decompiled module's own file, or the runtime's folder
/// when this machine has the same build of the runtime.
/// </summary>
/// <remarks>
/// Also tells the project writer which references the runtime's shared framework supplies, so a project names them
/// through its SDK, and copies the others into the project when it writes one, so the project refers to files it has.
/// </remarks>
internal sealed partial class DumpAssemblies : AssemblyReferenceClassifier, IAssemblyResolver
{
    private readonly DumpSession _session;
    private readonly Dictionary<string, ClrModule> _modules = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MetadataFile?> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly SortedSet<string> _missing = new(StringComparer.OrdinalIgnoreCase);
    private readonly SortedSet<string> _fromThisMachine = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _machinePaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();
    private readonly List<string> _folders = [];
    private readonly string? _referenceFolder;

    /// <param name="session">The open dump.</param>
    /// <param name="runtime">Its runtime.</param>
    /// <param name="moduleFile">The decompiled module's file on this machine, when it was found there; its folder holds references the process did not load.</param>
    /// <param name="referenceFolder">Where to copy the references a project needs as files; null when no project is written.</param>
    public DumpAssemblies(DumpSession session, ClrRuntime runtime, ModuleFile? moduleFile, string? referenceFolder)
    {
        _session = session;
        _referenceFolder = referenceFolder;
        if (moduleFile is { Source: ModuleFileSource.LocalFile } && Path.GetDirectoryName(moduleFile.Path) is { } moduleFolder)
        {
            _folders.Add(moduleFolder);
        }

        foreach (ClrModule module in runtime.EnumerateModules())
        {
            if (!module.IsDynamic && NameOf(module) is { } name)
            {
                _modules.TryAdd(name, module);
            }
        }

        // The same build of the runtime's core library on this machine, at the path the process used, means the same runtime folder.
        if (new ModuleSources(session, runtime.BaseClassLibrary).File() is { Source: ModuleFileSource.LocalFile } coreLibrary
            && Path.GetDirectoryName(coreLibrary.Path) is { } runtimeFolder && !_folders.Contains(runtimeFolder))
        {
            _folders.Add(runtimeFolder);
        }
    }

    /// <summary>Referenced assemblies that neither the dump nor this machine holds, by full name.</summary>
    public IReadOnlyCollection<string> Missing => _missing;

    /// <summary>Referenced assemblies the process did not load, taken from the module's or the runtime's folder on this machine.</summary>
    public IReadOnlyCollection<string> FromThisMachine => _fromThisMachine;

    /// <summary>What the resolved references mean for the code: assemblies read on this machine, and assemblies neither the dump nor this machine holds.</summary>
    public List<string> Notes()
    {
        List<string> notes = [];
        if (_fromThisMachine.Count > 0)
        {
            notes.Add(_fromThisMachine.Count == 1
                ? $"The process had not loaded the assembly {_fromThisMachine.First().Split(',')[0]}, which the module needs, so it was read on this machine, from the folder of the module's file or of the same build of the runtime."
                : string.Create(CultureInfo.InvariantCulture, $"The process had not loaded {_fromThisMachine.Count} assemblies the module needs, directly or through the assemblies it references, so they were read on this machine, from the folder of the module's file or of the same build of the runtime."));
        }

        if (_missing.Count > 0)
        {
            string their = _missing.Count == 1 ? "its" : "their";
            notes.Add($"Neither the dump nor this machine holds {Assemblies(_missing)}, which the module needs, so {their} types are known only by the names the module gives them, and declarations and code that use them may read less well.");
        }

        return notes;
    }

    /// <summary>The simple assembly name of a module: from its assembly name, else its file name.</summary>
    /// <remarks>The runtime gives an assembly's display name on the .NET Framework, and its file's path on .NET.</remarks>
    public static string? NameOf(ClrModule module) =>
        module.AssemblyName is { Length: > 0 } assembly && assembly.Contains(", Version=", StringComparison.Ordinal) ? assembly.Split(',')[0].Trim()
        : (module.Name ?? module.AssemblyName) is { Length: > 0 } path ? Path.GetFileNameWithoutExtension(ModuleExtractor.FileNameOf(path))
        : null;

    /// <summary>Opens <paramref name="module"/>'s image for the decompiler, named by its file name; null with a note when there is none.</summary>
    public static (PEFile? File, ModuleFileSource? Source, string? Note) Open(DumpSession session, ClrModule module, string? copyTo = null)
    {
        var sources = new ModuleSources(session, module);
        if (sources.Image() is not { } image)
        {
            return (null, null, module.IsDynamic
                ? "The module was generated at run time (Reflection.Emit), so the dump holds no image of it; its methods' IL can still be read one at a time."
                : $"The dump lacks part of the module's image, and {sources.FileNote}");
        }

        string fileName = ModuleExtractor.FileNameOf(module.Name ?? module.AssemblyName ?? Hex.Address(module.ImageBase));
        if (copyTo is not null)
        {
            // The name comes from the dump, so it is made a plain file name before it names a file.
            Directory.CreateDirectory(copyTo);
            fileName = Path.Combine(copyTo, PortableFileName.MakeValid(fileName, "module.dll"));
            File.WriteAllBytes(fileName, image.File);
        }

        try
        {
            return (new PEFile(fileName, new MemoryStream(image.File, writable: false)), image.Source, null);
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException)
        {
            return (null, null, $"The module's image is not a .NET assembly the decompiler can read: {ex.Message}");
        }
    }

    public MetadataFile? Resolve(IAssemblyReference reference)
    {
        lock (_lock)
        {
            if (_loaded.TryGetValue(reference.Name, out MetadataFile? known))
            {
                return known;
            }

            MetadataFile? file = Load(reference);
            _loaded[reference.Name] = file;
            return file;
        }
    }

    public MetadataFile? ResolveModule(MetadataFile mainModule, string moduleName) => null;

    public Task<MetadataFile?> ResolveAsync(IAssemblyReference reference) => Task.FromResult(Resolve(reference));

    public Task<MetadataFile?> ResolveModuleAsync(MetadataFile mainModule, string moduleName) => Task.FromResult<MetadataFile?>(null);

    public IDisposable? BeginSnapshot() => null;

    /// <summary>A reference the runtime loaded from a shared framework folder, such as <c>shared/Microsoft.NETCore.App/11.0.0</c>.</summary>
    public override bool IsSharedAssembly(IAssemblyReference reference, [NotNullWhen(true)] out string? runtimePack)
    {
        string? path = _modules.TryGetValue(reference.Name, out ClrModule? module) ? module.Name : _machinePaths.GetValueOrDefault(reference.Name);
        runtimePack = path is not null && SharedFramework().Match(path) is { Success: true } match ? match.Groups["pack"].Value : null;
        return runtimePack is not null;
    }

    /// <summary>A reference the .NET Framework runtime loaded from the global assembly cache.</summary>
    public override bool IsGacAssembly(IAssemblyReference reference) =>
        _modules.TryGetValue(reference.Name, out ClrModule? module) && module.Name?.Contains(@"\assembly\GAC", StringComparison.OrdinalIgnoreCase) == true;

    private PEFile? Load(IAssemblyReference reference)
    {
        if (_modules.TryGetValue(reference.Name, out ClrModule? module))
        {
            bool copy = _referenceFolder is not null && !IsSharedAssembly(reference, out _) && !IsGacAssembly(reference);
            if (Open(_session, module, copy ? _referenceFolder : null).File is { } fromDump)
            {
                return fromDump;
            }
        }

        if (OnThisMachine(reference) is { } path)
        {
            _machinePaths[reference.Name] = path;
            try
            {
                string fileName = path;
                if (_referenceFolder is not null && !IsSharedAssembly(reference, out _))
                {
                    Directory.CreateDirectory(_referenceFolder);
                    fileName = Path.Combine(_referenceFolder, Path.GetFileName(path));
                    File.Copy(path, fileName, overwrite: false);
                }

                var file = new PEFile(fileName, new MemoryStream(File.ReadAllBytes(path), writable: false));
                _fromThisMachine.Add(reference.FullName);
                return file;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
            {
                // Read like a missing reference.
            }
        }

        _missing.Add(reference.FullName);
        return null;
    }

    private string? OnThisMachine(IAssemblyReference reference)
    {
        // The name comes from the module's metadata: one that is not a plain file name must not lead out of the folders.
        if (!PortableFileName.IsValid(reference.Name))
        {
            return null;
        }

        foreach (string path in _folders.SelectMany(f => ((string[])[".dll", ".exe"]).Select(e => Path.Combine(f, reference.Name + e))))
        {
            if (File.Exists(path))
            {
                using var stream = File.OpenRead(path);
                using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
                if (pe.HasMetadata && pe.GetMetadataReader().IsAssembly
                    && pe.GetMetadataReader().GetAssemblyDefinition().GetAssemblyName().Name == reference.Name)
                {
                    return path;
                }
            }
        }

        return null;
    }

    private static string Assemblies(SortedSet<string> names)
    {
        const int Listed = 10;
        string listed = string.Join(", ", names.Take(Listed).Select(static n => n.Split(',')[0]));
        return names.Count switch
        {
            1 => $"the assembly {listed}",
            <= Listed => $"the assemblies {listed}",
            _ => string.Create(CultureInfo.InvariantCulture, $"{names.Count} assemblies, among them {listed}"),
        };
    }

    [GeneratedRegex(@"[\\/]shared[\\/](?<pack>[^\\/]+)[\\/][^\\/]+[\\/][^\\/]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SharedFramework();
}
