// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DumpMiner.Modules;

namespace DumpMiner.Tests.Modules;

public sealed class PeImageRebuilderTests
{
    private static readonly byte[] Assembly = File.ReadAllBytes(typeof(PeImageRebuilderTests).Assembly.Location);
    private static readonly PEHeaders Headers = new PEReader(new MemoryStream(Assembly)).PEHeaders;
    private static readonly ulong PreferredBase = Headers.PEHeader!.ImageBase;
    private static readonly byte[] ReadyToRun = File.ReadAllBytes(typeof(Enumerable).Assembly.Location);
    private static readonly PEHeaders ReadyToRunHeaders = HeadersOf(ReadyToRun);
    private static readonly ulong ReadyToRunBase = ReadyToRunHeaders.PEHeader!.ImageBase;

    // A PE32 IL-only assembly, and a PE32+ ReadyToRun one, whose relocations are 64-bit.
    public static TheoryData<string> Images => [typeof(PeImageRebuilderTests).Assembly.Location, typeof(Enumerable).Assembly.Location];

    [Theory]
    [MemberData(nameof(Images))]
    public void A_loaded_image_is_rebuilt_byte_for_byte_up_to_its_signature(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        ulong preferredBase = HeadersOf(file).PEHeader!.ImageBase;
        var memory = FakeMemory.Loaded(file, preferredBase);

        var image = PeImageRebuilder.Rebuild(memory.Read, preferredBase);

        Assert.Equal(ImageLayout.Loaded, image.Layout);
        Assert.Equal(0, image.PagesMissing);
        AssertSameFileUpToSignature(file, image);
    }

    [Theory]
    [MemberData(nameof(Images))]
    public void ReadyToRun_code_is_native_code_and_IL_is_not(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        ulong preferredBase = HeadersOf(file).PEHeader!.ImageBase;

        var image = PeImageRebuilder.Rebuild(FakeMemory.Loaded(file, preferredBase).Read, preferredBase);

        bool readyToRun = HeadersOf(file).CorHeader!.ManagedNativeHeaderDirectory.Size > 0;
        Assert.Equal(readyToRun, image.HasNativeCode);
        Assert.Equal(readyToRun, image.DataWrittenByProcess);
    }

    [Fact]
    public void A_flat_image_holds_no_data_written_by_the_process()
    {
        const ulong Base = 0x7f00_0000_0000;

        var image = PeImageRebuilder.Rebuild(FakeMemory.Flat(ReadyToRun, Base).Read, Base, ImageLayout.Flat);

        Assert.Equal(ReadyToRun, image.File);
        Assert.False(image.DataWrittenByProcess);
    }

    [Fact]
    public void A_component_of_a_composite_ReadyToRun_image_has_no_native_code()
    {
        byte[] file = [.. ReadyToRun];
        int flags = NativeHeaderOffset + 8;
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(flags), BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(flags)) | 0x20);

        var image = PeImageRebuilder.Rebuild(FakeMemory.Loaded(file, ReadyToRunBase).Read, ReadyToRunBase);

        Assert.False(image.HasNativeCode);
    }

    [Fact]
    public void A_native_header_that_is_not_ReadyToRun_is_taken_as_NGen_code()
    {
        byte[] file = [.. ReadyToRun];
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(NativeHeaderOffset), 0x1234);

        var image = PeImageRebuilder.Rebuild(FakeMemory.Loaded(file, ReadyToRunBase).Read, ReadyToRunBase);

        Assert.True(image.HasNativeCode);
    }

    [Fact]
    public void Native_code_is_unknown_when_the_dump_lacks_the_ReadyToRun_header()
    {
        // Point the native header at a page of its own, then leave that page out.
        byte[] file = [.. ReadyToRun];
        int elsewhere = (ReadyToRunHeaders.PEHeader!.CorHeaderTableDirectory.RelativeVirtualAddress & ~0xFFF) + 0x2000;
        SectionHeader text = ReadyToRunHeaders.SectionHeaders.First(s => s.Name == ".text");
        Assert.InRange(elsewhere, text.VirtualAddress, text.VirtualAddress + text.VirtualSize - 0x1000);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(ReadyToRunHeaders.CorHeaderStartOffset + 64), elsewhere);
        var memory = FakeMemory.Loaded(file, ReadyToRunBase);
        memory.Remove(ReadyToRunBase + (uint)elsewhere);

        var image = PeImageRebuilder.Rebuild(memory.Read, ReadyToRunBase);

        Assert.NotNull(HeadersOf(image.File).CorHeader);
        Assert.Null(image.HasNativeCode);
        Assert.Null(image.DataWrittenByProcess);
    }

    [Fact]
    public void An_image_without_a_CLI_header_has_native_code()
    {
        byte[] file = [.. Assembly];
        BinaryPrimitives.WriteInt64LittleEndian(file.AsSpan(CliDirectoryOffset), 0);

        var image = PeImageRebuilder.Rebuild(FakeMemory.Loaded(file, PreferredBase).Read, PreferredBase);

        Assert.True(image.HasNativeCode);
    }

    [Fact]
    public void An_assembly_that_is_not_IL_only_has_native_code()
    {
        byte[] file = [.. Assembly];
        int flags = Headers.CorHeaderStartOffset + 16;
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(flags), (int)(Headers.CorHeader!.Flags & ~CorFlags.ILOnly));

        var image = PeImageRebuilder.Rebuild(FakeMemory.Loaded(file, PreferredBase).Read, PreferredBase);

        Assert.True(image.HasNativeCode);
    }

    [Fact]
    public void Native_code_is_unknown_when_the_dump_lacks_the_CLI_header()
    {
        var memory = FakeMemory.Loaded(Assembly, PreferredBase);
        memory.Remove((PreferredBase + (uint)Headers.PEHeader!.CorHeaderTableDirectory.RelativeVirtualAddress) & ~0xFFFUL);

        var image = PeImageRebuilder.Rebuild(memory.Read, PreferredBase, ImageLayout.Loaded);

        Assert.Equal(1, image.PagesMissing);
        Assert.Null(image.HasNativeCode);
        Assert.Null(image.DataWrittenByProcess);
    }

    [Theory]
    [MemberData(nameof(Images))]
    public void Relocations_applied_by_the_loader_are_undone(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        PEHeaders headers = HeadersOf(file);
        ulong preferredBase = headers.PEHeader!.ImageBase;
        ulong actualBase = preferredBase + 0x100_0000;
        var memory = FakeMemory.Loaded(file, actualBase);
        int relocated = memory.ApplyRelocations(headers, actualBase, preferredBase);

        var image = PeImageRebuilder.Rebuild(memory.Read, actualBase);

        Assert.True(relocated > 0);
        AssertSameFileUpToSignature(file, image);
    }

    [Theory]
    [InlineData(8, -1)]                 // VirtualSize
    [InlineData(12, 0x7FFF_F000)]       // VirtualAddress
    [InlineData(16, -0x1000)]           // SizeOfRawData
    [InlineData(20, int.MinValue)]      // PointerToRawData
    [InlineData(20, 0x7FFF_0000)]       // PointerToRawData past any plausible file
    public void A_section_header_with_an_impossible_field_is_refused(int fieldOffset, int value)
    {
        var memory = FakeMemory.Loaded(Assembly, PreferredBase);
        memory.Write(PreferredBase + (ulong)(Headers.PEHeaderStartOffset + Headers.CoffHeader.SizeOfOptionalHeader + fieldOffset), BitConverter.GetBytes(value));

        Assert.Throws<InvalidDataException>(() => PeImageRebuilder.Rebuild(memory.Read, PreferredBase));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Headers_of_an_impossible_size_are_refused(int sizeOfHeaders)
    {
        var memory = FakeMemory.Loaded(Assembly, PreferredBase);
        memory.Write(PreferredBase + (ulong)(Headers.PEHeaderStartOffset + 60), BitConverter.GetBytes(sizeOfHeaders));

        Assert.Throws<InvalidDataException>(() => PeImageRebuilder.Rebuild(memory.Read, PreferredBase));
    }

    [Fact]
    public void A_relocation_block_longer_than_its_table_is_ignored()
    {
        ulong actualBase = PreferredBase + 0x100_0000;
        var memory = FakeMemory.Loaded(Assembly, actualBase);
        memory.Write(actualBase + (uint)Headers.PEHeader!.BaseRelocationTableDirectory.RelativeVirtualAddress + 4, BitConverter.GetBytes(int.MaxValue));

        var image = PeImageRebuilder.Rebuild(memory.Read, actualBase);

        Assert.Equal(Assembly.Length, image.File.Length);
    }

    [Fact]
    public void A_flat_image_is_detected_and_copied()
    {
        const ulong Base = 0x7f00_0000_0000;
        var memory = FakeMemory.Flat(Assembly, Base);

        var image = PeImageRebuilder.Rebuild(memory.Read, Base);

        Assert.Equal(ImageLayout.Flat, image.Layout);
        Assert.Equal(Assembly, image.File);
    }

    [Fact]
    public void A_flat_image_whose_bytes_at_the_CLI_headers_address_read_as_a_CLI_header_is_still_flat()
    {
        // Where a loaded image has its CLI header, a flat one has other bytes of the file, which can parse as a CLI
        // header too. Here they are one whose metadata is at that same address, as code can happen to read.
        const ulong Base = 0x7f00_0000_0000;
        byte[] file = [.. Assembly];
        int cliAddress = Headers.PEHeader!.CorHeaderTableDirectory.RelativeVirtualAddress;
        int cliSize = Headers.PEHeader.CorHeaderTableDirectory.Size;
        Assert.True(cliAddress + cliSize <= Headers.MetadataStartOffset || cliAddress >= Headers.MetadataStartOffset + Headers.MetadataSize);
        file.AsSpan(Headers.CorHeaderStartOffset, cliSize).CopyTo(file.AsSpan(cliAddress));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(cliAddress + 8), cliAddress);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(cliAddress + 12), cliSize);

        var image = PeImageRebuilder.Rebuild(FakeMemory.Flat(file, Base).Read, Base);

        Assert.Equal(ImageLayout.Flat, image.Layout);
        Assert.Equal(file, image.File);
    }

    [Fact]
    public void A_missing_page_becomes_zeros_and_is_counted_without_shifting_later_data()
    {
        SectionHeader text = Headers.SectionHeaders.First(s => s.Name == ".text");
        var memory = FakeMemory.Loaded(Assembly, PreferredBase);
        ulong missingPage = PreferredBase + (uint)text.VirtualAddress;
        memory.Remove(missingPage);

        var image = PeImageRebuilder.Rebuild(memory.Read, PreferredBase, ImageLayout.Loaded);

        Assert.Equal(1, image.PagesMissing);
        int start = text.PointerToRawData;
        Assert.All(image.File.AsSpan(start, 0x1000).ToArray(), b => Assert.Equal(0, b));
        Assert.Equal(Assembly.AsSpan(start + 0x1000).ToArray(), image.File.AsSpan(start + 0x1000).ToArray());
    }

    [Fact]
    public void An_image_is_whole_only_when_memory_holds_every_page_of_it()
    {
        const ulong Base = 0x7f00_0000_0000;
        (FakeMemory Memory, ulong Base)[] images = [(FakeMemory.Loaded(Assembly, PreferredBase), PreferredBase), (FakeMemory.Flat(Assembly, Base), Base)];
        Assert.All(images, static image =>
        {
            Assert.True(PeImageRebuilder.IsWhole(image.Memory.Read, image.Base));
            foreach (ulong page in image.Memory.Pages.ToArray())
            {
                byte[] removed = image.Memory.Remove(page);
                bool isWhole = PeImageRebuilder.IsWhole(image.Memory.Read, image.Base);
                image.Memory.Write(page, removed);

                Assert.False(isWhole, $"without the page at 0x{page:x}");
            }

            Assert.True(PeImageRebuilder.IsWhole(image.Memory.Read, image.Base));
        });
    }

    [Fact]
    public void Memory_that_holds_no_image_is_not_a_whole_one()
    {
        const ulong Base = 0x7f00_0000_0000;

        Assert.False(PeImageRebuilder.IsWhole(new FakeMemory().Read, Base));
        Assert.False(PeImageRebuilder.IsWhole(FakeMemory.Flat(new byte[0x2000], Base).Read, Base));
    }

    [Fact]
    public void A_loaded_image_lacks_the_signature_and_says_so()
    {
        byte[] signed = Signed(Assembly);
        var memory = FakeMemory.Loaded(signed, PreferredBase);

        var image = PeImageRebuilder.Rebuild(memory.Read, PreferredBase);

        Assert.True(image.SignatureOmitted);
        Assert.Equal(signed.AsSpan(0, Assembly.Length).ToArray(), image.File);
    }

    [Fact]
    public void A_flat_image_keeps_the_signature()
    {
        const ulong Base = 0x7f00_0000_0000;
        byte[] signed = Signed(Assembly);
        var memory = FakeMemory.Flat(signed, Base);

        var image = PeImageRebuilder.Rebuild(memory.Read, Base);

        Assert.False(image.SignatureOmitted);
        Assert.Equal(signed, image.File);
    }

    [Fact]
    public void A_flat_image_whose_signature_is_not_in_the_dump_is_rebuilt_without_it()
    {
        const ulong Base = 0x7f00_0000_0000;
        byte[] signed = Signed(Assembly);
        var memory = FakeMemory.Flat(signed, Base);
        memory.Remove((Base + (ulong)signed.Length - 1) & ~0xFFFUL);

        var image = PeImageRebuilder.Rebuild(memory.Read, Base);

        Assert.True(image.SignatureOmitted);
        Assert.Equal(0, image.PagesMissing);
        Assert.Equal(signed.AsSpan(0, Assembly.Length).ToArray(), image.File);
    }

    [Fact]
    public void An_image_without_its_header_page_is_refused()
    {
        var memory = FakeMemory.Loaded(Assembly, PreferredBase);
        memory.Remove(PreferredBase);

        Assert.Throws<InvalidDataException>(() => PeImageRebuilder.Rebuild(memory.Read, PreferredBase));
    }

    [Fact]
    public void The_CLI_header_is_read_from_a_loaded_or_a_flat_image()
    {
        const ulong Base = 0x7f00_0000_0000;
        int entryPoint = Headers.CorHeader!.EntryPointTokenOrRelativeVirtualAddress;

        CorHeader? loaded = PeImageRebuilder.ReadCorHeader(FakeMemory.Loaded(Assembly, PreferredBase).Read, PreferredBase);
        CorHeader? flat = PeImageRebuilder.ReadCorHeader(FakeMemory.Flat(Assembly, Base).Read, Base);

        Assert.Equal(entryPoint, loaded?.EntryPointTokenOrRelativeVirtualAddress);
        Assert.Equal(entryPoint, flat?.EntryPointTokenOrRelativeVirtualAddress);
    }

    [Fact]
    public void Bytes_of_a_flat_image_that_read_as_a_CLI_header_where_a_loaded_one_has_it_are_not_taken_for_it()
    {
        const ulong Base = 0x7f00_0000_0000;
        byte[] file = [.. Assembly];
        int cliAddress = Headers.PEHeader!.CorHeaderTableDirectory.RelativeVirtualAddress;
        int cliSize = Headers.PEHeader.CorHeaderTableDirectory.Size;
        file.AsSpan(Headers.CorHeaderStartOffset, cliSize).CopyTo(file.AsSpan(cliAddress));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(cliAddress + 8), cliAddress);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(cliAddress + 12), cliSize);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(cliAddress + 20), 0x0600_7FFF);

        CorHeader? cor = PeImageRebuilder.ReadCorHeader(FakeMemory.Flat(file, Base).Read, Base);

        Assert.Equal(Headers.CorHeader!.EntryPointTokenOrRelativeVirtualAddress, cor?.EntryPointTokenOrRelativeVirtualAddress);
    }

    [Fact]
    public void No_CLI_header_is_read_from_a_native_image_or_one_whose_CLI_header_or_metadata_the_dump_lacks()
    {
        byte[] native = [.. Assembly];
        BinaryPrimitives.WriteInt64LittleEndian(native.AsSpan(CliDirectoryOffset), 0);
        var withoutCli = FakeMemory.Loaded(Assembly, PreferredBase);
        withoutCli.Remove((PreferredBase + (uint)Headers.PEHeader!.CorHeaderTableDirectory.RelativeVirtualAddress) & ~0xFFFUL);
        var withoutMetadata = FakeMemory.Loaded(Assembly, PreferredBase);
        withoutMetadata.Remove((PreferredBase + (uint)Headers.CorHeader!.MetadataDirectory.RelativeVirtualAddress) & ~0xFFFUL);
        var withoutHeaders = FakeMemory.Loaded(Assembly, PreferredBase);
        withoutHeaders.Remove(PreferredBase);

        Assert.Null(PeImageRebuilder.ReadCorHeader(FakeMemory.Loaded(native, PreferredBase).Read, PreferredBase));
        Assert.Null(PeImageRebuilder.ReadCorHeader(withoutCli.Read, PreferredBase));
        Assert.Null(PeImageRebuilder.ReadCorHeader(withoutMetadata.Read, PreferredBase));
        Assert.Null(PeImageRebuilder.ReadCorHeader(withoutHeaders.Read, PreferredBase));
    }

    [Fact]
    public void The_portable_PDB_embedded_in_an_assembly_is_read_in_either_layout_and_none_from_one_that_embeds_none()
    {
        // xunit's assertion library embeds its PDB; this test assembly writes its own next to it.
        byte[] file = File.ReadAllBytes(typeof(Assert).Assembly.Location);
        using var reader = new PEReader(new MemoryStream(file));
        using MetadataReaderProvider expected = reader.ReadEmbeddedPortablePdbDebugDirectoryData(reader.ReadDebugDirectory().Single(e => e.Type == DebugDirectoryEntryType.EmbeddedPortablePdb));
        ulong preferredBase = reader.PEHeaders.PEHeader!.ImageBase;
        const ulong Base = 0x7f00_0000_0000;

        using MetadataReaderProvider? loaded = PeImageRebuilder.ReadEmbeddedPdb(FakeMemory.Loaded(file, preferredBase).Read, preferredBase);
        using MetadataReaderProvider? flat = PeImageRebuilder.ReadEmbeddedPdb(FakeMemory.Flat(file, Base).Read, Base);

        Assert.All([loaded, flat], provider =>
        {
            Assert.NotNull(provider);
            MetadataReader pdb = provider.GetMetadataReader();
            Assert.Equal(expected.GetMetadataReader().DebugMetadataHeader!.Id, pdb.DebugMetadataHeader!.Id);
            Assert.Equal(expected.GetMetadataReader().MethodDebugInformation.Count, pdb.MethodDebugInformation.Count);
        });
        Assert.Null(PeImageRebuilder.ReadEmbeddedPdb(FakeMemory.Loaded(Assembly, PreferredBase).Read, PreferredBase));
    }

    private static int NativeHeaderOffset =>
        ReadyToRunHeaders.TryGetDirectoryOffset(ReadyToRunHeaders.CorHeader!.ManagedNativeHeaderDirectory, out int offset) ? offset : throw new InvalidOperationException();

    private static int CliDirectoryOffset => Headers.PEHeaderStartOffset + (Headers.PEHeader!.Magic == PEMagic.PE32Plus ? 112 : 96) + (14 * 8);

    private static PEHeaders HeadersOf(byte[] file) => new PEReader(new MemoryStream(file)).PEHeaders;

    /// <summary>The rebuilt file ends where the sections end; a signed file goes on with its signature.</summary>
    private static void AssertSameFileUpToSignature(byte[] file, RebuiltImage image)
    {
        Assert.Equal(file.AsSpan(0, image.File.Length).ToArray(), image.File);
        Assert.Equal(file.Length > image.File.Length, image.SignatureOmitted);
    }

    /// <summary>Appends a certificate table, as signing does, and points the security directory at it.</summary>
    private static byte[] Signed(byte[] file)
    {
        int offset = (file.Length + 7) & ~7;
        const int Size = 0x2000;
        byte[] signed = new byte[offset + Size];
        file.CopyTo(signed, 0);
        signed.AsSpan(offset, Size).Fill(0xA5);
        int optionalHeader = BinaryPrimitives.ReadInt32LittleEndian(signed.AsSpan(0x3C)) + 24;
        int directories = optionalHeader + (Headers.PEHeader!.Magic == PEMagic.PE32Plus ? 112 : 96);
        BinaryPrimitives.WriteInt32LittleEndian(signed.AsSpan(directories + (4 * 8)), offset);
        BinaryPrimitives.WriteInt32LittleEndian(signed.AsSpan(directories + (4 * 8) + 4), Size);
        return signed;
    }

    /// <summary>Process memory made of 4 KB pages; a read stops at the first missing page.</summary>
    internal sealed class FakeMemory
    {
        private const int PageSize = 0x1000;
        private readonly Dictionary<ulong, byte[]> _pages = [];

        public static FakeMemory Flat(byte[] file, ulong imageBase)
        {
            var memory = new FakeMemory();
            memory.Write(imageBase, file);
            return memory;
        }

        public static FakeMemory Loaded(byte[] file, ulong imageBase)
        {
            var headers = new PEReader(new MemoryStream(file)).PEHeaders;
            var memory = new FakeMemory();
            memory.Write(imageBase, file.AsSpan(0, headers.PEHeader!.SizeOfHeaders));
            foreach (SectionHeader section in headers.SectionHeaders)
            {
                int length = Math.Min(section.SizeOfRawData, section.VirtualSize);
                memory.Write(imageBase + (uint)section.VirtualAddress, file.AsSpan(section.PointerToRawData, length));
            }

            return memory;
        }

        public int Read(ulong address, Span<byte> buffer)
        {
            int done = 0;
            while (done < buffer.Length)
            {
                ulong current = address + (ulong)done;
                if (!_pages.TryGetValue(current & ~(ulong)(PageSize - 1), out byte[]? page))
                {
                    break;
                }

                int offset = (int)(current % PageSize);
                int count = Math.Min(PageSize - offset, buffer.Length - done);
                page.AsSpan(offset, count).CopyTo(buffer[done..]);
                done += count;
            }

            return done;
        }

        public IEnumerable<ulong> Pages => _pages.Keys;

        public byte[] Remove(ulong page)
        {
            Assert.True(_pages.Remove(page, out byte[]? bytes));
            return bytes;
        }

        /// <summary>Does what the loader does when it maps the image away from its preferred base.</summary>
        public int ApplyRelocations(PEHeaders headers, ulong actualBase, ulong preferredBase)
        {
            DirectoryEntry directory = headers.PEHeader!.BaseRelocationTableDirectory;
            var table = new byte[directory.Size];
            Read(actualBase + (uint)directory.RelativeVirtualAddress, table);
            long delta = (long)(actualBase - preferredBase);
            int applied = 0;
            for (int block = 0; block + 8 <= table.Length;)
            {
                uint pageRva = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(block));
                int size = BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(block + 4));
                for (int entry = block + 8; entry + 2 <= block + size; entry += 2)
                {
                    ushort value = BinaryPrimitives.ReadUInt16LittleEndian(table.AsSpan(entry));
                    ulong slot = actualBase + pageRva + (uint)(value & 0xFFF);
                    var bytes = new byte[8];
                    switch (value >> 12)
                    {
                        case 3:
                            Read(slot, bytes.AsSpan(0, 4));
                            BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)(BinaryPrimitives.ReadUInt32LittleEndian(bytes) + delta));
                            Write(slot, bytes.AsSpan(0, 4));
                            applied++;
                            break;
                        case 10:
                            Read(slot, bytes);
                            BinaryPrimitives.WriteUInt64LittleEndian(bytes, (ulong)((long)BinaryPrimitives.ReadUInt64LittleEndian(bytes) + delta));
                            Write(slot, bytes);
                            applied++;
                            break;
                    }
                }

                block += Math.Max(size, 8);
            }

            return applied;
        }

        public void Write(ulong address, ReadOnlySpan<byte> data)
        {
            for (int done = 0; done < data.Length;)
            {
                ulong current = address + (ulong)done;
                ulong pageAddress = current & ~(ulong)(PageSize - 1);
                if (!_pages.TryGetValue(pageAddress, out byte[]? page))
                {
                    _pages[pageAddress] = page = new byte[PageSize];
                }

                int offset = (int)(current % PageSize);
                int count = Math.Min(PageSize - offset, data.Length - done);
                data.Slice(done, count).CopyTo(page.AsSpan(offset));
                done += count;
            }
        }
    }
}
