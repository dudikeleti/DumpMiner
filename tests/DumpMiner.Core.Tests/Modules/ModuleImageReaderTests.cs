// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using DumpMiner.Modules;
using FakeMemory = DumpMiner.Tests.Modules.PeImageRebuilderTests.FakeMemory;

namespace DumpMiner.Tests.Modules;

/// <summary>
/// Checks <see cref="ModuleImageReader"/> against System.Reflection.Metadata's reading of the same files, and of the
/// operating system's where it has one, in both layouts a process can hold an image in.
/// </summary>
public sealed class ModuleImageReaderTests
{
    private const ulong FlatBase = 0x7f00_0000_0000;

    // A PE32 IL-only assembly, a PE32+ ReadyToRun one, and the runtime's own.
    public static TheoryData<string> Images => [typeof(ModuleImageReaderTests).Assembly.Location, typeof(Enumerable).Assembly.Location, typeof(object).Assembly.Location];

    [Theory]
    [MemberData(nameof(Images))]
    public void A_loaded_image_a_flat_image_and_the_file_read_the_same_as_System_Reflection_Metadata_reads_the_file(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        ulong preferredBase = HeadersOf(file).PEHeader!.ImageBase;

        ModuleImageInfo loaded = ModuleImageReader.FromMemory(FakeMemory.Loaded(file, preferredBase).Read, preferredBase, null, [], out var build);
        ModuleImageInfo flat = ModuleImageReader.FromMemory(FakeMemory.Flat(file, FlatBase).Read, FlatBase, ImageLayout.Flat, [], out _);
        ModuleImageInfo fromFile = ModuleImageReader.FromFile(path, ModuleFileSource.LocalFile, "0x1000", []);

        AssertAsTheFileSays(file, path, loaded);
        AssertAsTheFileSays(file, path, flat);
        AssertAsTheFileSays(file, path, fromFile);
        Assert.Equal((HeadersOf(file).CoffHeader.TimeDateStamp, HeadersOf(file).PEHeader!.SizeOfImage), build);
        Assert.Equal(ModuleFileSource.Dump, loaded.Source);
        Assert.Null(loaded.SourcePath);
        Assert.Equal((ModuleFileSource.LocalFile, path, "0x1000"), (fromFile.Source, fromFile.SourcePath, fromFile.ImageBase));
    }

    [Fact]
    public void A_file_smaller_than_a_page_is_read()
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("Small"), typeof(object).Assembly);
        assembly.DefineDynamicModule("Small").DefineType("Empty").CreateType();
        string path = Path.GetTempFileName();
        try
        {
            assembly.Save(path);
            byte[] file = File.ReadAllBytes(path);
            Assert.InRange(file.Length, 1, 4095);

            ModuleImageInfo image = ModuleImageReader.FromFile(path, ModuleFileSource.LocalFile, "0x0", []);

            Assert.Empty(image.Missing);
            Assert.Equal(HeadersOf(file).SectionHeaders.Select(static s => s.Name), image.Headers!.Sections.Select(static s => s.Name));
            Assert.Equal("Small", image.Assembly!.Name);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [MemberData(nameof(Images))]
    public void The_version_resource_has_what_the_operating_system_reads_of_the_file(string path)
    {
        VersionResource version = ModuleImageReader.FromFile(path, ModuleFileSource.LocalFile, "0x0", []).Version!;

        // Windows reads the resource itself; other systems read the assembly's attributes, which the SDK writes into both.
        var expected = FileVersionInfo.GetVersionInfo(path);
        Assert.Equal(expected.FileVersion, Text(version, "FileVersion"));
        Assert.Equal(expected.ProductVersion, Text(version, "ProductVersion"));
        Assert.Equal(expected.CompanyName, Text(version, "CompanyName"));
        Assert.Equal(new Version(expected.FileMajorPart, expected.FileMinorPart, expected.FileBuildPart, expected.FilePrivatePart).ToString(), version.FileVersion);
        Assert.Matches("^[0-9a-f]{8}$", version.Language);
    }

    [Fact]
    public void A_native_DLL_of_Windows_has_its_exports_imports_and_version_and_no_CLI_header()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Native PE files are on Windows.");
        }

        string path = Path.Combine(Environment.SystemDirectory, "kernel32.dll");
        ModuleImageInfo image = ModuleImageReader.FromFile(path, ModuleFileSource.LocalFile, "0x0", []);

        Assert.Empty(image.Missing);
        Assert.Null(image.Clr);
        Assert.Null(image.Assembly);
        Assert.Equal("KERNEL32.dll", image.Exports!.Name, ignoreCase: true);
        Assert.True(image.Exports.Names > 1000, $"{image.Exports.Names} exports by name");
        Assert.Contains(image.Imports!.Modules, m => m.Name.StartsWith("api-ms-win-", StringComparison.OrdinalIgnoreCase) && m.Functions > 0);
        Assert.Equal(image.Imports.Modules.Sum(m => m.Functions), image.Imports.Functions);
        Assert.Contains("DYNAMIC_BASE", image.Headers!.DllCharacteristics);
        Assert.Contains("NX_COMPAT", image.Headers.DllCharacteristics);
        // FileVersionInfo gives a process not manifested for Windows 10 the version of a system DLL as Windows 8's, 6.2;
        // the file holds the version of the system, which .NET reports as it is.
        var expected = FileVersionInfo.GetVersionInfo(path);
        Version system = Environment.OSVersion.Version;
        Assert.Equal(new Version(system.Major, system.Minor, expected.FileBuildPart, expected.FilePrivatePart).ToString(), image.Version!.FileVersion);
        Assert.Equal(expected.CompanyName, Text(image.Version, "CompanyName"));
        Assert.Contains(image.Debug, d => d.Pdb is { Portable: false } pdb && pdb.Path.EndsWith("kernel32.pdb", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The C# compiler doesn't align the table of the one function that an assembly imports, so the function can lie across
    /// the end of a page. Of a long table that is not aligned, some always do.
    /// </summary>
    [Theory]
    [InlineData(Machine.Amd64, 0)]
    [InlineData(Machine.Amd64, 4)]
    [InlineData(Machine.Amd64, 7)]
    [InlineData(Machine.I386, 0)]
    [InlineData(Machine.I386, 2)]
    public void Imported_functions_are_counted_whichever_way_their_table_is_aligned(Machine machine, int misalignment)
    {
        byte[] file = new ImportingFile(machine, misalignment, functions: 3000).Build();
        PEHeader header = HeadersOf(file).PEHeader!;
        ModuleImageInfo loaded = ModuleImageReader.FromMemory(FakeMemory.Loaded(file, header.ImageBase).Read, header.ImageBase, null, [], out _);
        ModuleImageInfo flat = ModuleImageReader.FromMemory(FakeMemory.Flat(file, FlatBase).Read, FlatBase, ImageLayout.Flat, [], out _);

        Assert.All([loaded, flat], static image =>
        {
            Assert.Empty(image.Missing);
            Assert.Equal([new ImportedModule("many.dll", 3000)], image.Imports!.Modules);
        });
    }

    [Fact]
    public void A_part_whose_page_the_dump_lacks_is_listed_as_missing_and_the_others_are_read()
    {
        // The test assembly keeps its resources in a section of their own.
        byte[] file = File.ReadAllBytes(typeof(ModuleImageReaderTests).Assembly.Location);
        PEHeaders headers = HeadersOf(file);
        ulong imageBase = headers.PEHeader!.ImageBase;
        FakeMemory memory = FakeMemory.Loaded(file, imageBase);
        memory.Remove((imageBase + (uint)headers.PEHeader.ResourceTableDirectory.RelativeVirtualAddress) & ~0xFFFUL);

        ModuleImageInfo image = ModuleImageReader.FromMemory(memory.Read, imageBase, null, [], out _);

        Assert.Equal([ImagePart.VersionResource], image.Missing);
        Assert.Null(image.Version);
        Assert.NotNull(image.Assembly);
        Assert.NotEmpty(image.Debug);
    }

    [Fact]
    public void An_image_whose_header_page_the_dump_lacks_has_only_that_said()
    {
        ModuleImageInfo image = ModuleImageReader.FromMemory(new FakeMemory().Read, FlatBase, null, [], out var build);

        Assert.Equal([ImagePart.Headers], image.Missing);
        Assert.Null(image.Headers);
        Assert.Null(build);
        Assert.Contains(image.Notes, n => n.Contains("PE headers could not be read", StringComparison.Ordinal));
    }

    [Fact]
    public void A_loaded_image_does_not_hold_its_signature_and_a_flat_one_does()
    {
        byte[] file = Signed(File.ReadAllBytes(typeof(ModuleImageReaderTests).Assembly.Location));
        ulong imageBase = HeadersOf(file).PEHeader!.ImageBase;

        ImageSignature loaded = ModuleImageReader.FromMemory(FakeMemory.Loaded(file, imageBase).Read, imageBase, null, [], out _).Signature!;
        ImageSignature flat = ModuleImageReader.FromMemory(FakeMemory.Flat(file, FlatBase).Read, FlatBase, ImageLayout.Flat, [], out _).Signature!;

        Assert.Equal(new ImageSignature(0x2000, Held: false), loaded);
        Assert.Equal(new ImageSignature(0x2000, Held: true) { CertificateType = "PKCS_SIGNED_DATA" }, flat);
    }

    [Fact]
    public void ReadyToRun_code_names_the_system_it_is_for_by_the_machine_field()
    {
        PeImageHeaders headers = ModuleImageReader.FromFile(typeof(Enumerable).Assembly.Location, ModuleFileSource.LocalFile, "0x0", []).Headers!;

        // crossgen2 XORs the machine with a value per system other than Windows.
        string? expected = OperatingSystem.IsWindows() ? null : OperatingSystem.IsLinux() ? "Linux" : OperatingSystem.IsMacOS() ? "macOS" : headers.MachineTargetOS;
        Assert.Equal(expected, headers.MachineTargetOS);
        Assert.Equal(RuntimeInformation.ProcessArchitecture switch { Architecture.X64 => "AMD64", Architecture.Arm64 => "ARM64", var other => other.ToString() }, headers.Machine);
    }

    [Fact]
    public void A_component_of_a_composite_image_says_its_code_is_in_one()
    {
        byte[] file = File.ReadAllBytes(typeof(Enumerable).Assembly.Location);
        PEHeaders headers = HeadersOf(file);
        Assert.True(headers.TryGetDirectoryOffset(headers.CorHeader!.ManagedNativeHeaderDirectory, out int nativeHeader));
        int flags = nativeHeader + 8;
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(flags), BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(flags)) | 0x20);

        ReadyToRunImage readyToRun = ModuleImageReader.FromMemory(FakeMemory.Flat(file, FlatBase).Read, FlatBase, ImageLayout.Flat, [], out _).ReadyToRun!;

        Assert.True(readyToRun.Composite);
        Assert.Contains("COMPONENT", readyToRun.Flags);
    }

    [Fact]
    public void A_native_header_without_the_ReadyToRun_signature_is_NGen_code()
    {
        byte[] file = File.ReadAllBytes(typeof(Enumerable).Assembly.Location);
        PEHeaders headers = HeadersOf(file);
        Assert.True(headers.TryGetDirectoryOffset(headers.CorHeader!.ManagedNativeHeaderDirectory, out int nativeHeader));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(nativeHeader), 0x1234);

        ModuleImageInfo image = ModuleImageReader.FromMemory(FakeMemory.Flat(file, FlatBase).Read, FlatBase, ImageLayout.Flat, [], out _);

        Assert.Null(image.ReadyToRun);
        Assert.True(image.Clr!.NGenImage);
    }

    [Fact]
    public void Source_Link_revision_is_the_commit_after_the_plus_of_the_informational_version()
    {
        AssemblyImageIdentity assembly = ModuleImageReader.FromFile(typeof(object).Assembly.Location, ModuleFileSource.LocalFile, "0x0", []).Assembly!;

        string informational = typeof(object).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        Assert.Equal(informational, assembly.InformationalVersion);
        Assert.Equal(informational[(informational.LastIndexOf('+') + 1)..], assembly.SourceRevision);
        Assert.Matches("^[0-9a-f]{40}$", assembly.SourceRevision);
    }

    private static void AssertAsTheFileSays(byte[] file, string path, ModuleImageInfo image)
    {
        using var reader = new PEReader(new MemoryStream(file));
        PEHeaders headers = reader.PEHeaders;
        Assert.Empty(image.Missing);

        PeImageHeaders h = image.Headers!;
        Assert.Equal(headers.PEHeader!.Magic == PEMagic.PE32Plus ? "PE32+" : "PE32", h.Format);
        Assert.Equal($"0x{(ushort)headers.CoffHeader.Machine:x4}", h.MachineValue);
        Assert.Equal($"0x{(uint)headers.CoffHeader.TimeDateStamp:x8}", h.TimeStamp);
        Assert.Equal(headers.PEHeader.SizeOfImage, h.SizeOfImage);
        Assert.Equal($"0x{headers.PEHeader.CheckSum:x8}", h.CheckSum);
        Assert.Equal(headers.CoffHeader.Characteristics.HasFlag(Characteristics.Dll), h.Characteristics.Contains("DLL"));
        Assert.Equal(headers.PEHeader.DllCharacteristics.HasFlag(DllCharacteristics.DynamicBase), h.DllCharacteristics.Contains("DYNAMIC_BASE"));
        Assert.Equal(headers.PEHeader.DllCharacteristics.HasFlag(DllCharacteristics.NxCompatible), h.DllCharacteristics.Contains("NX_COMPAT"));
        Assert.Equal(headers.SectionHeaders.Select(s => (s.Name, s.VirtualSize, (long)s.SizeOfRawData)), h.Sections.Select(s => (s.Name, (int)s.VirtualSize, s.RawSize)));

        CorHeader cor = headers.CorHeader!;
        Assert.Equal($"{cor.MajorRuntimeVersion}.{cor.MinorRuntimeVersion}", image.Clr!.HeaderVersion);
        Assert.Equal(cor.Flags.HasFlag(CorFlags.ILOnly), image.Clr.Flags.Contains("ILONLY"));
        Assert.Equal(cor.Flags.HasFlag(CorFlags.StrongNameSigned), image.Clr.Flags.Contains("STRONGNAMESIGNED"));
        Assert.Equal(cor.StrongNameSignatureDirectory.Size, image.Clr.StrongNameSignatureSize);
        Assert.Equal(cor.ManagedNativeHeaderDirectory.Size > 0, image.ReadyToRun is not null);

        MetadataReader metadata = reader.GetMetadataReader();
        Assert.Equal(metadata.MetadataVersion, image.Clr.MetadataVersion);
        AssemblyName name = AssemblyName.GetAssemblyName(path);
        Assert.Equal(name.Name, image.Assembly!.Name);
        Assert.Equal(name.Version!.ToString(), image.Assembly.Version);
        byte[]? token = name.GetPublicKeyToken();
        Assert.Equal(token is { Length: > 0 } ? Convert.ToHexStringLower(token) : null, image.Assembly.PublicKeyToken);
        // Each of the images is loaded already; CoreLib cannot be loaded again. A test that reruns code loads the tests'
        // own assembly once more, in a context of its own.
        Assembly assembly = AssemblyLoadContext.Default.Assemblies.Single(a => !a.IsDynamic && a.Location == path);
        Assert.Equal(assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version, image.Assembly.FileVersion);
        Assert.Equal(assembly.GetCustomAttribute<System.Runtime.Versioning.TargetFrameworkAttribute>()?.FrameworkName, image.Assembly.TargetFramework);

        DebugDirectoryEntry[] entries = [.. reader.ReadDebugDirectory()];
        Assert.Equal(entries.Select(e => ((int)e.Type, (int)e.MajorVersion, (int)e.MinorVersion, e.DataSize)), image.Debug.Select(d => (d.TypeValue, d.MajorVersion, d.MinorVersion, d.DataSize)));
        foreach ((DebugDirectoryEntry entry, DebugDirectoryItem item) in entries.Zip(image.Debug))
        {
            if (entry.Type == DebugDirectoryEntryType.CodeView)
            {
                CodeViewDebugDirectoryData codeView = reader.ReadCodeViewDebugDirectoryData(entry);
                Assert.Equal(new PdbReference(codeView.Path, codeView.Guid.ToString("D", CultureInfo.InvariantCulture), codeView.Age, entry.IsPortableCodeView), item.Pdb);
            }
            else if (entry.Type == DebugDirectoryEntryType.PdbChecksum)
            {
                PdbChecksumDebugDirectoryData checksum = reader.ReadPdbChecksumDebugDirectoryData(entry);
                Assert.Equal((checksum.AlgorithmName, Convert.ToHexStringLower(checksum.Checksum.AsSpan())), (item.ChecksumAlgorithm, item.Checksum));
            }
        }

        // An IL-only assembly imports _CorDllMain or _CorExeMain from mscoree.dll; a ReadyToRun one of .NET imports nothing.
        if (headers.PEHeader.ImportTableDirectory.Size > 0)
        {
            Assert.Equal([new ImportedModule("mscoree.dll", 1)], image.Imports!.Modules);
        }
        else
        {
            Assert.Null(image.Imports);
        }
    }

    private static string? Text(VersionResource version, string key) => version.Strings.FirstOrDefault(s => s.Key == key)?.Value;

    private static PEHeaders HeadersOf(byte[] file) => new PEReader(new MemoryStream(file)).PEHeaders;

    /// <summary>Appends a certificate table whose first certificate is PKCS #7 signed data, and points the security directory at it.</summary>
    private static byte[] Signed(byte[] file)
    {
        int offset = (file.Length + 7) & ~7;
        const int Size = 0x2000;
        byte[] signed = new byte[offset + Size];
        file.CopyTo(signed, 0);
        BinaryPrimitives.WriteInt32LittleEndian(signed.AsSpan(offset), Size);
        BinaryPrimitives.WriteUInt16LittleEndian(signed.AsSpan(offset + 4), 0x0200);
        BinaryPrimitives.WriteUInt16LittleEndian(signed.AsSpan(offset + 6), 0x0002);
        PEHeaders headers = HeadersOf(file);
        int directories = headers.PEHeaderStartOffset + (headers.PEHeader!.Magic == PEMagic.PE32Plus ? 112 : 96);
        BinaryPrimitives.WriteInt32LittleEndian(signed.AsSpan(directories + (4 * 8)), offset);
        BinaryPrimitives.WriteInt32LittleEndian(signed.AsSpan(directories + (4 * 8) + 4), Size);
        return signed;
    }

    /// <summary>A native file with one section, which imports functions of one library by ordinal.</summary>
    private sealed class ImportingFile(Machine machine, int misalignment, int functions)
        : PEBuilder(new PEHeaderBuilder(machine, sectionAlignment: 0x1000), deterministicIdProvider: null)
    {
        private const int SectionRva = 0x1000;
        private const int NameOffset = 40;
        private const int TableOffset = 64;

        private readonly int _table = TableOffset + misalignment;

        public byte[] Build()
        {
            var file = new BlobBuilder();
            Serialize(file);
            return file.ToArray();
        }

        protected override ImmutableArray<Section> CreateSections() =>
            [new Section(".rdata", SectionCharacteristics.ContainsInitializedData | SectionCharacteristics.MemRead)];

        protected override BlobBuilder SerializeSection(string name, SectionLocation location)
        {
            Assert.Equal(SectionRva, location.RelativeVirtualAddress);
            bool is64 = machine == Machine.Amd64;
            byte[] section = new byte[_table + ((functions + 1) * (is64 ? 8 : 4))];
            BinaryPrimitives.WriteInt32LittleEndian(section, SectionRva + _table);
            BinaryPrimitives.WriteInt32LittleEndian(section.AsSpan(12), SectionRva + NameOffset);
            "many.dll"u8.CopyTo(section.AsSpan(NameOffset));
            for (int i = 0; i < functions; i++)
            {
                if (is64)
                {
                    BinaryPrimitives.WriteUInt64LittleEndian(section.AsSpan(_table + (i * 8)), 0x8000_0000_0000_0001);
                }
                else
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(section.AsSpan(_table + (i * 4)), 0x8000_0001);
                }
            }

            var builder = new BlobBuilder();
            builder.WriteBytes(section);
            return builder;
        }

        protected override PEDirectoriesBuilder GetDirectories() => new() { ImportTable = new DirectoryEntry(SectionRva, NameOffset) };
    }
}
