// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using DumpMiner.Modules;

namespace DumpMiner.Tests.Modules;

public sealed class PeImageRebuilderTests
{
    private static readonly byte[] Assembly = File.ReadAllBytes(typeof(PeImageRebuilderTests).Assembly.Location);
    private static readonly PEHeaders Headers = new PEReader(new MemoryStream(Assembly)).PEHeaders;
    private static readonly ulong PreferredBase = Headers.PEHeader!.ImageBase;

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
    private sealed class FakeMemory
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

        public void Remove(ulong page) => Assert.True(_pages.Remove(page));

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
