// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using DumpMiner.Modules;
using DumpMiner.Symbols;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The corpus dumps were taken on this machine, so every module's file is here: a module the dump lacks pages of is
/// taken from it, and one rebuilt from the dump must be that file byte for byte, except for a signature, which is
/// never loaded into memory, and the data that the native code of a module writes.
/// </summary>
public sealed class ModuleExtractionTests : IDisposable
{
    private readonly string _output = Directory.CreateTempSubdirectory("dumpminer-extract-").FullName;
    private readonly string _cache = Directory.CreateTempSubdirectory("dumpminer-cache-").FullName;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    public void Dispose()
    {
        Directory.Delete(_output, recursive: true);
        Directory.Delete(_cache, recursive: true);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_module_is_extracted_complete_and_a_file_rebuilt_from_the_dump_is_the_file_on_disk(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        var options = new DumpOpenOptions { Symbols = new SymbolStoreOptions { Offline = true, CacheDirectory = _cache } };
        using var session = DumpSession.Open(corpusCase.DumpPath, options, TestContext.Current.CancellationToken);
        Assert.NotNull(session.Runtime);
        ProgramFiles files = Assert.IsType<ProgramFiles>(session.Summary.ProgramFiles);
        Assert.True(files.Modules > 0 && files.NotFound.All(static f => OperatingSystem.IsWindows() && f.LoadedFromMemory is true), $"Not found: {string.Join(", ", files.NotFound)}");
        var extractor = new ModuleExtractor(session);

        var results = new List<string>();
        ModuleExtraction? application = null;
        foreach (DumpModule module in extractor.Modules)
        {
            ModuleExtraction extraction = extractor.Extract(module, _output);
            if (!extraction.IsComplete && IsLeftOut(files, module))
            {
                continue;
            }

            Assert.True(extraction.IsComplete, $"{module.Name} at {module.ImageBase}: {string.Join(" ", extraction.Notes)}");
            Assert.NotNull(extraction.DataWrittenByProcess);

            string comparison = "not compared with";
            if (extraction.OutputPath is { } written && module.Path is { } original && SameBuild(original, written))
            {
                if (extraction.DataWrittenByProcess is false)
                {
                    AssertSameFile(original, written, extraction.SignatureOmitted, LoadedAt(module));
                    comparison = "equal to";
                }
                else if (AssertSameMetadata(original, written))
                {
                    comparison = "with the metadata of";
                }
            }

            results.Add($"{module.Name}: {extraction.Source}{(extraction.DataWrittenByProcess is true ? " with data written by the process" : "")}, {comparison} the file on disk");

            if (module.Name == corpusCase.ProgramFile && module.InRuntimeList)
            {
                application = extraction;
            }
        }

        string summary = $"{id}: {string.Join("; ", results)}";
        TestContext.Current.SendDiagnosticMessage(summary);
        Assert.NotNull(application);
        Assert.False(application.DataWrittenByProcess, summary);
        JsonNode dump = corpusCase.Labels["dump"]!;
        if (dump["os"]!.GetValue<string>() == "windows" && dump["type"]!.GetValue<string>() == "heap")
        {
            // A heap dump the runtime writes on Windows lacks even the application's PE headers, so its file comes from disk.
            Assert.True(application.Source == ModuleFileSource.LocalFile && !HeadersInDump(session, application.Module), summary);
        }
        else
        {
            AssertDumpPagesMatchTheFile(session, application.Module);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Native_libraries_are_the_files_that_are_not_PE_modules_with_their_builds(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        var options = new DumpOpenOptions { Symbols = new SymbolStoreOptions { Offline = true, CacheDirectory = _cache } };
        using var session = DumpSession.Open(corpusCase.DumpPath, options, TestContext.Current.CancellationToken);
        var extractor = new ModuleExtractor(session);
        IReadOnlyList<NativeLibrary> libraries = extractor.NativeLibraries;
        if (session.Summary.OS == DumpOS.Windows)
        {
            // Windows' native modules are PE files, in the module list.
            Assert.Empty(libraries);
            return;
        }

        Assert.Equal([.. libraries.OrderBy(l => ulong.Parse(l.ImageBase.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture))], libraries);
        Assert.DoesNotContain(libraries, l => extractor.Modules.Any(m => m.ImageBase == l.ImageBase));
        NativeLibraryFormat format = session.Summary.OS == DumpOS.MacOS ? NativeLibraryFormat.MachO : NativeLibraryFormat.Elf;
        Assert.All(libraries, l => Assert.Equal(format, l.Format));
        NativeLibrary runtime = Assert.Single(libraries, l => l.Name is "libcoreclr.so" or "libcoreclr.dylib");
        Assert.NotNull(runtime.BuildId);
        Assert.True(runtime.SizeBytes > 0);

        // The corpus ran on this machine: each file here of the same build has the build ID the dump records.
        int compared = 0;
        foreach (NativeLibrary library in libraries.Where(l => l.Path is { } path && File.Exists(path)))
        {
            if (ModuleIdentityReader.TryRead(library.Path!)?.BuildId is { } onDisk)
            {
                Assert.Equal(onDisk, library.BuildId, StringComparer.OrdinalIgnoreCase);
                compared++;
            }
        }

        Assert.True(compared > 0, "No native library's file is on this machine.");
        if (format == NativeLibraryFormat.Elf)
        {
            // ClrMD leaves out the dynamic loader, which runs dlopen and lazy binding.
            Assert.Contains(libraries, l => l.Name.StartsWith("ld-linux", StringComparison.Ordinal) && l.BuildId is not null);
            Assert.Contains(libraries, l => l.Name.StartsWith("libc.so", StringComparison.Ordinal));
            Assert.Equal(RuntimeBuildStamp.FileVersion(RuntimeBuildStamp.TryRead(runtime.Path!)), runtime.Version);
            Assert.All(libraries.Where(l => l.Name.StartsWith("libc.so", StringComparison.Ordinal)), l => Assert.Null(l.Version));
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_module_image_says_what_its_file_on_disk_says(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        SaysWhatItsFileSays(id, corpusCase.DumpPath);
    }

    // On Linux, the runtime also maps an assembly as its file is, and a heap dump holds the first page of that alone. What comes
    // after it in memory is not the assembly's, though it would be if the assembly were laid out by its sections.
    [Theory]
    [MemberData(nameof(Cases))]
    public void The_image_of_an_assembly_mapped_as_its_file_is_ends_with_the_file(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is added to a Linux core only.");
        var corpusCase = CorpusCase.Load(id);
        (ulong Start, ulong End)[] behind;
        using (var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            IDataReader memory = session.Target.DataReader;
            AddressRange[] files = [.. session.MemoryMap!.Regions.Where(static r => r.Backing == RegionBacking.Mapped).Select(static r => r.Range)];
            behind = [.. session.Target.EnumerateModules().Where(m => ModuleImage.IsMappedFile(m, memory, session.MemoryMap))
                .Select(m => (Start: m.ImageBase + ModuleImage.Size(m, memory, session.MemoryMap), End: m.ImageBase + (((ulong)m.IndexFileSize + 0xFFF) & ~0xFFFUL)))
                .Select(r => (r.Start, End: files.Where(f => f.End > r.Start).Select(static f => f.Start).Append(r.End).Min()))
                .Where(static r => r.Start < r.End)];
        }

        Assert.SkipWhen(behind.Length == 0, $"{id}: no memory is free behind an assembly that is mapped as its file is.");
        string copy = Path.Combine(_output, "copy.dmp");
        File.Copy(corpusCase.DumpPath, copy);
        Array.ForEach(behind, r => DumpMemory.AddZeros(copy, r.Start, r.End));
        SaysWhatItsFileSays(id, copy);
    }

    private void SaysWhatItsFileSays(string id, string dump)
    {
        var options = new DumpOpenOptions { Symbols = new SymbolStoreOptions { Offline = true, CacheDirectory = _cache } };
        using var session = DumpSession.Open(dump, options, TestContext.Current.CancellationToken);
        var extractor = new ModuleExtractor(session);

        var sources = new List<string>();
        foreach (DumpModule module in extractor.Modules)
        {
            ModuleImageInfo image = extractor.ReadImage(module);
            string where = $"{module.Name} at {module.ImageBase} lacks {string.Join(", ", image.Missing)}: {string.Join(" ", image.Notes)}";

            if (image.Missing.Count > 0 && IsLeftOut(session.Summary.ProgramFiles!, module))
            {
                continue;
            }

            // Every file is on this machine, so a part the dump lacks is read from it.
            Assert.True(image.Missing.Count == 0, where);
            sources.Add($"{module.Name}: {image.Source}");
            if (module.Path is not { } path || !File.Exists(path) || Headers(path) is var headers && $"0x{(uint)headers.CoffHeader.TimeDateStamp:x8}" != image.Headers!.TimeStamp)
            {
                continue;
            }

            ModuleImageInfo file = ModuleImageReader.FromFile(path, ModuleFileSource.LocalFile, module.ImageBase, []);
            bool converted = file.Headers!.Format != image.Headers!.Format;
            Assert.True(Comparable(file, converted) == Comparable(image, converted), $"{where}\nThe file:\n{Comparable(file, converted)}\nThe dump:\n{Comparable(image, converted)}");
        }

        TestContext.Current.SendDiagnosticMessage($"{id}: {string.Join("; ", sources)}");

        // What only the dump can differ in: where it came from, the header's ImageBase, which Windows rewrites when it
        // relocates an image, the headers of a 32-bit IL-only assembly that 64-bit .NET Framework converts, and the
        // certificate table, which a loaded image never holds.
        static string Comparable(ModuleImageInfo image, bool converted)
        {
            ModuleImageInfo comparable = image with
            {
                Source = ModuleFileSource.Dump,
                SourcePath = null,
                Notes = [],
                Headers = converted ? null : image.Headers! with { HeaderImageBase = "" },
                Signature = image.Signature is { } signature ? new ImageSignature(signature.TableSize, Held: false) : null,
            };
            return JsonSerializer.Serialize(comparable, AnalysisJsonContext.Default.ModuleImageInfo);
        }
    }

    // A heap dump that Windows writes lacks what the process loaded from memory, and there is no file to read instead.
    private static bool IsLeftOut(ProgramFiles files, DumpModule module) =>
        OperatingSystem.IsWindows() && module.Path is null && files.NotFound.Any(f => f.LoadedFromMemory is true && f.Name == module.Name);

    /// <summary>
    /// A dump holds the pages of the application's image that the process read, which depends on the build; every byte
    /// rebuilt from a page the dump holds must be the file's.
    /// </summary>
    private static void AssertDumpPagesMatchTheFile(DumpSession session, DumpModule module)
    {
        ReadMemory read = session.Target.DataReader.Read;
        ulong imageBase = LoadedAt(module);
        RebuiltImage image = PeImageRebuilder.Rebuild(read, imageBase);
        byte[] expected = File.ReadAllBytes(module.Path!);
        PEHeaders headers = Headers(module.Path!);
        Assert.Equal(expected.Length, image.File.Length);
        byte[] present = new byte[1];
        AcceptRelocation(expected, headers, imageBase, image.File, offset => AddressOf(headers, image.Layout, imageBase, offset) is { } at && read(at, present) == 1);

        int compared = 0;
        Span<byte> one = stackalloc byte[1];
        for (int offset = 0; offset < expected.Length; offset++)
        {
            if (AddressOf(headers, image.Layout, imageBase, offset) is { } address && read(address, one) == 1)
            {
                Assert.True(expected[offset] == image.File[offset], $"{module.Name} rebuilt from the dump differs from {module.Path} at offset {offset}.");
                compared++;
            }
        }

        Assert.True(compared >= headers.PEHeader!.SizeOfHeaders, $"Only {compared} bytes of {module.Name} are in the dump.");
    }

    /// <summary>Where the byte at a file offset is in memory, or null for file padding a loaded image does not map.</summary>
    private static ulong? AddressOf(PEHeaders headers, ImageLayout layout, ulong imageBase, int offset)
    {
        if (layout == ImageLayout.Flat || offset < headers.PEHeader!.SizeOfHeaders)
        {
            return imageBase + (ulong)offset;
        }

        foreach (SectionHeader section in headers.SectionHeaders)
        {
            int length = section.VirtualSize == 0 ? section.SizeOfRawData : Math.Min(section.SizeOfRawData, section.VirtualSize);
            if (offset >= section.PointerToRawData && offset < section.PointerToRawData + length)
            {
                return imageBase + (ulong)section.VirtualAddress + (ulong)(offset - section.PointerToRawData);
            }
        }

        return null;
    }

    private static bool HeadersInDump(DumpSession session, DumpModule module)
    {
        Span<byte> page = stackalloc byte[0x1000];
        return session.Target.DataReader.Read(ulong.Parse(module.ImageBase.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture), page) == page.Length;
    }

    private static bool SameBuild(string original, string written)
    {
        if (!File.Exists(original))
        {
            return false;
        }

        PEHeaders expected = Headers(original), actual = Headers(written);
        return expected.CoffHeader.TimeDateStamp == actual.CoffHeader.TimeDateStamp && expected.PEHeader!.SizeOfImage == actual.PEHeader!.SizeOfImage;
    }

    /// <summary>
    /// Native code writes data, never metadata, so a managed module's metadata must be the file's; returns whether the
    /// module has metadata to compare.
    /// </summary>
    private static bool AssertSameMetadata(string original, string written)
    {
        PEHeaders expected = Headers(original), actual = Headers(written);
        if (expected.CorHeader is null)
        {
            return false;
        }

        byte[] expectedFile = File.ReadAllBytes(original), actualFile = File.ReadAllBytes(written);
        Assert.Equal(
            expectedFile.AsSpan(expected.MetadataStartOffset, expected.MetadataSize).ToArray(),
            actualFile.AsSpan(actual.MetadataStartOffset, actual.MetadataSize).ToArray());
        return true;
    }

    private static PEHeaders Headers(string path)
    {
        using var reader = new PEReader(File.OpenRead(path));
        return reader.PEHeaders;
    }

    private static void AssertSameFile(string original, string written, bool signatureOmitted, ulong loadedAt)
    {
        byte[] expected = File.ReadAllBytes(original);
        byte[] actual = File.ReadAllBytes(written);
        PEHeaders headers = Headers(original);
        if (signatureOmitted)
        {
            DirectoryEntry certificates = headers.PEHeader!.CertificateTableDirectory;
            Assert.Equal(expected.Length, certificates.RelativeVirtualAddress + certificates.Size);
            Assert.InRange(actual.Length, certificates.RelativeVirtualAddress - 7, certificates.RelativeVirtualAddress);
            expected = expected[..actual.Length];
        }

        if (expected.Length == actual.Length)
        {
            AcceptRelocation(expected, headers, loadedAt, actual, _ => true);
        }

        int same = expected.AsSpan().CommonPrefixLength(actual);
        Assert.True(
            same == expected.Length && same == actual.Length,
            $"{written} differs from {original} at offset {same} (sizes {actual.Length} and {expected.Length}).");
    }

    private static ulong LoadedAt(DumpModule module) => ulong.Parse(module.ImageBase.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    /// <summary>
    /// Windows can load an image away from its preferred base, and then rewrites the header's ImageBase and every slot
    /// that the image's base relocations name. Where <paramref name="actual"/> holds such a byte (and
    /// <paramref name="inDump"/> says the dump had it), each of those values must be the file's, or the file's moved by
    /// exactly the distance between the two bases; <paramref name="expected"/> then takes the actual value, so the
    /// byte comparison that follows checks everything else.
    /// A 64-bit process also converts the headers of a 32-bit IL-only image, such as an AnyCPU assembly, to PE32+.
    /// Those headers are then taken as they are, and only the sections are compared.
    /// </summary>
    private static void AcceptRelocation(byte[] expected, PEHeaders headers, ulong loadedAt, byte[] actual, Func<int, bool> inDump)
    {
        PEHeader pe = headers.PEHeader!;
        bool wide = pe.Magic == PEMagic.PE32Plus;
        int magic = headers.PEHeaderStartOffset;
        bool converted = !wide && inDump(magic) && BinaryPrimitives.ReadUInt16LittleEndian(actual.AsSpan(magic)) == (ushort)PEMagic.PE32Plus;
        if (converted)
        {
            Assert.True(headers.CorHeader is { Flags: var flags } && flags.HasFlag(CorFlags.ILOnly), "Only IL-only images have their headers converted to PE32+.");
            actual.AsSpan(0, pe.SizeOfHeaders).CopyTo(expected);
        }

        if (loadedAt == pe.ImageBase)
        {
            return;
        }

        ulong delta = loadedAt - pe.ImageBase;
        if (!converted)
        {
            Accept(headers.PEHeaderStartOffset + (wide ? 24 : 28), wide ? 8 : 4);
        }

        if (pe.BaseRelocationTableDirectory.Size <= 0 || !headers.TryGetDirectoryOffset(pe.BaseRelocationTableDirectory, out int block))
        {
            return;
        }

        int end = block + pe.BaseRelocationTableDirectory.Size;
        while (block + 8 <= end)
        {
            int pageRva = BinaryPrimitives.ReadInt32LittleEndian(expected.AsSpan(block));
            int blockSize = BinaryPrimitives.ReadInt32LittleEndian(expected.AsSpan(block + 4));
            Assert.InRange(blockSize, 8, end - block);
            for (int entry = block + 8; entry + 2 <= block + blockSize; entry += 2)
            {
                ushort value = BinaryPrimitives.ReadUInt16LittleEndian(expected.AsSpan(entry));
                int size = (value >> 12) switch { 10 => 8, 3 => 4, _ => 0 };
                int section = headers.GetContainingSectionIndex(pageRva + (value & 0xFFF));
                if (size > 0 && section >= 0)
                {
                    SectionHeader header = headers.SectionHeaders[section];
                    Accept(pageRva + (value & 0xFFF) - header.VirtualAddress + header.PointerToRawData, size);
                }
            }

            block += blockSize;
        }

        void Accept(int offset, int size)
        {
            if (offset + size > expected.Length || !inDump(offset))
            {
                return;
            }

            ulong file = size == 8 ? BinaryPrimitives.ReadUInt64LittleEndian(expected.AsSpan(offset)) : BinaryPrimitives.ReadUInt32LittleEndian(expected.AsSpan(offset));
            ulong loaded = size == 8 ? BinaryPrimitives.ReadUInt64LittleEndian(actual.AsSpan(offset)) : BinaryPrimitives.ReadUInt32LittleEndian(actual.AsSpan(offset));
            ulong moved = size == 8 ? file + delta : (uint)(file + delta);
            Assert.True(loaded == file || loaded == moved, $"At offset {offset}: {loaded:x} is neither the file's {file:x} nor that moved to the load address ({moved:x}).");
            actual.AsSpan(offset, size).CopyTo(expected.AsSpan(offset));
        }
    }
}
