// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Serialization;

namespace DumpMiner.Modules;

/// <summary>
/// What a module's PE file says about itself: its headers, CLI header, ReadyToRun header, assembly attributes, debug
/// directory, signature, imports, exports and version resource. Read from the image in the dump, or from a file of
/// the same build when the dump lacks a part of it.
/// </summary>
/// <remarks>
/// A part listed in <see cref="Missing"/> is not in the source, and its property is null or empty. A part the file
/// does not have, such as the exports of a .NET assembly, is null or empty and not listed there.
/// </remarks>
public sealed record ModuleImageInfo
{
    /// <summary>The module's <see cref="DumpModule.ImageBase"/>.</summary>
    public required string ImageBase { get; init; }

    /// <summary>Where the bytes read came from: the dump, or a file of the same build.</summary>
    public required ModuleFileSource Source { get; init; }

    /// <summary>The file read, or null when <see cref="Source"/> is the dump.</summary>
    public string? SourcePath { get; init; }

    /// <summary>Parts of the file that the source lacks.</summary>
    public required IReadOnlyList<ImagePart> Missing { get; init; }

    /// <summary>How the source was chosen, and what the values mean where a loaded image differs from the file.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>The COFF and optional headers and the section table; null when the source lacks them.</summary>
    public PeImageHeaders? Headers { get; init; }

    /// <summary>The CLI header of a .NET assembly; null for a native module.</summary>
    public ClrImageHeader? Clr { get; init; }

    /// <summary>The ReadyToRun header, of an assembly compiled ahead of time or of a composite image; null when there is none.</summary>
    public ReadyToRunImage? ReadyToRun { get; init; }

    /// <summary>The assembly's identity and its version attributes, from its metadata; null for a native module.</summary>
    public AssemblyImageIdentity? Assembly { get; init; }

    /// <summary>The debug directory's entries, in the file's order.</summary>
    public IReadOnlyList<DebugDirectoryItem> Debug { get; init; } = [];

    /// <summary>The certificate table (Authenticode) the header points to; null when the header points to none.</summary>
    public ImageSignature? Signature { get; init; }

    /// <summary>The modules the import table names; null when the file has no import table.</summary>
    public ImageImports? Imports { get; init; }

    /// <summary>The export table; null when the file has none.</summary>
    public ImageExports? Exports { get; init; }

    /// <summary>The version resource; null when the file has none.</summary>
    public VersionResource? Version { get; init; }
}

/// <summary>A part of a PE file that <see cref="ModuleImageInfo"/> reads.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ImagePart>))]
public enum ImagePart
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The DOS, COFF and optional headers and the section table.</summary>
    Headers,

    /// <summary>The CLI header.</summary>
    CliHeader,

    /// <summary>The metadata.</summary>
    Metadata,

    /// <summary>The ReadyToRun header and its sections.</summary>
    ReadyToRunHeader,

    /// <summary>The debug directory, or the data an entry points to.</summary>
    DebugDirectory,

    /// <summary>The import table.</summary>
    Imports,

    /// <summary>The export table.</summary>
    Exports,

    /// <summary>The version resource.</summary>
    VersionResource,
}

/// <summary>The COFF and optional headers and the section table, as <c>dumpbin /headers</c> prints them.</summary>
/// <param name="Format"><c>PE32</c> or <c>PE32+</c>, from the optional header's magic.</param>
/// <param name="Machine">The COFF header's machine, by its <c>IMAGE_FILE_MACHINE_</c> name, or <c>0x</c> and hexadecimal digits.</param>
/// <param name="MachineValue">The machine field, <c>0x</c> and hexadecimal digits.</param>
/// <param name="TimeStamp">The COFF header's <c>TimeDateStamp</c>, <c>0x</c> and hexadecimal digits: a hash in a deterministic build.</param>
/// <param name="Characteristics">The COFF header's flags, by their <c>IMAGE_FILE_</c> names.</param>
/// <param name="Subsystem">The subsystem, by its <c>IMAGE_SUBSYSTEM_</c> name.</param>
/// <param name="DllCharacteristics">The optional header's DLL flags, by their <c>IMAGE_DLLCHARACTERISTICS_</c> names.</param>
/// <param name="LinkerVersion">The linker's major and minor version.</param>
/// <param name="HeaderImageBase">The optional header's <c>ImageBase</c>, <c>0x</c> and hexadecimal digits.</param>
/// <param name="SizeOfImage">The optional header's <c>SizeOfImage</c>.</param>
/// <param name="CheckSum">The optional header's <c>CheckSum</c>, <c>0x</c> and hexadecimal digits.</param>
/// <param name="EntryPoint">The <c>AddressOfEntryPoint</c> RVA, <c>0x</c> and hexadecimal digits; 0x0 for none.</param>
/// <param name="Sections">The section table.</param>
public sealed record PeImageHeaders(
    string Format,
    string Machine,
    string MachineValue,
    string TimeStamp,
    IReadOnlyList<string> Characteristics,
    string Subsystem,
    IReadOnlyList<string> DllCharacteristics,
    string LinkerVersion,
    string HeaderImageBase,
    long SizeOfImage,
    string CheckSum,
    string EntryPoint,
    IReadOnlyList<ImageSection> Sections)
{
    /// <summary>
    /// The operating system that ReadyToRun code in the image is for, from the machine field, which crossgen2 XORs with
    /// a value per system; null when the field is a plain machine.
    /// </summary>
    public string? MachineTargetOS { get; init; }
}

/// <summary>A row of the section table.</summary>
/// <param name="Name">The section's name.</param>
/// <param name="VirtualAddress">Its RVA, <c>0x</c> and hexadecimal digits.</param>
/// <param name="VirtualSize">Its size in memory.</param>
/// <param name="RawSize">Its size in the file.</param>
/// <param name="Characteristics">Its flags, by their <c>IMAGE_SCN_</c> names.</param>
public sealed record ImageSection(string Name, string VirtualAddress, long VirtualSize, long RawSize, IReadOnlyList<string> Characteristics);

/// <summary>The CLI header of a .NET assembly, as <c>corflags</c> prints it.</summary>
/// <param name="HeaderVersion">The CLI header's runtime major and minor version, such as 2.5.</param>
/// <param name="Flags">The CLI header's flags, by their <c>COMIMAGE_FLAGS_</c> names.</param>
/// <param name="StrongNameSignatureSize">Size of the strong name signature the CLI header points to; 0 for none.</param>
public sealed record ClrImageHeader(string HeaderVersion, IReadOnlyList<string> Flags, int StrongNameSignatureSize)
{
    /// <summary>The metadata's version string, such as <c>v4.0.30319</c>; null when the metadata is not in the source.</summary>
    public string? MetadataVersion { get; init; }

    /// <summary>The entry point's method token, <c>0x</c> and eight hexadecimal digits; null for a library or a native entry point.</summary>
    public string? EntryPointToken { get; init; }

    /// <summary>Whether the managed native header points to code compiled by NGen (it has no ReadyToRun signature).</summary>
    public bool NGenImage { get; init; }
}

/// <summary>The ReadyToRun header, as <c>R2RDump</c> prints it.</summary>
/// <param name="MajorVersion">The format's major version.</param>
/// <param name="MinorVersion">The format's minor version.</param>
/// <param name="Flags">The header's flags, by their <c>READYTORUN_FLAG_</c> names, or <c>0x</c> and hexadecimal digits for one this version does not know.</param>
public sealed record ReadyToRunImage(int MajorVersion, int MinorVersion, IReadOnlyList<string> Flags)
{
    /// <summary>
    /// Whether the code is in a composite image: this assembly is a component of one (<see cref="OwnerComposite"/>
    /// names it), or this is the composite image (<see cref="ComponentAssemblies"/> counts its assemblies).
    /// </summary>
    public bool Composite { get; init; }

    /// <summary>The file name of the composite image that holds this component assembly's code; null otherwise.</summary>
    public string? OwnerComposite { get; init; }

    /// <summary>How many assemblies a composite image holds the code of; null for an image that is not one.</summary>
    public int? ComponentAssemblies { get; init; }

    /// <summary>The compiler that wrote the image, from its compiler identifier section; null when it has none.</summary>
    public string? Compiler { get; init; }
}

/// <summary>An assembly's identity and version attributes, from its metadata.</summary>
/// <param name="Name">The assembly's simple name.</param>
/// <param name="Version">The assembly version.</param>
public sealed record AssemblyImageIdentity(string Name, string Version)
{
    /// <summary>The culture; null for a neutral assembly.</summary>
    public string? Culture { get; init; }

    /// <summary>The public key token, 16 hexadecimal digits; null for an assembly without a public key.</summary>
    public string? PublicKeyToken { get; init; }

    /// <summary>The <c>AssemblyFileVersionAttribute</c>.</summary>
    public string? FileVersion { get; init; }

    /// <summary>The <c>AssemblyInformationalVersionAttribute</c>, the product version.</summary>
    public string? InformationalVersion { get; init; }

    /// <summary>
    /// The source control revision the .NET SDK appends to <see cref="InformationalVersion"/> after a <c>+</c>, when
    /// what follows it is a 40-digit hexadecimal commit; null otherwise.
    /// </summary>
    public string? SourceRevision { get; init; }

    /// <summary>The <c>RepositoryUrl</c> of an <c>AssemblyMetadataAttribute</c>, which Source Link adds.</summary>
    public string? RepositoryUrl { get; init; }

    /// <summary>The <c>TargetFrameworkAttribute</c>, such as <c>.NETCoreApp,Version=v10.0</c>.</summary>
    public string? TargetFramework { get; init; }

    /// <summary>The <c>AssemblyConfigurationAttribute</c>, such as <c>Release</c>.</summary>
    public string? Configuration { get; init; }

    /// <summary>The <c>AssemblyCompanyAttribute</c>.</summary>
    public string? Company { get; init; }

    /// <summary>The <c>AssemblyProductAttribute</c>.</summary>
    public string? Product { get; init; }
}

/// <summary>An entry of the debug directory, as <c>dumpbin /headers</c> lists it.</summary>
/// <param name="Type">
/// The entry's type: <c>code-view</c>, <c>reproducible</c>, <c>embedded-portable-pdb</c>, <c>pdb-checksum</c>,
/// <c>r2r-perf-map</c>, <c>coff</c>, <c>fpo</c>, <c>misc</c>, <c>vc-feature</c>, <c>pogo</c>, <c>iltcg</c>,
/// <c>ex-dll-characteristics</c>, or <c>type-</c> and its number.
/// </param>
/// <param name="TypeValue">The type's number.</param>
/// <param name="MajorVersion">The entry's major version.</param>
/// <param name="MinorVersion">The entry's minor version.</param>
/// <param name="DataSize">Size of the data the entry points to.</param>
public sealed record DebugDirectoryItem(string Type, int TypeValue, int MajorVersion, int MinorVersion, int DataSize)
{
    /// <summary>The PDB a <c>code-view</c> entry names; null for other entries or when its data is not in the source.</summary>
    public PdbReference? Pdb { get; init; }

    /// <summary>The hash algorithm of a <c>pdb-checksum</c> entry.</summary>
    public string? ChecksumAlgorithm { get; init; }

    /// <summary>The PDB's checksum of a <c>pdb-checksum</c> entry, in hexadecimal digits.</summary>
    public string? Checksum { get; init; }

    /// <summary>The perf map file that crossgen2 names in an <c>r2r-perf-map</c> entry, such as <c>System.Private.CoreLib.ni.r2rmap</c>.</summary>
    public string? PerfMapFile { get; init; }

    /// <summary>The flags of an <c>ex-dll-characteristics</c> entry, by their <c>IMAGE_DLLCHARACTERISTICS_EX_</c> names.</summary>
    public IReadOnlyList<string>? ExDllCharacteristics { get; init; }
}

/// <summary>The PDB a CodeView entry names: the key a symbol server finds it by.</summary>
/// <param name="Path">The PDB's path when the module was built.</param>
/// <param name="Signature">The PDB's GUID signature.</param>
/// <param name="Age">The PDB's age.</param>
/// <param name="Portable">Whether the PDB is a portable PDB, which the entry's minor version 0x504D ("PM") says.</param>
public sealed record PdbReference(string Path, string Signature, int Age, bool Portable);

/// <summary>The certificate table the optional header points to, which holds Authenticode signatures.</summary>
/// <param name="TableSize">The table's size, as the header gives it.</param>
/// <param name="Held">
/// Whether the source holds the table. The loader does not map it, so a loaded image never does; a flat image does
/// when its mapping covers the whole file.
/// </param>
public sealed record ImageSignature(int TableSize, bool Held)
{
    /// <summary>
    /// The first certificate's type, by its <c>WIN_CERT_TYPE_</c> name, such as <c>PKCS_SIGNED_DATA</c>; null when the
    /// table is not held. DumpMiner does not check the signature.
    /// </summary>
    public string? CertificateType { get; init; }
}

/// <summary>The import table: the modules the image imports from, and how many functions from each.</summary>
/// <param name="Modules">The imported modules, in the table's order.</param>
/// <param name="Functions">Functions imported from all of them.</param>
public sealed record ImageImports(IReadOnlyList<ImportedModule> Modules, int Functions);

/// <summary>A module the import table names.</summary>
/// <param name="Name">The module's file name.</param>
/// <param name="Functions">Functions imported from it.</param>
public sealed record ImportedModule(string Name, int Functions);

/// <summary>The export table.</summary>
/// <param name="Name">The DLL name the table gives; null when it gives none.</param>
/// <param name="Functions">The table's <c>NumberOfFunctions</c>.</param>
/// <param name="Names">The table's <c>NumberOfNames</c>: functions exported by name.</param>
public sealed record ImageExports(string? Name, int Functions, int Names);

/// <summary>The version resource (<c>VS_VERSIONINFO</c>): what Windows shows on a file's Details tab.</summary>
/// <param name="FileVersion">The fixed file version, four numbers.</param>
/// <param name="ProductVersion">The fixed product version, four numbers.</param>
/// <param name="FileFlags">The fixed file flags that the flag mask allows, by their <c>VS_FF_</c> names.</param>
/// <param name="Strings">The first string table's strings, such as <c>FileVersion</c> and <c>CompanyName</c>, in the file's order.</param>
public sealed record VersionResource(string FileVersion, string ProductVersion, IReadOnlyList<string> FileFlags, IReadOnlyList<VersionString> Strings)
{
    /// <summary>The string table's language and code page, eight hexadecimal digits such as <c>040904b0</c>; null when it has none.</summary>
    public string? Language { get; init; }
}

/// <summary>A string of a version resource.</summary>
/// <param name="Key">The string's name, such as <c>CompanyName</c>.</param>
/// <param name="Value">Its value.</param>
public sealed record VersionString(string Key, string Value);
