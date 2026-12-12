// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using DumpMiner.Serialization;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.CSharp.Transforms;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// C# of a method, a type or a whole module of a dump, decompiled from the module's image as the dump holds it, or from
/// the same build of its file.
/// </summary>
public sealed record DecompileReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>Complete; partial when another runtime in the dump could not be opened; failed when nothing was decompiled.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why nothing was decompiled, such as <c>no-runtime</c> or <c>image-not-found</c>; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>What was asked for, as given.</summary>
    public required string Target { get; init; }

    /// <summary>What the target was found to be; null when the dump has no runtime.</summary>
    public required DecompiledItem? Item { get; init; }

    /// <summary>Where the module's image was read: the dump, or the same build of its file found elsewhere; null when it was not found.</summary>
    public required ModuleFileSource? Source { get; init; }

    /// <summary>The decompiler and its version.</summary>
    public required DecompilerInfo Decompiler { get; init; }

    /// <summary>The C# code; null when a project was written instead, or nothing was decompiled.</summary>
    public required string? Code { get; init; }

    /// <summary>The project written for a module; null otherwise.</summary>
    public required DecompiledProject? Project { get; init; }

    /// <summary>String literals of the code replaced by <c>"&lt;withheld&gt;"</c> because the caller withholds the program's data; 0 when they are shown.</summary>
    public required int WithheldStrings { get; init; }

    /// <summary>What the code may lack and why, such as referenced assemblies that neither the dump nor this machine holds.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>What <see cref="Code"/> says in place of a withheld string literal.</summary>
    public const string WithheldString = "<withheld>";

    /// <summary>The hint for an address that is no method, a name that is no type and a module the dump lacks.</summary>
    public const string TargetHint =
        "Give a method's descriptor (methodDesc) or an address in its native code as 0x and hexadecimal digits, a type's full name as Namespace.Type (Outer+Inner for a nested type, Name`1 for a generic one) optionally after Module.dll!, or a module's file name such as App.dll with a project folder.";

    /// <summary>Decompiles <paramref name="target"/> in an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="target">
    /// A method: its descriptor or an address in its native code, as <c>0x</c> and hexadecimal digits. A type: its full
    /// name, optionally after its module's file name and <c>!</c>. A module: its file name, only with
    /// <see cref="DecompileOptions.ProjectFolder"/>.
    /// </param>
    /// <param name="options">Where to write a project, and whether to withhold string literals.</param>
    /// <param name="cancellationToken">Stops the decompiler.</param>
    /// <exception cref="UnknownMethodException">The address is neither a method descriptor nor in a method's native code.</exception>
    /// <exception cref="UnknownTypeException">No module of the dump defines a type of that name, or the dump has no module of that name.</exception>
    /// <exception cref="ArgumentException">The target is ambiguous, or names a module without a project folder.</exception>
    public static DecompileReport Read(DumpSession session, string target, DecompileOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        options ??= new DecompileOptions();
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        var report = new DecompileReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = dump,
            Status = AnalysisStatus.Failed,
            ReasonCode = OutcomeReason.NoRuntime,
            Target = target,
            Item = null,
            Source = null,
            Decompiler = DecompilerInfo.Current,
            Code = null,
            Project = null,
            WithheldStrings = 0,
            Notes = [],
        };
        if (session.Runtime is not { } runtime)
        {
            return report;
        }

        (ClrModule module, DecompiledItem item, EntityHandle? handle) = Find(session, runtime, target.Trim());
        if (item.Kind == DecompiledKind.Module && options.ProjectFolder is null)
        {
            throw new ArgumentException($"{target} is a module: a module decompiles into a project, so give a folder for it.", nameof(target));
        }

        (PEFile? file, ModuleFileSource? source, string? note) = DumpAssemblies.Open(session, module);
        if (file is null)
        {
            return report with { ReasonCode = OutcomeReason.ImageNotFound, Item = item, Notes = [note!] };
        }

        var sources = new ModuleSources(session, module);
        var settings = new DecompilerSettings { ThrowOnAssemblyResolveErrors = false };
        using (file)
        {
            if (item.Kind == DecompiledKind.Module)
            {
                return WriteProject(report, session, runtime, file, sources.File(), options.ProjectFolder!, settings, item, source, cancellationToken);
            }

            var references = new DumpAssemblies(session, runtime, sources.File(), referenceFolder: null);
            var decompiler = new CSharpDecompiler(file, references, settings) { CancellationToken = cancellationToken };
            var withheld = new StringLiteralWithholder();
            if (options.WithholdStrings)
            {
                decompiler.AstTransforms.Add(withheld);
            }

            string code = item.Kind == DecompiledKind.Method
                ? decompiler.DecompileAsString(handle!.Value)
                : decompiler.DecompileTypeAsString(new FullTypeName(item.Name));
            return report with
            {
                Status = RetainedAnalysis.StatusOf(dump, measured: true),
                ReasonCode = null,
                Item = item,
                Source = source,
                Code = code.Replace("\r\n", "\n", StringComparison.Ordinal),
                WithheldStrings = withheld.Count,
                Notes = ReferenceNotes(references),
            };
        }
    }

    private static DecompileReport WriteProject(DecompileReport report, DumpSession session, ClrRuntime runtime, PEFile file, ModuleFile? moduleFile, string folder, DecompilerSettings settings, DecompiledItem item, ModuleFileSource? source, CancellationToken cancellationToken)
    {
        string root = Path.GetFullPath(folder);
        if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
        {
            throw new ArgumentException($"The project folder {root} is not empty.", nameof(folder));
        }

        Directory.CreateDirectory(root);
        var references = new DumpAssemblies(session, runtime, moduleFile, Path.Combine(root, "references"));
        var project = new WholeProjectDecompiler(settings, references, projectWriter: null, references, debugInfoProvider: null)
        {
            // The dump reader and the decompiler's own caches are read by one thread at a time.
            MaxDegreeOfParallelism = 1,
        };
        project.DecompileProject(file, root, cancellationToken);
        string[] files = [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)];
        return report with
        {
            Status = RetainedAnalysis.StatusOf(report.Dump, measured: true),
            ReasonCode = null,
            Item = item,
            Source = source,
            Project = new DecompiledProject(root, files.First(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)), files),
            Notes = ReferenceNotes(references),
        };
    }

    private static List<string> ReferenceNotes(DumpAssemblies references)
    {
        List<string> notes = [];
        if (references.FromThisMachine.Count > 0)
        {
            notes.Add(references.FromThisMachine.Count == 1
                ? $"The process had not loaded the assembly {references.FromThisMachine.First().Split(',')[0]}, so the decompiler read it on this machine, from the folder of the module's file or of the same build of the runtime."
                : string.Create(CultureInfo.InvariantCulture, $"The process had not loaded {references.FromThisMachine.Count} of the assemblies the code references, so the decompiler read them on this machine, from the folder of the module's file or of the same build of the runtime."));
        }

        if (references.Missing.Count > 0)
        {
            string their = references.Missing.Count == 1 ? "its" : "their";
            notes.Add($"Neither the dump nor this machine holds {Assemblies(references.Missing)}, which the code references, so the decompiler knows {their} types only by the names the module gives them, and code that uses them may read less well.");
        }

        return notes;
    }

    private static string Assemblies(IReadOnlyCollection<string> names)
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

    private static (ClrModule Module, DecompiledItem Item, EntityHandle? Handle) Find(DumpSession session, ClrRuntime runtime, string target)
    {
        if (target.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (!ulong.TryParse(target.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong address))
            {
                throw new ArgumentException($"{target} is not an address: give 0x and 1 to 16 hexadecimal digits.", nameof(target));
            }

            ClrMethod method = runtime.GetMethodByHandle(address) ?? runtime.GetMethodByInstructionPointer(address) ?? throw new UnknownMethodException(address);
            MethodRef reference = ClrMapping.Method(method);
            if ((method.MetadataToken & 0xFFFFFF) == 0)
            {
                throw new ArgumentException($"{reference.Name} has no metadata token: the runtime made it, so it has no IL to decompile.", nameof(target));
            }

            return (method.Type.Module, new DecompiledItem(DecompiledKind.Method, reference.Name, FileName(method.Type.Module), reference.MetadataToken, reference), MetadataTokens.EntityHandle(method.MetadataToken));
        }

        int bang = target.IndexOf('!', StringComparison.Ordinal);
        string? moduleName = bang >= 0 ? target[..bang].Trim() : IsModuleTarget(target) ? target : null;
        string? typeName = bang >= 0 ? target[(bang + 1)..].Trim() : moduleName is null ? target : null;
        ClrModule[] modules = [.. runtime.EnumerateModules().Where(m => !m.IsDynamic && (moduleName is null || Matches(m, moduleName)))];
        if (moduleName is not null && modules.Length == 0)
        {
            throw new UnknownTypeException(target, $"The dump's runtime has no module named {moduleName}.");
        }

        if (typeName is null)
        {
            ClrModule module = modules.DistinctBy(static m => m.ImageBase).Count() == 1
                ? modules[0]
                : throw new ArgumentException($"{moduleName} names {modules.Length} modules of the dump: give the file name with its folder's version, or decompile one of their types.", nameof(target));
            return (module, new DecompiledItem(DecompiledKind.Module, DumpAssemblies.NameOf(module) ?? moduleName!, FileName(module), null, null), null);
        }

        List<(ClrModule Module, TypeDefinitionHandle Handle)> found = [];
        foreach (ClrModule module in modules.DistinctBy(static m => m.ImageBase))
        {
            if (new ModuleSources(session, module).Metadata() is not { } metadata)
            {
                continue;
            }

            using (metadata.Provider)
            {
                MetadataReader reader = metadata.Provider.GetMetadataReader();
                foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
                {
                    if (FullName(reader, handle) == typeName)
                    {
                        found.Add((module, handle));
                    }
                }
            }
        }

        return found switch
        {
            [] => throw new UnknownTypeException(target, moduleName is null
                ? $"No module of the dump defines a type named {typeName}."
                : $"{moduleName} defines no type named {typeName}."),
            [var only] => (only.Module, new DecompiledItem(DecompiledKind.Type, typeName, FileName(only.Module), ILNames.Token(MetadataTokens.GetToken(only.Handle)), null), only.Handle),
            _ => throw new ArgumentException($"{typeName} is defined in {string.Join(", ", found.Select(f => FileName(f.Module)))}: name the module, as {FileName(found[0].Module)}!{typeName}.", nameof(target)),
        };
    }

    /// <summary>Whether <paramref name="target"/> names a whole module, which decompiles only into a project.</summary>
    public static bool IsModuleTarget(string target) =>
        target.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    private static bool Matches(ClrModule module, string name) =>
        string.Equals(FileName(module), name, StringComparison.OrdinalIgnoreCase)
        || string.Equals(DumpAssemblies.NameOf(module), name, StringComparison.OrdinalIgnoreCase);

    private static string FileName(ClrModule module) => ModuleExtractor.FileNameOf(module.Name ?? module.AssemblyName ?? Hex.Address(module.ImageBase));

    /// <summary>A type's name as reflection writes it: <c>Namespace.Outer+Inner</c>, generic types with their arity, <c>List`1</c>.</summary>
    private static string FullName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        TypeDefinition type = reader.GetTypeDefinition(handle);
        string name = reader.GetString(type.Name);
        TypeDefinitionHandle declaring = type.GetDeclaringType();
        if (!declaring.IsNil)
        {
            return $"{FullName(reader, declaring)}+{name}";
        }

        string space = reader.GetString(type.Namespace);
        return space.Length == 0 ? name : $"{space}.{name}";
    }

    /// <summary>Replaces each string literal and the text of each interpolated string with a placeholder, and counts them.</summary>
    private sealed class StringLiteralWithholder : IAstTransform
    {
        public int Count { get; private set; }

        public void Run(AstNode rootNode, TransformContext context)
        {
            foreach (AstNode node in rootNode.Descendants)
            {
                switch (node)
                {
                    case PrimitiveExpression { Value: string } literal:
                        literal.Value = WithheldString;
                        Count++;
                        break;
                    case InterpolatedStringText { Text.Length: > 0 } text:
                        text.Text = WithheldString;
                        Count++;
                        break;
                }
            }
        }
    }
}

/// <summary>How to decompile.</summary>
public sealed record DecompileOptions
{
    /// <summary>A new or empty folder to write a module's project into; needed for a module, and not used for a method or type.</summary>
    public string? ProjectFolder { get; init; }

    /// <summary>Whether to replace string literals, which are the program's data, by a placeholder.</summary>
    public bool WithholdStrings { get; init; }
}

/// <summary>What a decompile target was found to be.</summary>
/// <param name="Kind">A method, a type or a module.</param>
/// <param name="Name">The method's name, the type's full name as reflection writes it, or the module's assembly name.</param>
/// <param name="Module">The module's file name.</param>
/// <param name="MetadataToken">The method's or type's metadata token; null for a module.</param>
/// <param name="Method">The method; null for a type or a module.</param>
public sealed record DecompiledItem(DecompiledKind Kind, string Name, string Module, string? MetadataToken, MethodRef? Method);

/// <summary>What was decompiled. New kinds may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<DecompiledKind>))]
public enum DecompiledKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>One method.</summary>
    Method,

    /// <summary>One type, with its members and nested types.</summary>
    Type,

    /// <summary>A whole module, as a project.</summary>
    Module,
}

/// <summary>The decompiler DumpMiner uses.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Version">Its version.</param>
public sealed record DecompilerInfo(string Name, string Version)
{
    /// <summary>ICSharpCode.Decompiler, the engine of ILSpy, as this build of DumpMiner ships it.</summary>
    public static DecompilerInfo Current { get; } = new(
        "ICSharpCode.Decompiler",
        typeof(CSharpDecompiler).Assembly.GetName().Version?.ToString() ?? "unknown");
}

/// <summary>A C# project written for a module.</summary>
/// <param name="Folder">The project's folder.</param>
/// <param name="ProjectFile">The project file, relative to the folder.</param>
/// <param name="Files">Every file written, relative to the folder, with <c>/</c> between folders: the project file, a C# file per type and namespace folder, and in <c>references/</c> the referenced assemblies the project builds against.</param>
public sealed record DecompiledProject(string Folder, string ProjectFile, IReadOnlyList<string> Files);

/// <summary>No module of the dump defines a type of the name given, or the dump has no module of that name.</summary>
public sealed class UnknownTypeException : Exception
{
    /// <summary>Creates the exception for <paramref name="target"/>.</summary>
    public UnknownTypeException(string target, string message)
        : base(message) => Target = target;

    /// <inheritdoc/>
    public UnknownTypeException()
    {
    }

    /// <inheritdoc/>
    public UnknownTypeException(string message)
        : base(message)
    {
    }

    /// <inheritdoc/>
    public UnknownTypeException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The target as given.</summary>
    public string? Target { get; }
}
