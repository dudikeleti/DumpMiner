// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Serialization;

namespace DumpMiner.Modules;

/// <summary>The modules of a dump and the result of extracting them, as <c>dumpminer modules --json</c> writes them.</summary>
public sealed record ModuleReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>
    /// The dump. Its symbol notes include the lookups made while modules were extracted. A runtime that could not be
    /// opened means that the modules only it lists are missing.
    /// </summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>PE modules, by address.</summary>
    public required IReadOnlyList<DumpModule> Modules { get; init; }

    /// <summary>
    /// Names of modules the runtime lists without a PE image in memory, such as those generated with
    /// System.Reflection.Emit. They cannot be extracted.
    /// </summary>
    public required IReadOnlyList<string> ModulesWithoutImage { get; init; }

    /// <summary>Extraction results; empty when no files were extracted.</summary>
    public required IReadOnlyList<ModuleExtraction> Extractions { get; init; }

    /// <summary>What the modules' files say about themselves, one per module listed; empty unless it was asked for.</summary>
    public IReadOnlyList<ModuleImageInfo> Images { get; init; } = [];

    /// <summary>
    /// Native libraries that are not PE files, by address: the ELF executable, shared objects and dynamic loader of a
    /// Linux process, the Mach-O images of a macOS one. Empty for a Windows dump, whose native modules are PE files and
    /// in <see cref="Modules"/>.
    /// </summary>
    public IReadOnlyList<NativeLibrary> NativeLibraries { get; init; } = [];

    /// <summary>Creates the document of the current version.</summary>
    public static ModuleReport Create(DumpSummary dump, IReadOnlyList<DumpModule> modules, IReadOnlyList<string> modulesWithoutImage, IReadOnlyList<ModuleExtraction> extractions, IReadOnlyList<ModuleImageInfo>? images = null, IReadOnlyList<NativeLibrary>? nativeLibraries = null) => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Dump = dump,
        Modules = modules,
        ModulesWithoutImage = modulesWithoutImage,
        Extractions = extractions,
        Images = images ?? [],
        NativeLibraries = nativeLibraries ?? [],
    };
}

/// <summary>A native library loaded in the dumped process that is not a PE file: an ELF file or a Mach-O image.</summary>
/// <param name="Name">File name, such as <c>libcoreclr.so</c>.</param>
/// <param name="Path">Path recorded in the dump, or null when it records none.</param>
/// <param name="ImageBase">Address the library is loaded at, in hexadecimal.</param>
/// <param name="SizeBytes">Size of its image in memory, in bytes; for a Mach-O image, that of its <c>__TEXT</c> segment.</param>
/// <param name="Format">Its file format.</param>
public sealed record NativeLibrary(string Name, string? Path, string ImageBase, long SizeBytes, NativeLibraryFormat Format)
{
    /// <summary>
    /// The ELF file's GNU build ID or the Mach-O image's UUID, in lowercase hexadecimal: it names the exact build, as
    /// debuggers and symbol servers look files up by it. Null when the dump lacks it.
    /// </summary>
    public string? BuildId { get; init; }

    /// <summary>
    /// The file version the library stamps into itself as <c>@(#)Version</c>, as .NET's own native files do, such as
    /// <c>11.0.26.53018</c>: read from the dump or, for .NET's own files when the dump lacks the page that holds it,
    /// from the file at <see cref="Path"/> on this machine when it is the same build. Null for a library that records
    /// none, as most do, and when neither holds it.
    /// </summary>
    public string? Version { get; init; }
}

/// <summary>The file format of a <see cref="NativeLibrary"/>.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<NativeLibraryFormat>))]
public enum NativeLibraryFormat
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>An ELF file, as on Linux.</summary>
    Elf,

    /// <summary>A Mach-O image, as on macOS.</summary>
    MachO,
}

/// <summary>A PE module loaded in the dumped process.</summary>
/// <param name="Name">File name, such as <c>System.Private.CoreLib.dll</c>.</param>
/// <param name="Path">Path recorded in the dump, or null when the module has none, as for an assembly loaded from bytes.</param>
/// <param name="ImageBase">Address the module is loaded at, in hexadecimal.</param>
/// <param name="SizeBytes">
/// Size of the module in memory, in bytes: the size the dump's module list gives it, which <c>lm</c> prints, when the
/// loader lists it; otherwise the runtime's <see cref="RuntimeModule.SizeBytes"/>.
/// </param>
/// <param name="InLoaderList">Whether the operating system's loader lists the module.</param>
/// <param name="InRuntimeList">Whether a .NET runtime lists the module, which makes it a managed assembly.</param>
public sealed record DumpModule(string Name, string? Path, string ImageBase, long SizeBytes, bool InLoaderList, bool InRuntimeList)
{
    /// <summary>What the runtime keeps of the module, as SOS <c>clrmodules -v</c> prints it; null when no runtime lists it.</summary>
    public RuntimeModule? Runtime { get; init; }

    /// <summary>
    /// How many times the runtime has loaded the module: a file that several <c>AssemblyLoadContext</c>s load is in memory
    /// once, but each of them has an assembly of its own, whose <see cref="Runtime"/> is that of the first one listed. 1 for
    /// nearly every assembly, 0 for a module that no runtime lists.
    /// </summary>
    public int TimesLoaded { get; init; }
}

/// <summary>What a .NET runtime keeps of a module it loaded, as SOS <c>clrmodules -v</c> prints it.</summary>
/// <param name="Address">Address of the runtime's module object (<c>ModuleAddress</c>), in hexadecimal.</param>
/// <param name="AssemblyAddress">Address of the runtime's assembly object (<c>AssemblyAddress</c>), in hexadecimal; null when the runtime gives none.</param>
/// <param name="Layout">
/// How the runtime laid out the image (<c>Layout</c>): <c>Flat</c> for the file's bytes as they are on disk,
/// <c>Mapped</c> or <c>Loaded</c> for sections at their addresses, or several of them separated by commas.
/// </param>
/// <param name="SizeBytes">
/// Size of the image as the runtime laid it out (<c>Size</c>), in bytes: the file's size for a flat layout, the PE
/// header's <c>SizeOfImage</c> for the others.
/// </param>
public sealed record RuntimeModule(string Address, string? AssemblyAddress, string Layout, long SizeBytes);

/// <summary>Where the bytes of an extracted module came from.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ModuleFileSource>))]
public enum ModuleFileSource
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Rebuilt from the dump's memory.</summary>
    Dump,

    /// <summary>The file on this machine at the path recorded in the dump, with the same build.</summary>
    LocalFile,

    /// <summary>The symbol cache, with the same build.</summary>
    SymbolCache,

    /// <summary>Downloaded from a symbol server, with the same build.</summary>
    SymbolServer,

    /// <summary>The folder the user gave with the program's files, with the same build.</summary>
    ProgramFolder,
}

/// <summary>The result of extracting one module.</summary>
/// <param name="Module">The module.</param>
/// <param name="OutputPath">The file written, or null when nothing could be written.</param>
/// <param name="Source">Where the bytes came from, or null when nothing was written.</param>
/// <param name="PagesMissing">Pages of the file written that are zeros, because neither the dump nor a file of the same build had them.</param>
/// <param name="Error">Why nothing was written, or null.</param>
public sealed record ModuleExtraction(DumpModule Module, string? OutputPath, ModuleFileSource? Source, int PagesMissing, string? Error)
{
    /// <summary>Whether a file was written and none of it is zeros in place of missing pages.</summary>
    public bool IsComplete => OutputPath is not null && PagesMissing == 0;

    /// <summary>
    /// Whether the module's file is signed but the file written lacks the signature, which a loaded image does not
    /// hold. Its header still points to the signature.
    /// </summary>
    public bool SignatureOmitted { get; init; }

    /// <summary>
    /// Whether the file was rebuilt from a mapped image with native code: a native DLL, a mixed-mode assembly, or code
    /// compiled ahead of time (NGen or ReadyToRun). Such a module writes parts of its image while it runs, such as its
    /// data sections and import cells, so those parts of the file hold the process's values, not the original file's.
    /// Null when the file was rebuilt from the dump but the module's CLI header is not in it or is not valid.
    /// </summary>
    public bool? DataWrittenByProcess { get; init; } = false;

    /// <summary>How the file was found, or why parts of it are missing.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
}
