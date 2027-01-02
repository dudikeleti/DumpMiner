// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Modules;

/// <summary>
/// Reads what a PE image says about itself (<see cref="ModuleImageInfo"/>) from memory in either layout, or from a file.
/// Each part is read on its own, so a dump that lacks the page of one part still gives the others, and only the bytes
/// a part needs are read.
/// </summary>
internal static class ModuleImageReader
{
    private const int PageSize = 0x1000;
    private const int MaxPartSize = 64 << 20;
    private const int MaxNameLength = 1024;
    private const int MaxImportedModules = 4096;
    private const int MaxImportsPerModule = 1 << 16;
    private const int MaxExportNamesSearched = 1 << 16;
    private const int MaxDebugEntries = 64;
    private const int MaxVersionResourceSize = 1 << 16;
    private const ushort PortableCodeViewMinorVersion = 0x504D; // "PM"
    private const uint CodeViewSignature = 0x53445352; // "RSDS"
    private const uint FixedFileInfoSignature = 0xFEEF04BD;
    private const int ResourceTypeVersion = 16;
    private const int PerfMapEntryType = 21;
    private const uint PerfMapSignature = 0x4D523252; // "R2RM"
    private const string CompositeHeaderExport = "RTR_HEADER";

    /// <summary>Reads the image loaded at <paramref name="imageBase"/>.</summary>
    /// <param name="read">Reads process memory.</param>
    /// <param name="imageBase">Address of the image's DOS header.</param>
    /// <param name="layout">The layout when the runtime knows it; otherwise it is detected.</param>
    /// <param name="notes">Notes on how the source was chosen, put first.</param>
    /// <param name="build">The PE header's TimeDateStamp and SizeOfImage, which identify the build; null when the dump lacks the headers.</param>
    public static ModuleImageInfo FromMemory(ReadMemory read, ulong imageBase, ImageLayout? layout, IEnumerable<string> notes, out (int TimeStamp, int SizeOfImage)? build) =>
        Read(read, imageBase, layout, ModuleFileSource.Dump, sourcePath: null, notes, out build);

    /// <summary>Reads the PE file at <paramref name="path"/>, found by <paramref name="source"/>, for the module at <paramref name="imageBase"/>.</summary>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be read.</exception>
    public static ModuleImageInfo FromFile(string path, ModuleFileSource source, string imageBase, IEnumerable<string> notes)
    {
        using var handle = File.OpenHandle(path);
        long length = RandomAccess.GetLength(handle);
        long mapped = (length + PeImageRebuilder.PageSize - 1) / PeImageRebuilder.PageSize * PeImageRebuilder.PageSize;
        return Read(ReadFile, 0, ImageLayout.Flat, source, path, notes, out _) with { ImageBase = imageBase };

        // As a mapped file reads: zeros from its end to the end of its last page. A small assembly is less than a page.
        int ReadFile(ulong offset, Span<byte> buffer)
        {
            if (offset >= (ulong)mapped)
            {
                return 0;
            }

            int held = offset >= (ulong)length ? 0 : RandomAccess.Read(handle, buffer[..(int)Math.Min(buffer.Length, length - (long)offset)], (long)offset);
            int end = (int)Math.Min(buffer.Length, mapped - (long)offset);
            buffer[held..end].Clear();
            return end;
        }
    }

    private static ModuleImageInfo Read(ReadMemory read, ulong imageBase, ImageLayout? layout, ModuleFileSource source, string? sourcePath, IEnumerable<string> notes, out (int TimeStamp, int SizeOfImage)? build)
    {
        build = null;
        var allNotes = new List<string>(notes);
        PEHeaders headers;
        ImageLayout used;
        try
        {
            (headers, used) = PeImageRebuilder.ReadHeaders(read, imageBase, layout);
        }
        catch (InvalidDataException ex)
        {
            allNotes.Add($"The PE headers could not be read: {ex.Message}");
            return new ModuleImageInfo { ImageBase = Hex.Address(imageBase), Source = source, SourcePath = sourcePath, Missing = [ImagePart.Headers], Notes = allNotes };
        }

        var view = new ImageView(read, imageBase, used, headers);
        PEHeader pe = headers.PEHeader!;
        build = (headers.CoffHeader.TimeDateStamp, pe.SizeOfImage);
        PeImageHeaders peHeaders = HeadersOf(headers);
        ClrHeader? cli = view.Part(ImagePart.CliHeader, () => ReadCliHeader(view, imageBase, headers));
        MetadataSummary? metadata = cli is { Metadata.Size: > 0 } ? view.Part(ImagePart.Metadata, () => ReadMetadata(view, cli.Metadata)) : null;
        int? compositeHeader = null;
        ImageExports? exports = pe.ExportTableDirectory.Size > 0 ? view.Part(ImagePart.Exports, () => ReadExports(view, pe.ExportTableDirectory, out compositeHeader)) : null;
        ReadyToRunImage? readyToRun = ReadReadyToRun(view, cli, compositeHeader);
        IReadOnlyList<DebugDirectoryItem> debug = pe.DebugTableDirectory.Size > 0 ? view.Part(ImagePart.DebugDirectory, () => ReadDebugDirectory(view, pe.DebugTableDirectory)) ?? [] : [];
        if (debug.Any(d => d.Pdb is null && d.TypeValue == (int)DebugDirectoryEntryType.CodeView) && !view.Missing.Contains(ImagePart.DebugDirectory))
        {
            // The loader maps only data inside a section; a CodeView record outside one is in the file alone.
            allNotes.Add("A CodeView entry's data is outside every section, so the loaded image does not hold the PDB it names.");
        }

        if (used == ImageLayout.Loaded && source == ModuleFileSource.Dump && pe.ImageBase == imageBase && imageBase != 0)
        {
            allNotes.Add("The header's ImageBase is the address the image is loaded at. Windows writes that address into the header of an image it relocates, so it may not be the address the file prefers.");
        }

        // 64-bit .NET Framework loads a 32-bit IL-only assembly by rewriting its optional header to PE32+; the machine and
        // the import tables stay 32-bit.
        bool converted = pe.Magic == PEMagic.PE32Plus && headers.CoffHeader.Machine == Machine.I386;
        if (converted && source == ModuleFileSource.Dump)
        {
            allNotes.Add("The headers are PE32+ for an I386 machine: 64-bit .NET Framework rewrote the PE32 headers of this IL-only assembly when it loaded it. The file on disk is PE32.");
        }

        return new ModuleImageInfo
        {
            ImageBase = Hex.Address(imageBase),
            Source = source,
            SourcePath = sourcePath,
            Missing = view.Missing,
            Notes = allNotes,
            Headers = peHeaders,
            Clr = cli is null ? null : new ClrImageHeader(
                string.Create(CultureInfo.InvariantCulture, $"{cli.MajorVersion}.{cli.MinorVersion}"),
                Names(cli.Flags, ClrFlagNames),
                cli.StrongNameSignature.Size)
            {
                MetadataVersion = metadata?.Version,
                EntryPointToken = (cli.Flags & 0x10) == 0 && cli.EntryPoint != 0 ? Hex.Token(cli.EntryPoint) : null,
                NGenImage = cli.ManagedNativeHeader.Size > 0 && readyToRun is null && !view.Missing.Contains(ImagePart.ReadyToRunHeader),
            },
            ReadyToRun = readyToRun,
            Assembly = metadata?.Assembly,
            Debug = debug,
            Signature = pe.CertificateTableDirectory.Size > 0 ? ReadSignature(read, imageBase, used, pe.CertificateTableDirectory, headers) : null,
            Imports = pe.ImportTableDirectory.Size > 0 ? view.Part(ImagePart.Imports, () => ReadImports(view, pe.ImportTableDirectory, pe.Magic == PEMagic.PE32Plus && !converted)) : null,
            Exports = exports,
            Version = pe.ResourceTableDirectory.Size > 0 ? view.Part(ImagePart.VersionResource, () => ReadVersion(view, pe.ResourceTableDirectory)) : null,
        };
    }

    private static PeImageHeaders HeadersOf(PEHeaders headers)
    {
        CoffHeader coff = headers.CoffHeader;
        PEHeader pe = headers.PEHeader!;
        ushort machine = (ushort)coff.Machine;
        (string name, string? os) = MachineOf(machine);
        return new PeImageHeaders(
            pe.Magic == PEMagic.PE32Plus ? "PE32+" : "PE32",
            name,
            Hex16(machine),
            Hex32((uint)coff.TimeDateStamp),
            Names((uint)coff.Characteristics, CharacteristicNames),
            SubsystemNames.GetValueOrDefault((int)pe.Subsystem, Hex16((ushort)pe.Subsystem)),
            Names((uint)pe.DllCharacteristics, DllCharacteristicNames),
            string.Create(CultureInfo.InvariantCulture, $"{pe.MajorLinkerVersion}.{pe.MinorLinkerVersion:00}"),
            Hex.Address(pe.ImageBase),
            pe.SizeOfImage,
            Hex32(pe.CheckSum),
            Hex32((uint)pe.AddressOfEntryPoint),
            [.. headers.SectionHeaders.Select(s => new ImageSection(s.Name, Hex32((uint)s.VirtualAddress), s.VirtualSize, s.SizeOfRawData, Names((uint)s.SectionCharacteristics, SectionNames)))])
        {
            MachineTargetOS = os,
        };
    }

    /// <summary>
    /// The machine's name and, for ReadyToRun code, the operating system: crossgen2 XORs the machine with a value per
    /// system (IMAGE_FILE_MACHINE_NATIVE_OS_OVERRIDE in the runtime's pedecoder.h).
    /// </summary>
    internal static (string Name, string? OS) MachineOf(ushort machine)
    {
        if (MachineNames.TryGetValue(machine, out string? name))
        {
            return (name, null);
        }

        foreach ((ushort overrideValue, string os) in OSOverrides)
        {
            if (MachineNames.TryGetValue((ushort)(machine ^ overrideValue), out string? native) && machine != 0)
            {
                return (native, os);
            }
        }

        return (Hex16(machine), null);
    }

    /// <summary>A PE header's machine in words, such as <c>AMD64 Linux</c>.</summary>
    internal static string Describe(ushort machine) => MachineOf(machine) is (var name, { } os) ? $"{name} {os}" : MachineOf(machine).Name;

    private static ClrHeader? ReadCliHeader(ImageView view, ulong imageBase, PEHeaders headers)
    {
        // The directory entry as the dump holds it: when the dump lacks the CLI header's page, the headers were parsed without it.
        int entry = headers.PEHeaderStartOffset + (headers.PEHeader!.Magic == PEMagic.PE32Plus ? 112 : 96) + (14 * 8);
        Span<byte> directory = stackalloc byte[8];
        if (view.ReadRaw(imageBase + (uint)entry, directory) < directory.Length)
        {
            return null;
        }

        int rva = BinaryPrimitives.ReadInt32LittleEndian(directory);
        int size = BinaryPrimitives.ReadInt32LittleEndian(directory[4..]);
        if (rva == 0 || size < 72 || view.Read(rva, 72) is not { } cor)
        {
            return null;
        }

        return new ClrHeader(
            BinaryPrimitives.ReadUInt16LittleEndian(cor.AsSpan(4)),
            BinaryPrimitives.ReadUInt16LittleEndian(cor.AsSpan(6)),
            Directory(cor, 8),
            BinaryPrimitives.ReadUInt32LittleEndian(cor.AsSpan(16)),
            BinaryPrimitives.ReadInt32LittleEndian(cor.AsSpan(20)),
            Directory(cor, 32),
            Directory(cor, 64));

        static DirectoryEntry Directory(byte[] data, int at) =>
            new(BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at)), BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at + 4)));
    }

    private static MetadataSummary? ReadMetadata(ImageView view, DirectoryEntry directory)
    {
        if (view.Read(directory.RelativeVirtualAddress, directory.Size) is not { } bytes
            || bytes.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != PeImageRebuilder.MetadataSignature)
        {
            return null;
        }

        try
        {
            using var provider = MetadataReaderProvider.FromMetadataImage(ImmutableCollectionsMarshal.AsImmutableArray(bytes));
            MetadataReader reader = provider.GetMetadataReader();
            return new MetadataSummary(reader.MetadataVersion, reader.IsAssembly ? AssemblyOf(reader) : null);
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    private static AssemblyImageIdentity AssemblyOf(MetadataReader reader)
    {
        AssemblyDefinition assembly = reader.GetAssemblyDefinition();
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        string? repositoryUrl = null;
        foreach (CustomAttributeHandle handle in assembly.GetCustomAttributes())
        {
            CustomAttribute attribute = reader.GetCustomAttribute(handle);
            if (AttributeName(reader, attribute) is not { } name)
            {
                continue;
            }

            BlobReader value = reader.GetBlobReader(attribute.Value);
            if (value.Length < 2 || value.ReadUInt16() != 1)
            {
                continue;
            }

            try
            {
                if (name == "System.Reflection.AssemblyMetadataAttribute")
                {
                    if (value.ReadSerializedString() == "RepositoryUrl")
                    {
                        repositoryUrl ??= value.ReadSerializedString();
                    }
                }
                else if (value.ReadSerializedString() is { } text)
                {
                    attributes.TryAdd(name, text);
                }
            }
            catch (BadImageFormatException)
            {
            }
        }

        string? informational = attributes.GetValueOrDefault("System.Reflection.AssemblyInformationalVersionAttribute");
        byte[] publicKey = reader.GetBlobBytes(assembly.PublicKey);
        return new AssemblyImageIdentity(reader.GetString(assembly.Name), assembly.Version.ToString())
        {
            Culture = assembly.Culture.IsNil || reader.GetString(assembly.Culture) is not { Length: > 0 } culture ? null : culture,
            PublicKeyToken = publicKey.Length == 0 ? null : TokenOf(publicKey),
            FileVersion = attributes.GetValueOrDefault("System.Reflection.AssemblyFileVersionAttribute"),
            InformationalVersion = informational,
            SourceRevision = informational is not null && informational.LastIndexOf('+') is >= 0 and var plus && informational[(plus + 1)..] is { Length: 40 } revision && revision.All(char.IsAsciiHexDigit) ? revision : null,
            RepositoryUrl = repositoryUrl,
            TargetFramework = attributes.GetValueOrDefault("System.Runtime.Versioning.TargetFrameworkAttribute"),
            Configuration = attributes.GetValueOrDefault("System.Reflection.AssemblyConfigurationAttribute"),
            Company = attributes.GetValueOrDefault("System.Reflection.AssemblyCompanyAttribute"),
            Product = attributes.GetValueOrDefault("System.Reflection.AssemblyProductAttribute"),
        };

        // The token is the last 8 bytes of the key's SHA-1 hash, in reverse order (ECMA-335 II.6.3).
        static string TokenOf(byte[] key)
        {
#pragma warning disable CA5350 // ECMA-335 defines the token by SHA-1: it names a key, it protects nothing.
            byte[] token = SHA1.HashData(key)[^8..];
#pragma warning restore CA5350
            Array.Reverse(token);
            return Convert.ToHexStringLower(token);
        }
    }

    /// <summary>The full name of the attribute's type, whether its constructor is defined in this module or referenced.</summary>
    private static string? AttributeName(MetadataReader reader, CustomAttribute attribute)
    {
        EntityHandle type = attribute.Constructor.Kind switch
        {
            HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent,
            HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType(),
            _ => default,
        };
        return type.Kind switch
        {
            HandleKind.TypeReference => reader.GetTypeReference((TypeReferenceHandle)type) is var r ? $"{reader.GetString(r.Namespace)}.{reader.GetString(r.Name)}" : null,
            HandleKind.TypeDefinition => reader.GetTypeDefinition((TypeDefinitionHandle)type) is var d ? $"{reader.GetString(d.Namespace)}.{reader.GetString(d.Name)}" : null,
            _ => null,
        };
    }

    /// <summary>
    /// The ReadyToRun header that an assembly's CLI header points to, or that a composite image exports as
    /// RTR_HEADER; null when there is none, or when the dump lacks it.
    /// </summary>
    private static ReadyToRunImage? ReadReadyToRun(ImageView view, ClrHeader? cli, int? compositeHeader) =>
        cli is { ManagedNativeHeader.Size: > 0 } ? view.Part(ImagePart.ReadyToRunHeader, () => ReadReadyToRunHeader(view, cli.ManagedNativeHeader.RelativeVirtualAddress))
        : cli is null && !view.Missing.Contains(ImagePart.CliHeader) && compositeHeader is { } rva ? view.Part(ImagePart.ReadyToRunHeader, () => ReadReadyToRunHeader(view, rva))
        : null;

    private static ReadyToRunImage? ReadReadyToRunHeader(ImageView view, int rva)
    {
        if (view.Read(rva, 16) is not { } header || BinaryPrimitives.ReadUInt32LittleEndian(header) != PeImageRebuilder.ReadyToRunSignature)
        {
            return null;
        }

        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
        int sections = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12));
        string? compiler = null, owner = null;
        int? components = null;
        if (sections is > 0 and <= 256 && view.Read(rva + 16, sections * 12) is { } table)
        {
            for (int i = 0; i < sections; i++)
            {
                int type = BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(i * 12));
                int sectionRva = BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan((i * 12) + 4));
                int size = BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan((i * 12) + 8));
                switch (type)
                {
                    case 100: // CompilerIdentifier
                        compiler = Utf8Text(view.Read(sectionRva, Math.Min(size, MaxNameLength)));
                        break;
                    case 115: // ComponentAssemblies: a CLI header and a ReadyToRun core header directory per assembly
                        components = size / 16;
                        break;
                    case 116: // OwnerCompositeExecutable
                        owner = Utf8Text(view.Read(sectionRva, Math.Min(size, MaxNameLength)));
                        break;
                }
            }
        }

        return new ReadyToRunImage(BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(4)), BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6)), Names(flags, ReadyToRunFlagNames))
        {
            Composite = (flags & PeImageRebuilder.ReadyToRunComponentFlag) != 0 || components is not null,
            OwnerComposite = owner,
            ComponentAssemblies = components,
            Compiler = compiler,
        };
    }

    private static List<DebugDirectoryItem> ReadDebugDirectory(ImageView view, DirectoryEntry directory)
    {
        int count = Math.Min(directory.Size / 28, MaxDebugEntries);
        if (view.Read(directory.RelativeVirtualAddress, count * 28) is not { } table)
        {
            return [];
        }

        var items = new List<DebugDirectoryItem>(count);
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> entry = table.AsSpan(i * 28, 28);
            ushort major = BinaryPrimitives.ReadUInt16LittleEndian(entry[8..]);
            ushort minor = BinaryPrimitives.ReadUInt16LittleEndian(entry[10..]);
            int type = BinaryPrimitives.ReadInt32LittleEndian(entry[12..]);
            int size = BinaryPrimitives.ReadInt32LittleEndian(entry[16..]);
            int rva = BinaryPrimitives.ReadInt32LittleEndian(entry[20..]);
            int fileOffset = BinaryPrimitives.ReadInt32LittleEndian(entry[24..]);
            var item = new DebugDirectoryItem(DebugTypeNames.GetValueOrDefault(type, string.Create(CultureInfo.InvariantCulture, $"type-{type}")), type, major, minor, size);
            byte[]? data = size is > 0 and <= MaxNameLength + 24 ? view.ReadDebugData(rva, fileOffset, size) : null;
            items.Add(type switch
            {
                (int)DebugDirectoryEntryType.CodeView when data is { Length: >= 24 } && BinaryPrimitives.ReadUInt32LittleEndian(data) == CodeViewSignature => item with
                {
                    Pdb = new PdbReference(
                        Utf8Text(data[24..]) ?? "",
                        new Guid(data.AsSpan(4, 16)).ToString("D", CultureInfo.InvariantCulture),
                        BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(20)),
                        Portable: minor == PortableCodeViewMinorVersion),
                },
                (int)DebugDirectoryEntryType.PdbChecksum when data is not null && Array.IndexOf(data, (byte)0) is > 0 and var end => item with
                {
                    ChecksumAlgorithm = Encoding.UTF8.GetString(data, 0, end),
                    Checksum = Convert.ToHexStringLower(data, end + 1, data.Length - end - 1),
                },
                20 when data is { Length: >= 4 } => item with { ExDllCharacteristics = Names(BinaryPrimitives.ReadUInt32LittleEndian(data), ExDllCharacteristicNames) },
                // crossgen2's PerfMapDebugDirectoryEntryNode: "R2RM", a 16-byte signature, the format version, the file name.
                PerfMapEntryType when data is { Length: > 24 } && BinaryPrimitives.ReadUInt32LittleEndian(data) == PerfMapSignature => item with { PerfMapFile = Utf8Text(data[24..]) },
                _ => item,
            });
        }

        return items;
    }

    /// <summary>
    /// The certificate table, which the optional header locates by file offset: the loader maps none of it, so only a
    /// flat image whose mapping covers the whole file, or the file itself, holds it.
    /// </summary>
    private static ImageSignature ReadSignature(ReadMemory read, ulong imageBase, ImageLayout layout, DirectoryEntry directory, PEHeaders headers)
    {
        if (layout == ImageLayout.Loaded)
        {
            return new ImageSignature(directory.Size, Held: false);
        }

        Span<byte> header = stackalloc byte[8];
        bool held = directory.RelativeVirtualAddress >= headers.PEHeader!.SizeOfHeaders
            && read(imageBase + (uint)directory.RelativeVirtualAddress, header) == header.Length
            && BinaryPrimitives.ReadInt32LittleEndian(header) is > 8 and var length && length <= directory.Size;
        return new ImageSignature(directory.Size, held)
        {
            CertificateType = held ? CertificateTypeNames.GetValueOrDefault(BinaryPrimitives.ReadUInt16LittleEndian(header[6..]), Hex16(BinaryPrimitives.ReadUInt16LittleEndian(header[6..]))) : null,
        };
    }

    private static ImageImports? ReadImports(ImageView view, DirectoryEntry directory, bool is64)
    {
        int thunkSize = is64 ? 8 : 4;
        var modules = new List<ImportedModule>();
        int total = 0;
        for (int i = 0; i < MaxImportedModules; i++)
        {
            if (view.Read(directory.RelativeVirtualAddress + (i * 20), 20) is not { } descriptor)
            {
                return null;
            }

            int lookup = BinaryPrimitives.ReadInt32LittleEndian(descriptor);
            int name = BinaryPrimitives.ReadInt32LittleEndian(descriptor.AsSpan(12));
            int addresses = BinaryPrimitives.ReadInt32LittleEndian(descriptor.AsSpan(16));
            if (name == 0)
            {
                break;
            }

            // The lookup table names the functions; a loaded image's address table holds their addresses instead, one for each.
            int functions = CountThunks(view, lookup != 0 ? lookup : addresses, thunkSize);
            modules.Add(new ImportedModule(view.ReadAsciiZ(name) ?? "", functions));
            total += functions;
        }

        return new ImageImports(modules, total);
    }

    private static int CountThunks(ImageView view, int rva, int thunkSize)
    {
        // A page at a time: the table ends with a zero thunk, and a page past it may be one the dump lacks.
        for (int counted = 0; counted < MaxImportsPerModule;)
        {
            // A thunk lies across the end of a page where the table is not aligned to its thunks.
            int at = rva + (counted * thunkSize);
            byte[]? thunks = view.ReadToPageEnd(at, PageSize);
            if (thunks is null || (thunks.Length < thunkSize && (thunks = view.Read(at, thunkSize)) is null))
            {
                return counted;
            }

            for (int i = 0; i + thunkSize <= thunks.Length; i += thunkSize, counted++)
            {
                if ((thunkSize == 8 ? BinaryPrimitives.ReadUInt64LittleEndian(thunks.AsSpan(i)) : BinaryPrimitives.ReadUInt32LittleEndian(thunks.AsSpan(i))) == 0)
                {
                    return counted;
                }
            }
        }

        return MaxImportsPerModule;
    }

    private static ImageExports? ReadExports(ImageView view, DirectoryEntry directory, out int? readyToRunHeader)
    {
        readyToRunHeader = null;
        if (view.Read(directory.RelativeVirtualAddress, 40) is not { } table)
        {
            return null;
        }

        int name = BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(12));
        int functions = BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(20));
        int names = BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(24));
        int functionTable = BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(28));
        int nameTable = BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(32));
        int ordinalTable = BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(36));
        if (names is > 0 and <= MaxExportNamesSearched && view.Read(nameTable, names * 4) is { } nameRvas)
        {
            for (int i = 0; i < names; i++)
            {
                if (view.ReadAsciiZ(BinaryPrimitives.ReadInt32LittleEndian(nameRvas.AsSpan(i * 4)), CompositeHeaderExport.Length + 1) == CompositeHeaderExport
                    && view.Read(ordinalTable + (i * 2), 2) is { } ordinal
                    && view.Read(functionTable + (BinaryPrimitives.ReadUInt16LittleEndian(ordinal) * 4), 4) is { } function)
                {
                    readyToRunHeader = BinaryPrimitives.ReadInt32LittleEndian(function);
                    break;
                }
            }
        }

        return new ImageExports(name == 0 ? null : view.ReadAsciiZ(name), functions, names);
    }

    /// <summary>The version resource: type RT_VERSION, its first name and language, as Windows reads it.</summary>
    private static VersionResource? ReadVersion(ImageView view, DirectoryEntry directory)
    {
        int root = directory.RelativeVirtualAddress;
        int? names = Child(root, ResourceTypeVersion);
        int? languages = names is { } n ? Child(n, id: null) : null;
        int? leaf = languages is { } l ? Child(l, id: null, leaf: true) : null;
        if (leaf is not { } dataEntry || view.Read(dataEntry, 16) is not { } entry)
        {
            return null;
        }

        int dataRva = BinaryPrimitives.ReadInt32LittleEndian(entry);
        int size = BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(4));
        return size is > 0 and <= MaxVersionResourceSize && view.Read(dataRva, size) is { } data ? ParseVersionInfo(data) : null;

        // The RVA of the entry with that id (or the first entry), a subdirectory unless it is a leaf; offsets in the
        // resource directory are from its start, and the high bit tells a subdirectory.
        int? Child(int table, int? id, bool leaf = false)
        {
            if (view.Read(table, 16) is not { } header)
            {
                return null;
            }

            int count = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(12)) + BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(14));
            if (count is 0 or > 4096 || view.Read(table + 16, count * 8) is not { } entries)
            {
                return null;
            }

            for (int i = 0; i < count; i++)
            {
                uint key = BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(i * 8));
                uint offset = BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan((i * 8) + 4));
                bool isDirectory = (offset & 0x8000_0000) != 0;
                if ((id is null || ((key & 0x8000_0000) == 0 && key == id)) && isDirectory != leaf)
                {
                    return root + (int)(offset & 0x7FFF_FFFF);
                }
            }

            return null;
        }
    }

    /// <summary>Parses VS_VERSIONINFO: the fixed file info, then the first string table of StringFileInfo.</summary>
    internal static VersionResource? ParseVersionInfo(ReadOnlySpan<byte> data)
    {
        if (Block(data, 0) is not { } info || info.Key != "VS_VERSION_INFO" || info.ValueLength < 52 || info.Value + 52 > info.End
            || BinaryPrimitives.ReadUInt32LittleEndian(data[info.Value..]) != FixedFileInfoSignature)
        {
            return null;
        }

        ReadOnlySpan<byte> fixedInfo = data.Slice(info.Value, 52);
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(fixedInfo[28..]) & BinaryPrimitives.ReadUInt32LittleEndian(fixedInfo[24..]);
        var strings = new List<VersionString>();
        string? language = null;
        for (int child = Align(info.Value + info.ValueLength); Block(data, child) is { } block && child < info.End; child = Align(block.End))
        {
            if (block.Key != "StringFileInfo" || Block(data, Align(block.Value)) is not { } table)
            {
                continue;
            }

            language = table.Key;
            for (int at = Align(table.Value); at < table.End && Block(data, at) is { } text; at = Align(text.End))
            {
                strings.Add(new VersionString(text.Key, Utf16Text(data[text.Value..text.End])));
            }

            break;
        }

        return new VersionResource(FourPart(fixedInfo[8..]), FourPart(fixedInfo[16..]), Names(flags, FileFlagNames), strings) { Language = language };

        static string FourPart(ReadOnlySpan<byte> versions)
        {
            uint high = BinaryPrimitives.ReadUInt32LittleEndian(versions);
            uint low = BinaryPrimitives.ReadUInt32LittleEndian(versions[4..]);
            return string.Create(CultureInfo.InvariantCulture, $"{high >> 16}.{high & 0xFFFF}.{low >> 16}.{low & 0xFFFF}");
        }

        static int Align(int offset) => (offset + 3) & ~3;
    }

    /// <summary>
    /// A version resource block at <paramref name="at"/>: wLength, wValueLength, wType, a NUL-terminated UTF-16 key,
    /// then its value 32-bit aligned; null when it does not fit.
    /// </summary>
    private static VersionBlock? Block(ReadOnlySpan<byte> data, int at)
    {
        if (at < 0 || at + 6 > data.Length)
        {
            return null;
        }

        int length = BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
        int valueLength = BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 2)..]);
        int end = at + length;
        if (length < 6 || end > data.Length)
        {
            return null;
        }

        int keyEnd = at + 6;
        while (keyEnd + 2 <= end && BinaryPrimitives.ReadUInt16LittleEndian(data[keyEnd..]) != 0)
        {
            keyEnd += 2;
        }

        string key = Encoding.Unicode.GetString(data[(at + 6)..keyEnd]);
        int value = Math.Min((keyEnd + 2 + 3) & ~3, end);
        return new VersionBlock(key, value, valueLength, end);
    }

    private static string Utf16Text(ReadOnlySpan<byte> value)
    {
        string text = Encoding.Unicode.GetString(value[..(value.Length & ~1)]);
        int nul = text.IndexOf('\0', StringComparison.Ordinal);
        return nul < 0 ? text : text[..nul];
    }

    private static string? Utf8Text(byte[]? data)
    {
        if (data is null)
        {
            return null;
        }

        int nul = Array.IndexOf(data, (byte)0);
        return Encoding.UTF8.GetString(data, 0, nul < 0 ? data.Length : nul);
    }

    private static string[] Names(uint value, IReadOnlyList<(uint Bit, string Name)> names)
    {
        var result = new List<string>();
        uint named = 0;
        foreach ((uint bit, string name) in names)
        {
            if ((value & bit) != 0)
            {
                if (name.Length > 0)
                {
                    result.Add(name);
                }

                named |= bit;
            }
        }

        if ((value & ~named) != 0)
        {
            result.Add(Hex32(value & ~named));
        }

        return [.. result];
    }

    private static string Hex16(ushort value) => string.Create(CultureInfo.InvariantCulture, $"0x{value:x4}");

    internal static string Hex32(uint value) => string.Create(CultureInfo.InvariantCulture, $"0x{value:x8}");

    private static readonly Dictionary<ushort, string> MachineNames = new()
    {
        [0x014C] = "I386",
        [0x8664] = "AMD64",
        [0xAA64] = "ARM64",
        [0x01C4] = "ARMNT",
        [0x01C0] = "ARM",
        [0x01C2] = "THUMB",
        [0x0200] = "IA64",
        [0x6264] = "LOONGARCH64",
        [0x5064] = "RISCV64",
        [0x0000] = "UNKNOWN",
    };

    private static readonly (ushort Value, string OS)[] OSOverrides =
    [
        (0x7B79, "Linux"),
        (0x4644, "macOS"),
        (0xADC4, "FreeBSD"),
        (0xADC5, "OpenBSD"),
        (0x1993, "NetBSD"),
        (0x1992, "SunOS"),
    ];

    private static readonly (uint, string)[] CharacteristicNames =
    [
        (0x0001, "RELOCS_STRIPPED"), (0x0002, "EXECUTABLE_IMAGE"), (0x0004, "LINE_NUMS_STRIPPED"), (0x0008, "LOCAL_SYMS_STRIPPED"),
        (0x0010, "AGGRESSIVE_WS_TRIM"), (0x0020, "LARGE_ADDRESS_AWARE"), (0x0080, "BYTES_REVERSED_LO"), (0x0100, "32BIT_MACHINE"),
        (0x0200, "DEBUG_STRIPPED"), (0x0400, "REMOVABLE_RUN_FROM_SWAP"), (0x0800, "NET_RUN_FROM_SWAP"), (0x1000, "SYSTEM"),
        (0x2000, "DLL"), (0x4000, "UP_SYSTEM_ONLY"), (0x8000, "BYTES_REVERSED_HI"),
    ];

    private static readonly (uint, string)[] DllCharacteristicNames =
    [
        (0x0020, "HIGH_ENTROPY_VA"), (0x0040, "DYNAMIC_BASE"), (0x0080, "FORCE_INTEGRITY"), (0x0100, "NX_COMPAT"),
        (0x0200, "NO_ISOLATION"), (0x0400, "NO_SEH"), (0x0800, "NO_BIND"), (0x1000, "APPCONTAINER"),
        (0x2000, "WDM_DRIVER"), (0x4000, "GUARD_CF"), (0x8000, "TERMINAL_SERVER_AWARE"),
    ];

    private static readonly (uint, string)[] ExDllCharacteristicNames =
    [
        (0x0001, "CET_COMPAT"),
    ];

    private static readonly Dictionary<int, string> SubsystemNames = new()
    {
        [0] = "UNKNOWN",
        [1] = "NATIVE",
        [2] = "WINDOWS_GUI",
        [3] = "WINDOWS_CUI",
        [5] = "OS2_CUI",
        [7] = "POSIX_CUI",
        [8] = "NATIVE_WINDOWS",
        [9] = "WINDOWS_CE_GUI",
        [10] = "EFI_APPLICATION",
        [11] = "EFI_BOOT_SERVICE_DRIVER",
        [12] = "EFI_RUNTIME_DRIVER",
        [13] = "EFI_ROM",
        [14] = "XBOX",
        [16] = "WINDOWS_BOOT_APPLICATION",
    };

    private static readonly (uint, string)[] SectionNames =
    [
        (0x0000_0020, "CNT_CODE"), (0x0000_0040, "CNT_INITIALIZED_DATA"), (0x0000_0080, "CNT_UNINITIALIZED_DATA"),
        (0x0200_0000, "MEM_DISCARDABLE"), (0x0400_0000, "MEM_NOT_CACHED"), (0x0800_0000, "MEM_NOT_PAGED"),
        (0x1000_0000, "MEM_SHARED"), (0x2000_0000, "MEM_EXECUTE"), (0x4000_0000, "MEM_READ"), (0x8000_0000, "MEM_WRITE"),
        // Alignment is a 4-bit number, not flags; leaving it unnamed keeps it out of the list.
        (0x00F0_0000, ""),
    ];

    private static readonly (uint, string)[] ClrFlagNames =
    [
        (0x0000_0001, "ILONLY"), (0x0000_0002, "32BITREQUIRED"), (0x0000_0004, "IL_LIBRARY"), (0x0000_0008, "STRONGNAMESIGNED"),
        (0x0000_0010, "NATIVE_ENTRYPOINT"), (0x0001_0000, "TRACKDEBUGDATA"), (0x0002_0000, "32BITPREFERRED"),
    ];

    private static readonly (uint, string)[] ReadyToRunFlagNames =
    [
        (0x0001, "PLATFORM_NEUTRAL_SOURCE"), (0x0002, "SKIP_TYPE_VALIDATION"), (0x0004, "PARTIAL"), (0x0008, "NONSHARED_PINVOKE_STUBS"),
        (0x0010, "EMBEDDED_MSIL"), (0x0020, "COMPONENT"), (0x0040, "MULTIMODULE_VERSION_BUBBLE"), (0x0080, "UNRELATED_R2R_CODE"),
        (0x0100, "PLATFORM_NATIVE_IMAGE"), (0x0200, "STRIPPED_IL_BODIES"), (0x0400, "STRIPPED_INLINING_INFO"), (0x0800, "STRIPPED_DEBUG_INFO"),
        (0x1000, "VERIFY_GC_MODE_TRANSITIONS"), (0x2000, "SINGLE_THREADED"),
    ];

    private static readonly (uint, string)[] FileFlagNames =
    [
        (0x01, "DEBUG"), (0x02, "PRERELEASE"), (0x04, "PATCHED"), (0x08, "PRIVATEBUILD"), (0x10, "INFOINFERRED"), (0x20, "SPECIALBUILD"),
    ];

    private static readonly Dictionary<int, string> DebugTypeNames = new()
    {
        [1] = "coff",
        [2] = "code-view",
        [3] = "fpo",
        [4] = "misc",
        [12] = "vc-feature",
        [13] = "pogo",
        [14] = "iltcg",
        [16] = "reproducible",
        [17] = "embedded-portable-pdb",
        [19] = "pdb-checksum",
        [20] = "ex-dll-characteristics",
        [PerfMapEntryType] = "r2r-perf-map",
    };

    private static readonly Dictionary<ushort, string> CertificateTypeNames = new()
    {
        [1] = "X509",
        [2] = "PKCS_SIGNED_DATA",
        [4] = "TS_STACK_SIGNED",
    };

    private sealed record ClrHeader(ushort MajorVersion, ushort MinorVersion, DirectoryEntry Metadata, uint Flags, int EntryPoint, DirectoryEntry StrongNameSignature, DirectoryEntry ManagedNativeHeader);

    private sealed record MetadataSummary(string Version, AssemblyImageIdentity? Assembly);

    private sealed record VersionBlock(string Key, int Value, int ValueLength, int End);

    /// <summary>
    /// Reads an image by RVA in its layout, page by page, and records the parts whose bytes the source lacks: those
    /// parts are left out rather than read as zeros.
    /// </summary>
    private sealed class ImageView(ReadMemory read, ulong start, ImageLayout layout, PEHeaders headers)
    {
        private readonly List<ImagePart> _missing = [];
        private bool _missed;

        public IReadOnlyList<ImagePart> Missing => _missing;

        /// <summary>Runs <paramref name="reader"/>; its result, or the default with <paramref name="part"/> listed as missing when a read fell on bytes the source lacks.</summary>
        public T? Part<T>(ImagePart part, Func<T?> reader)
        {
            bool outer = _missed;
            _missed = false;
            try
            {
                T? value = reader();
                if (!_missed)
                {
                    return value;
                }

                if (!_missing.Contains(part))
                {
                    _missing.Add(part);
                }

                return default;
            }
            finally
            {
                _missed = outer;
            }
        }

        /// <summary>The <paramref name="length"/> bytes at <paramref name="rva"/>; null when no part of the file is there, or the source lacks them.</summary>
        public byte[]? Read(int rva, int length) =>
            OffsetOf(rva) is { } offset ? ReadAt(offset, length) : null;

        /// <summary>A debug entry's data: by RVA in a loaded image, by file offset in a flat one, where data outside every section is too.</summary>
        public byte[]? ReadDebugData(int rva, int fileOffset, int length) =>
            layout == ImageLayout.Flat && fileOffset > 0 ? ReadAt(fileOffset, length)
            : rva != 0 ? Read(rva, length)
            : null;

        /// <summary>
        /// The bytes from <paramref name="rva"/> to the end of its page or of its section's data, whichever comes first,
        /// at most <paramref name="max"/>; null when the source lacks them.
        /// </summary>
        public byte[]? ReadToPageEnd(int rva, int max)
        {
            if (OffsetOf(rva) is not { } offset)
            {
                return null;
            }

            long toPageEnd = PageSize - (long)((start + (ulong)offset) % PageSize);
            return ReadAt(offset, (int)Math.Min(Math.Min(max, toPageEnd), BytesLeftInSection(rva)));
        }

        // The headers end at SizeOfHeaders; a section's data at its raw size in a file, at the larger of both sizes in memory.
        private long BytesLeftInSection(int rva)
        {
            if (rva < headers.PEHeader!.SizeOfHeaders)
            {
                return headers.PEHeader.SizeOfHeaders - rva;
            }

            foreach (SectionHeader section in headers.SectionHeaders)
            {
                long size = layout == ImageLayout.Flat ? section.SizeOfRawData : Math.Max(section.VirtualSize, section.SizeOfRawData);
                if (rva >= section.VirtualAddress && rva < section.VirtualAddress + size)
                {
                    return section.VirtualAddress + size - rva;
                }
            }

            return 0;
        }

        /// <summary>A NUL-terminated ASCII name at <paramref name="rva"/>, at most <paramref name="max"/> bytes; null when the source lacks it.</summary>
        public string? ReadAsciiZ(int rva, int max = MaxNameLength)
        {
            // Names are short: read to the end of the page first, then the rest.
            byte[]? bytes = ReadToPageEnd(rva, max);
            if (bytes is not null && Array.IndexOf(bytes, (byte)0) < 0 && bytes.Length < max)
            {
                bytes = Read(rva, max);
            }

            return bytes is null ? null : Encoding.ASCII.GetString(bytes, 0, Array.IndexOf(bytes, (byte)0) is >= 0 and var nul ? nul : bytes.Length);
        }

        /// <summary>Reads at an address that no RVA maps, such as the CLI header's directory entry in the header page.</summary>
        public int ReadRaw(ulong address, Span<byte> buffer) => read(address, buffer);

        private long? OffsetOf(int rva)
        {
            if (rva <= 0)
            {
                return null;
            }

            if (layout == ImageLayout.Loaded || rva < headers.PEHeader!.SizeOfHeaders)
            {
                return rva;
            }

            int offset = PeImageRebuilder.RvaToFileOffset(headers, rva);
            return offset < 0 ? null : offset;
        }

        private byte[]? ReadAt(long offset, int length)
        {
            if (length <= 0 || length > MaxPartSize || offset < 0 || offset + length > PeImageRebuilder.MaxImageSize)
            {
                return null;
            }

            byte[] data = new byte[length];
            ulong address = start + (ulong)offset;
            for (int position = 0; position < length;)
            {
                int chunk = (int)Math.Min(PageSize - ((address + (ulong)position) % PageSize), (ulong)(length - position));
                if (read(address + (ulong)position, data.AsSpan(position, chunk)) < chunk)
                {
                    _missed = true;
                    return null;
                }

                position += chunk;
            }

            return data;
        }
    }
}
