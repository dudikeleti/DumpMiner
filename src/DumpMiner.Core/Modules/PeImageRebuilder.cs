// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Modules;

/// <summary>How a PE image is laid out in memory.</summary>
internal enum ImageLayout
{
    /// <summary>Mapped by the loader: each section at its virtual address.</summary>
    Loaded,

    /// <summary>The file's bytes as they are on disk, as for assemblies loaded from a byte array.</summary>
    Flat,
}

/// <summary>A PE file rebuilt from process memory.</summary>
/// <param name="File">The file's bytes; missing pages are zeros.</param>
/// <param name="Layout">The layout the image had in memory.</param>
/// <param name="PagesTotal">Pages read.</param>
/// <param name="PagesMissing">Pages the dump does not hold.</param>
/// <param name="TimeStamp">The PE header's <c>TimeDateStamp</c>.</param>
/// <param name="SizeOfImage">The PE header's <c>SizeOfImage</c>.</param>
/// <param name="SignatureOmitted">
/// Whether the file is signed but the rebuilt one lacks the signature: the loader never maps it, so only a flat image
/// holds it.
/// </param>
/// <param name="HasNativeCode">
/// Whether the image holds native code: it has no CLI header (a native DLL), is mixed-mode, or holds code compiled
/// ahead of time (NGen, ReadyToRun). A component of a composite ReadyToRun image has none: its code is in the
/// composite image. Null when the CLI header, or the header of the code compiled ahead of time, is not in the dump
/// or is not valid.
/// </param>
internal sealed record RebuiltImage(byte[] File, ImageLayout Layout, int PagesTotal, int PagesMissing, int TimeStamp, int SizeOfImage, bool SignatureOmitted, bool? HasNativeCode)
{
    /// <summary>
    /// Whether parts of the file hold values the process wrote: a loaded image's native code writes its data sections
    /// and import cells, while a flat image is a copy of the file that the runtime only reads. Null when
    /// <see cref="HasNativeCode"/> is.
    /// </summary>
    public bool? DataWrittenByProcess => Layout == ImageLayout.Flat ? false : HasNativeCode;
}

/// <summary>
/// Rebuilds the on-disk form of a PE file from process memory. Missing pages become zeros and are counted, so later
/// data never shifts.
/// </summary>
internal static class PeImageRebuilder
{
    internal const int PageSize = 0x1000;
    internal const int MaxImageSize = 1 << 30;
    private const int MaxHeaderOffset = PageSize - 0x200;
    private const ushort DosSignature = 0x5A4D; // "MZ"
    private const uint PESignature = 0x00004550; // "PE\0\0"
    internal const uint MetadataSignature = 0x424A5342; // "BSJB"
    internal const uint ReadyToRunSignature = 0x00525452; // "RTR"
    internal const uint ReadyToRunComponentFlag = 0x20;

    /// <summary>The layout of a module's image as the runtime records it; null when it does not.</summary>
    public static ImageLayout? LayoutOf(ModuleLayout layout) =>
        (layout & (ModuleLayout.Loaded | ModuleLayout.Mapped)) != 0 ? ImageLayout.Loaded
        : (layout & ModuleLayout.Flat) != 0 ? ImageLayout.Flat
        : null;

    /// <summary>Rebuilds the PE file loaded at <paramref name="imageBase"/>.</summary>
    /// <param name="read">Reads process memory.</param>
    /// <param name="imageBase">Address of the image's DOS header.</param>
    /// <param name="layout">The layout when the runtime knows it; otherwise it is detected.</param>
    /// <exception cref="InvalidDataException">The headers are missing or are not a PE file's.</exception>
    public static RebuiltImage Rebuild(ReadMemory read, ulong imageBase, ImageLayout? layout = null)
    {
        byte[] firstPage = FirstPage(read, imageBase);
        (PEHeaders headers, ImageLayout used) = ReadHeaders(read, imageBase, firstPage, layout);
        PEHeader pe = headers.PEHeader!;

        long fileSize = Math.Max(pe.SizeOfHeaders, headers.SectionHeaders.Select(s => (long)s.PointerToRawData + s.SizeOfRawData).DefaultIfEmpty(0).Max());
        if (fileSize > MaxImageSize)
        {
            throw new InvalidDataException($"The image claims an implausible file size of {fileSize} bytes.");
        }

        // The certificate table's address is a file offset, past the sections.
        DirectoryEntry certificates = pe.CertificateTableDirectory;
        long signedSize = certificates.Size > 0 ? (long)(uint)certificates.RelativeVirtualAddress + certificates.Size : 0;

        byte[] file;
        int pagesTotal, pagesMissing;
        if (used == ImageLayout.Flat)
        {
            // A flat image holds the signature only when its mapping covers the whole file, and a dump may omit those pages.
            bool mayHoldSignature = signedSize > fileSize && signedSize <= MaxImageSize;
            file = new byte[mayHoldSignature ? signedSize : fileSize];
            (pagesTotal, pagesMissing) = ReadZeroFilled(read, imageBase, file.AsSpan(0, (int)fileSize));
            if (mayHoldSignature)
            {
                if (read(imageBase + (ulong)fileSize, file.AsSpan((int)fileSize)) == signedSize - fileSize)
                {
                    fileSize = signedSize;
                }
                else
                {
                    Array.Resize(ref file, (int)fileSize);
                }
            }
        }
        else
        {
            file = new byte[fileSize];
            (pagesTotal, pagesMissing) = ReadZeroFilled(read, imageBase, file.AsSpan(0, pe.SizeOfHeaders));
            foreach (SectionHeader section in headers.SectionHeaders.Where(s => s.SizeOfRawData > 0))
            {
                var (total, absent) = ReadZeroFilled(read, imageBase + (uint)section.VirtualAddress, file.AsSpan(section.PointerToRawData, LoadedLength(section)));
                pagesTotal += total;
                pagesMissing += absent;
            }

            RevertRelocations(file, headers, imageBase);
        }

        return new RebuiltImage(file, used, pagesTotal, pagesMissing, headers.CoffHeader.TimeDateStamp, pe.SizeOfImage, SignatureOmitted: signedSize > fileSize, HasNativeCode(read, imageBase, used, headers, firstPage));
    }

    /// <summary>
    /// Whether memory holds the whole image at <paramref name="imageBase"/>, so that <see cref="Rebuild"/> would miss no
    /// page of it: tells by the end of each page, without reading the image. False too when it has no valid headers.
    /// </summary>
    /// <param name="read">Reads process memory.</param>
    /// <param name="imageBase">Address of the image's DOS header.</param>
    /// <param name="layout">The layout when the runtime knows it; otherwise it is detected.</param>
    public static bool IsWhole(ReadMemory read, ulong imageBase, ImageLayout? layout = null)
    {
        PEHeaders headers;
        ImageLayout used;
        try
        {
            (headers, used) = ReadHeaders(read, imageBase, layout);
        }
        catch (InvalidDataException)
        {
            return false;
        }

        return Holds(0, headers.PEHeader!.SizeOfHeaders) && headers.SectionHeaders.Where(static s => s.SizeOfRawData > 0).All(s => used == ImageLayout.Flat
            ? Holds(s.PointerToRawData, s.SizeOfRawData)
            : Holds(s.VirtualAddress, LoadedLength(s)));

        bool Holds(int start, int length)
        {
            Span<byte> last = stackalloc byte[1];
            ulong end = imageBase + (uint)start + (uint)length;
            for (ulong current = imageBase + (uint)start; current < end; current = Math.Min(end, (current / PageSize * PageSize) + PageSize))
            {
                ulong pageEnd = Math.Min(end, (current / PageSize * PageSize) + PageSize);
                if (read(pageEnd - 1, last) != 1)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>The headers of the PE image at <paramref name="imageBase"/> and its layout, as <see cref="Rebuild"/> reads them.</summary>
    /// <param name="read">Reads process memory.</param>
    /// <param name="imageBase">Address of the image's DOS header.</param>
    /// <param name="layout">The layout when the runtime knows it; otherwise it is detected.</param>
    /// <exception cref="InvalidDataException">The headers are missing or are not a PE file's.</exception>
    public static (PEHeaders Headers, ImageLayout Layout) ReadHeaders(ReadMemory read, ulong imageBase, ImageLayout? layout = null) =>
        ReadHeaders(read, imageBase, FirstPage(read, imageBase), layout);

    private static (PEHeaders Headers, ImageLayout Layout) ReadHeaders(ReadMemory read, ulong imageBase, byte[] firstPage, ImageLayout? layout)
    {
        PEHeaders headers = ParseHeaders(read, imageBase, firstPage);
        _ = headers.PEHeader ?? throw new InvalidDataException("The image has no optional header.");
        ValidateLayout(headers);
        return (headers, layout ?? DetectLayout(read, imageBase, headers));
    }

    /// <summary>The page with the image's DOS and PE headers.</summary>
    /// <exception cref="InvalidDataException">The dump lacks it, or it has no MZ signature.</exception>
    private static byte[] FirstPage(ReadMemory read, ulong imageBase)
    {
        byte[] firstPage = new byte[PageSize];
        if (ReadZeroFilled(read, imageBase, firstPage).PagesMissing > 0)
        {
            throw new InvalidDataException("The page with the PE headers is not in the dump.");
        }

        return BinaryPrimitives.ReadUInt16LittleEndian(firstPage) == DosSignature
            ? firstPage
            : throw new InvalidDataException("There is no MZ signature at the image base.");
    }

    /// <summary>
    /// The CLI header of the .NET assembly loaded at <paramref name="imageBase"/>, in either layout; null when the image
    /// is not one, or the dump lacks its headers or the metadata they point to. Only a parse that finds the metadata
    /// signature where its CLI header says counts, so bytes of the other layout are never read as a CLI header.
    /// </summary>
    public static CorHeader? ReadCorHeader(ReadMemory read, ulong imageBase) =>
        ReadAssembly(read, imageBase, (headers, _, _) => headers.CorHeader);

    /// <summary>
    /// The portable PDB embedded in the .NET assembly loaded at <paramref name="imageBase"/>; null when it has none, or
    /// the dump lacks the image's headers or the PDB's compressed bytes. The caller disposes it.
    /// </summary>
    public static MetadataReaderProvider? ReadEmbeddedPdb(ReadMemory read, ulong imageBase) =>
        ReadAssembly(read, imageBase, (_, image, loaded) =>
        {
            using var pe = new PEReader(image, loaded ? PEStreamOptions.IsLoadedImage : PEStreamOptions.Default);
            return pe.ReadDebugDirectory().FirstOrDefault(e => e.Type == DebugDirectoryEntryType.EmbeddedPortablePdb) is { DataSize: > 0 } entry
                ? pe.ReadEmbeddedPortablePdbDebugDirectoryData(entry)
                : null;
        });

    // Parses the headers of the assembly at imageBase in the layout where its CLI header points to metadata, then reads
    // from them or from a stream of the image in that layout; null when no layout fits.
    private static T? ReadAssembly<T>(ReadMemory read, ulong imageBase, Func<PEHeaders, Stream, bool, T?> use)
        where T : class
    {
        byte[] firstPage = new byte[PageSize];
        if (!HasPEHeader(read, imageBase) || ReadZeroFilled(read, imageBase, firstPage).PagesMissing > 0)
        {
            return null;
        }

        uint sizeOfImage = BinaryPrimitives.ReadUInt32LittleEndian(firstPage.AsSpan(BinaryPrimitives.ReadInt32LittleEndian(firstPage.AsSpan(0x3C)) + 24 + 56));
        if (sizeOfImage is 0 or > MaxImageSize)
        {
            return null;
        }

        foreach (bool loaded in (ReadOnlySpan<bool>)[true, false])
        {
            try
            {
                PEHeaders headers;
                using (var view = new MemoryView(read, imageBase, sizeOfImage, firstPage))
                {
                    headers = new PEHeaders(view, (int)sizeOfImage, isLoadedImage: loaded);
                }

                if (headers.CorHeader is not null && HasMetadataSignature(read, imageBase + (uint)headers.MetadataStartOffset))
                {
                    using var image = new MemoryView(read, imageBase, sizeOfImage, firstPage);
                    return use(headers, image, loaded);
                }
            }
            catch (BadImageFormatException)
            {
            }
        }

        return null;
    }

    /// <summary>Returns whether <paramref name="imageBase"/> holds DOS and PE headers that <see cref="Rebuild"/> can find.</summary>
    public static bool HasPEHeader(ReadMemory read, ulong imageBase)
    {
        Span<byte> dosHeader = stackalloc byte[0x40];
        Span<byte> signature = stackalloc byte[4];
        return read(imageBase, dosHeader) == dosHeader.Length
            && BinaryPrimitives.ReadUInt16LittleEndian(dosHeader) == DosSignature
            && BinaryPrimitives.ReadInt32LittleEndian(dosHeader[0x3C..]) is > 0 and <= MaxHeaderOffset and var lfanew
            && read(imageBase + (uint)lfanew, signature) == signature.Length
            && BinaryPrimitives.ReadUInt32LittleEndian(signature) == PESignature;
    }

    /// <summary>The machine in the PE header of the image at <paramref name="imageBase"/>; null when the dump lacks the header.</summary>
    public static ushort? ReadMachine(ReadMemory read, ulong imageBase)
    {
        Span<byte> offset = stackalloc byte[4];
        Span<byte> machine = stackalloc byte[2];
        return HasPEHeader(read, imageBase)
            && read(imageBase + 0x3C, offset) == offset.Length
            && read(imageBase + BinaryPrimitives.ReadUInt32LittleEndian(offset) + 4, machine) == machine.Length
                ? BinaryPrimitives.ReadUInt16LittleEndian(machine)
                : null;
    }

    /// <summary>
    /// Parses the headers through a zero-filled view of memory, as a loaded image first and then as a flat file:
    /// <see cref="PEHeaders"/> finds the CLI header by virtual address in one and by file offset in the other. A flat
    /// image holds other bytes of the file at the CLI header's virtual address, which can parse as a CLI header too, so
    /// a parse that finds the metadata signature where its CLI header says comes first. When the dump lacks the page
    /// with the CLI header, the headers are parsed without it.
    /// </summary>
    private static PEHeaders ParseHeaders(ReadMemory read, ulong imageBase, byte[] firstPage)
    {
        int lfanew = BinaryPrimitives.ReadInt32LittleEndian(firstPage.AsSpan(0x3C));
        if (lfanew is <= 0 or > MaxHeaderOffset)
        {
            throw new InvalidDataException("The DOS header points outside the first page.");
        }

        uint sizeOfImage = BinaryPrimitives.ReadUInt32LittleEndian(firstPage.AsSpan(lfanew + 24 + 56));
        if (sizeOfImage == 0 || sizeOfImage > MaxImageSize)
        {
            throw new InvalidDataException($"The image claims an implausible size of {sizeOfImage} bytes.");
        }

        BadImageFormatException? failure = null;
        PEHeaders? parsed = null;
        foreach (bool loaded in (ReadOnlySpan<bool>)[true, false])
        {
            try
            {
                using var view = new MemoryView(read, imageBase, sizeOfImage, firstPage);
                var headers = new PEHeaders(view, (int)sizeOfImage, isLoadedImage: loaded);
                if (headers.CorHeader is null || HasMetadataSignature(read, imageBase + (uint)headers.MetadataStartOffset))
                {
                    return headers;
                }

                parsed ??= headers;
            }
            catch (BadImageFormatException ex)
            {
                failure ??= ex;
            }
        }

        if (parsed is not null)
        {
            return parsed;
        }

        int cliDirectory = CliDirectoryOffset(firstPage);
        if (cliDirectory + 8 <= PageSize && BinaryPrimitives.ReadUInt64LittleEndian(firstPage.AsSpan(cliDirectory)) != 0)
        {
            byte[] withoutCli = [.. firstPage];
            withoutCli.AsSpan(cliDirectory, 8).Clear();
            try
            {
                using var view = new MemoryView(read, imageBase, sizeOfImage, withoutCli);
                return new PEHeaders(view, (int)sizeOfImage, isLoadedImage: true);
            }
            catch (BadImageFormatException)
            {
            }
        }

        throw new InvalidDataException("The image headers are not valid.", failure);
    }

    /// <summary>Where the CLI header's data directory entry is in the first page, whose DOS header was checked.</summary>
    private static int CliDirectoryOffset(ReadOnlySpan<byte> firstPage)
    {
        // The magic tells PE32 from PE32+, whose data directories start 16 bytes later.
        int optionalHeader = BinaryPrimitives.ReadInt32LittleEndian(firstPage[0x3C..]) + 24;
        return optionalHeader + (BinaryPrimitives.ReadUInt16LittleEndian(firstPage[optionalHeader..]) == 0x20B ? 112 : 96) + (14 * 8);
    }

    /// <summary>
    /// Tells native code from the CLI header and, for code compiled ahead of time, from the header that the CLI header's
    /// managed native header entry points to. <paramref name="firstPage"/> tells an image without a CLI header from one
    /// whose CLI header <see cref="ParseHeaders"/> could not read and so parsed as if it had none.
    /// </summary>
    private static bool? HasNativeCode(ReadMemory read, ulong imageBase, ImageLayout layout, PEHeaders headers, byte[] firstPage)
    {
        if (BinaryPrimitives.ReadUInt64LittleEndian(firstPage.AsSpan(CliDirectoryOffset(firstPage))) == 0)
        {
            return true;
        }

        if (headers.CorHeader is not { } cor)
        {
            return null;
        }

        DirectoryEntry native = cor.ManagedNativeHeaderDirectory;
        if (native.Size == 0)
        {
            return !cor.Flags.HasFlag(CorFlags.ILOnly);
        }

        // A ReadyToRun header starts with its signature, two version numbers and its flags; an NGen header has no signature.
        Span<byte> nativeHeader = stackalloc byte[12];
        int offset = layout == ImageLayout.Loaded ? native.RelativeVirtualAddress : RvaToFileOffset(headers, native.RelativeVirtualAddress);
        if (offset < 0 || read(imageBase + (uint)offset, nativeHeader) < nativeHeader.Length)
        {
            return null;
        }

        return BinaryPrimitives.ReadUInt32LittleEndian(nativeHeader) != ReadyToRunSignature
            || (BinaryPrimitives.ReadUInt32LittleEndian(nativeHeader[8..]) & ReadyToRunComponentFlag) == 0;
    }

    /// <summary>
    /// Rejects header fields that a damaged dump can hold and that would make offsets negative or allocations huge;
    /// <see cref="PEHeaders"/> does not check them.
    /// </summary>
    private static void ValidateLayout(PEHeaders headers)
    {
        PEHeader pe = headers.PEHeader!;
        if (pe.SizeOfHeaders is <= 0 or > MaxImageSize)
        {
            throw new InvalidDataException($"The image claims headers of {pe.SizeOfHeaders} bytes.");
        }

        foreach (SectionHeader section in headers.SectionHeaders)
        {
            if (section.VirtualAddress < 0 || section.VirtualSize < 0 || section.PointerToRawData < 0 || section.SizeOfRawData < 0
                || (long)section.VirtualAddress + Math.Max(section.VirtualSize, section.SizeOfRawData) > MaxImageSize)
            {
                throw new InvalidDataException($"Section {section.Name} has a negative or implausible size or position.");
            }
        }
    }

    /// <summary>Finds where the metadata signature is: at its virtual address in a loaded image, at its file offset in a flat one.</summary>
    private static ImageLayout DetectLayout(ReadMemory read, ulong imageBase, PEHeaders headers)
    {
        if (headers.CorHeader is null)
        {
            return ImageLayout.Loaded;
        }

        int rva = headers.CorHeader.MetadataDirectory.RelativeVirtualAddress;
        int offset = RvaToFileOffset(headers, rva);
        bool atRva = HasMetadataSignature(read, imageBase + (uint)rva);
        bool atOffset = offset >= 0 && offset != rva && HasMetadataSignature(read, imageBase + (uint)offset);
        return atOffset && !atRva ? ImageLayout.Flat : ImageLayout.Loaded;
    }

    /// <summary>
    /// Undoes the loader's base relocations so the file matches the one on disk. That needs the preferred base, which
    /// is lost when the loader rewrote it in the header (Windows does for relocated images); metadata and IL are never
    /// relocated either way. Only slots that point into the image are reverted: a 64-bit process that loads a 32-bit
    /// IL-only image leaves the relocation of its entry stub unapplied.
    /// </summary>
    private static void RevertRelocations(byte[] file, PEHeaders headers, ulong actualBase)
    {
        PEHeader pe = headers.PEHeader!;
        ulong preferred = pe.ImageBase;
        DirectoryEntry directory = pe.BaseRelocationTableDirectory;
        int offset = RvaToFileOffset(headers, directory.RelativeVirtualAddress);
        if (preferred == actualBase || directory.Size <= 0 || offset < 0)
        {
            return;
        }

        long delta = (long)(actualBase - preferred);
        ulong low = actualBase;
        ulong high = actualBase + (uint)pe.SizeOfImage;
        int end = (int)Math.Min(file.Length, (long)offset + directory.Size);
        while (offset + 8 <= end)
        {
            uint pageRva = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(offset));
            int blockSize = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(offset + 4));
            if (blockSize < 8 || blockSize > end - offset)
            {
                break;
            }

            for (int entryOffset = offset + 8; entryOffset + 2 <= Math.Min(offset + blockSize, end); entryOffset += 2)
            {
                ushort entry = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(entryOffset));
                int target = RvaToFileOffset(headers, (int)pageRva + (entry & 0xFFF));
                if (target < 0)
                {
                    continue;
                }

                switch (entry >> 12)
                {
                    case 10 when target + 8 <= file.Length:
                        ulong value64 = BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(target));
                        if (value64 >= low && value64 < high)
                        {
                            BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(target), (ulong)((long)value64 - delta));
                        }

                        break;
                    case 3 when target + 4 <= file.Length:
                        uint value32 = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(target));
                        if (value32 >= low && value32 < high)
                        {
                            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(target), (uint)((long)value32 - delta));
                        }

                        break;
                }
            }

            offset += blockSize;
        }
    }

    /// <summary>The file offset of <paramref name="rva"/>, in a section's raw data; -1 when no section holds it on disk.</summary>
    internal static int RvaToFileOffset(PEHeaders headers, int rva)
    {
        foreach (SectionHeader section in headers.SectionHeaders)
        {
            if (rva >= section.VirtualAddress && rva < (long)section.VirtualAddress + Math.Max(section.VirtualSize, section.SizeOfRawData))
            {
                return rva - section.VirtualAddress < section.SizeOfRawData ? section.PointerToRawData + rva - section.VirtualAddress : -1;
            }
        }

        return -1;
    }

    private static bool HasMetadataSignature(ReadMemory read, ulong address)
    {
        Span<byte> signature = stackalloc byte[4];
        return read(address, signature) == 4 && BinaryPrimitives.ReadUInt32LittleEndian(signature) == MetadataSignature;
    }

    // Only what the section occupies in memory; the rest of its raw data is file padding.
    private static int LoadedLength(SectionHeader section) =>
        section.VirtualSize == 0 ? section.SizeOfRawData : Math.Min(section.SizeOfRawData, section.VirtualSize);

    /// <summary>Fills <paramref name="data"/> page by page; missing pages stay zero.</summary>
    private static (int PagesTotal, int PagesMissing) ReadZeroFilled(ReadMemory read, ulong address, Span<byte> data)
    {
        int pagesTotal = 0, pagesMissing = 0;
        for (int position = 0; position < data.Length;)
        {
            ulong current = address + (ulong)position;
            int chunk = Math.Min(PageSize - (int)(current % PageSize), data.Length - position);
            int got = Math.Max(0, read(current, data.Slice(position, chunk)));
            pagesTotal++;
            if (got < chunk)
            {
                pagesMissing++;
                data.Slice(position + got, chunk - got).Clear();
            }

            position += chunk;
        }

        return (pagesTotal, pagesMissing);
    }

    /// <summary>A read-only stream over memory in which unreadable bytes read as zero, with the first page given.</summary>
    private sealed class MemoryView(ReadMemory read, ulong start, long length, byte[] firstPage) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            int count = (int)Math.Min(buffer.Length, Math.Max(0, length - Position));
            if (count == 0)
            {
                return 0;
            }

            Span<byte> target = buffer[..count];
            if (Position < firstPage.Length)
            {
                int fromPage = (int)Math.Min(count, firstPage.Length - Position);
                firstPage.AsSpan((int)Position, fromPage).CopyTo(target);
                Position += fromPage;
                return fromPage;
            }

            int got = Math.Max(0, read(start + (ulong)Position, target));
            target[got..].Clear();
            Position += count;
            return count;
        }

        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            _ => length + offset,
        };

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
