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
/// have loaded it, when that is on this machine: the folder of the decompiled module's own file, also inside the program's
/// folder, or the runtime's folder when this machine has the same build of the runtime.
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
    private readonly Dictionary<string, IAssemblyReference> _machineReferences = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();
    private readonly List<string> _folders = [];
    private readonly string? _referenceFolder;
    private readonly string? _runtimeFolder;

    /// <param name="session">The open dump.</param>
    /// <param name="runtime">Its runtime.</param>
    /// <param name="moduleFile">The decompiled module's file on this machine, when it was found there; its folder holds references the process did not load.</param>
    /// <param name="referenceFolder">Where to copy the references a project needs as files; null when no project is written.</param>
    public DumpAssemblies(DumpSession session, ClrRuntime runtime, ModuleFile? moduleFile, string? referenceFolder)
    {
        _session = session;
        _referenceFolder = referenceFolder;
        if (moduleFile is { Source: ModuleFileSource.LocalFile or ModuleFileSource.ProgramFolder } && Path.GetDirectoryName(moduleFile.Path) is { } moduleFolder)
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
        if (runtime.CoreLibrary is { } library && new ModuleSources(session, library).File() is { Source: ModuleFileSource.LocalFile or ModuleFileSource.ProgramFolder } coreLibrary
            && Path.GetDirectoryName(coreLibrary.Path) is { } runtimeFolder)
        {
            _runtimeFolder = runtimeFolder;
            if (!_folders.Contains(runtimeFolder))
            {
                _folders.Add(runtimeFolder);
            }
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
                ? $"The process had not loaded the assembly {_fromThisMachine.First().Split(',')[0]}, which the module's code names, so it was read on this machine: the runtime loads an assembly only when code first uses it, while the decompiler reads every assembly the module's names lead to."
                : string.Create(CultureInfo.InvariantCulture, $"The process had not loaded {_fromThisMachine.Count} assemblies the module's code names, directly or through the assemblies it references, so they were read on this machine: the runtime loads an assembly only when code first uses it, while the decompiler reads every assembly the module's names lead to."));
        }

        if (_missing.Count > 0)
        {
            string their = _missing.Count == 1 ? "its" : "their";
            notes.Add($"Neither the dump nor this machine holds {Assemblies(_missing)}, which the module needs, so {their} types are known only by the names the module gives them, and declarations and code that use them may read less well.");
        }

        return notes;
    }

    /// <summary>
    /// The assemblies read on this machine, by name: where each was read, which of the assemblies the decompiler read
    /// reference it, and the types it forwards to other assemblies, among them those <paramref name="module"/> names.
    /// </summary>
    /// <param name="module">The decompiled module.</param>
    public List<LocalAssembly> ReadOnThisMachine(MetadataFile module)
    {
        ArgumentNullException.ThrowIfNull(module);
        lock (_lock)
        {
            string self = AssemblyName(module);
            MetadataFile[] read = [.. _loaded.Values.OfType<MetadataFile>().Where(f => !string.Equals(AssemblyName(f), self, StringComparison.OrdinalIgnoreCase))];
            List<LocalAssembly> listed = [];
            foreach ((string name, IAssemblyReference reference) in _machineReferences.OrderBy(static r => r.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (_loaded.GetValueOrDefault(name) is not { } file || _machinePaths.GetValueOrDefault(name) is not { } path)
                {
                    continue;
                }

                MetadataReader metadata = file.Metadata;
                Dictionary<(string Namespace, string Name), string> forwarders = Forwarders(metadata);
                listed.Add(new LocalAssembly(
                    name,
                    metadata.IsAssembly ? metadata.GetAssemblyDefinition().Version.ToString() : null,
                    reference.Version?.ToString(),
                    path,
                    string.Equals(Path.GetDirectoryName(path), _runtimeFolder, StringComparison.OrdinalIgnoreCase) ? LocalAssemblyFolder.Runtime : LocalAssemblyFolder.Module,
                    References(module.Metadata, name),
                    [.. read.Where(f => References(f.Metadata, name)).Select(AssemblyName).Distinct(StringComparer.OrdinalIgnoreCase)],
                    forwarders.Count,
                    [.. forwarders.Values.CountBy(static to => to, StringComparer.OrdinalIgnoreCase).OrderByDescending(static c => c.Value).ThenBy(static c => c.Key, StringComparer.Ordinal).Select(static c => c.Key)],
                    ForwardedTypesUsed(module.Metadata, name, forwarders)));
            }

            return listed;
        }
    }

    private static string AssemblyName(MetadataFile file) =>
        file.Metadata.IsAssembly ? file.Metadata.GetString(file.Metadata.GetAssemblyDefinition().Name) : Path.GetFileNameWithoutExtension(file.FileName);

    private static bool References(MetadataReader metadata, string name) =>
        metadata.AssemblyReferences.Any(h => string.Equals(metadata.GetString(metadata.GetAssemblyReference(h).Name), name, StringComparison.OrdinalIgnoreCase));

    // The top-level types an assembly forwards, each to the assembly that defines it.
    private static Dictionary<(string Namespace, string Name), string> Forwarders(MetadataReader metadata)
    {
        Dictionary<(string, string), string> forwarders = [];
        foreach (ExportedTypeHandle handle in metadata.ExportedTypes)
        {
            ExportedType type = metadata.GetExportedType(handle);
            if (type.IsForwarder && type.Implementation.Kind == HandleKind.AssemblyReference)
            {
                string to = metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)type.Implementation).Name);
                forwarders.TryAdd((metadata.GetString(type.Namespace), metadata.GetString(type.Name)), to);
            }
        }

        return forwarders;
    }

    // The types the module names in an assembly that forwards them, with the assembly that defines each.
    private static List<ForwardedType> ForwardedTypesUsed(MetadataReader module, string assembly, Dictionary<(string Namespace, string Name), string> forwarders)
    {
        List<ForwardedType> used = [];
        if (forwarders.Count == 0)
        {
            return used;
        }

        foreach (TypeReferenceHandle handle in module.TypeReferences)
        {
            TypeReference type = module.GetTypeReference(handle);
            if (type.ResolutionScope.Kind == HandleKind.AssemblyReference
                && string.Equals(module.GetString(module.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name), assembly, StringComparison.OrdinalIgnoreCase)
                && module.GetString(type.Namespace) is var space && module.GetString(type.Name) is var name
                && forwarders.TryGetValue((space, name), out string? to))
            {
                used.Add(new ForwardedType(space.Length == 0 ? name : $"{space}.{name}", to));
            }
        }

        return [.. used.OrderBy(static t => t.Type, StringComparer.Ordinal)];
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
                _machineReferences[reference.Name] = reference;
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
