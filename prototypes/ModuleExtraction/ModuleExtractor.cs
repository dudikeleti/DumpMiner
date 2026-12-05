using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.ModuleExtraction;

public enum ImageLayoutKind { Unknown, Flat, Image }

public sealed record ModuleCandidate(
    string Name,
    string? Path,
    ulong ImageBase,
    ulong SizeHint,
    bool InNativeModuleList,
    bool InClrModuleList,
    ModuleLayout ClrLayout,
    ulong ClrModuleAddress = 0);

public sealed class ExtractionResult
{
    public required ModuleCandidate Module { get; init; }
    public byte[]? FileBytes { get; set; }
    public ImageLayoutKind LayoutUsed { get; set; }
    public string LayoutEvidence { get; set; } = "";
    public bool IsManaged { get; set; }
    public int PagesTotal { get; set; }
    public int PagesMissing { get; set; }
    public string? Error { get; set; }
    /// <summary>Base relocations undone (image layout only). -1 = not possible (header base already rewritten to the load address).</summary>
    public int RelocationsReverted { get; set; }
    public bool Ok => FileBytes != null && Error == null;
}

/// <summary>
/// Rebuilds on-disk PE files from the memory of a dump.
/// Reads through ClrMD's IDataReader, so it works on any dump format ClrMD understands
/// (Windows minidumps, Linux ELF cores, macOS cores) and does not need the DAC for native-listed modules.
/// Missing pages are zero-filled and counted instead of silently shifting later data.
/// </summary>
public sealed class ModuleExtractor
{
    private const int Page = 0x1000;
    private const long MaxImage = 1L << 31; // a PE image can't exceed 2 GB (SizeOfImage is u32, but loader caps lower)
    private readonly DataTarget _target;
    private readonly string? _dacPath;

    /// <summary>Modules the CLR knows that have no PE image (Reflection.Emit etc.). Reported, never extracted.</summary>
    public List<string> DynamicModules { get; } = new();

    public ModuleExtractor(DataTarget target, string? dacPath = null) { _target = target; _dacPath = dacPath; }

    /// <summary>Union of the OS module list and every CLR's module list, keyed by image base.</summary>
    public IReadOnlyList<ModuleCandidate> EnumerateCandidates(bool useClr = true)
    {
        var byBase = new Dictionary<ulong, ModuleCandidate>();
        foreach (var m in _target.EnumerateModules())
        {
            if (m.Kind != ModuleKind.PortableExecutable || m.ImageBase == 0) continue;
            byBase[m.ImageBase] = new ModuleCandidate(System.IO.Path.GetFileName(m.FileName), m.FileName, m.ImageBase,
                (ulong)Math.Max(0, m.ImageSize), true, false, ModuleLayout.Unknown);
        }

        if (useClr)
        {
            foreach (var clr in _target.ClrVersions)
            {
                ClrRuntime runtime;
                try { runtime = _dacPath != null ? clr.CreateRuntime(_dacPath, ignoreMismatch: true) : clr.CreateRuntime(); }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[warn] CLR {clr.Version}: cannot create runtime ({ex.GetType().Name}: {ex.Message}). Falling back to OS module list only.");
                    continue;
                }

                foreach (var cm in runtime.EnumerateModules())
                {
                    if (cm.IsDynamic || cm.ImageBase == 0)
                    {
                        DynamicModules.Add(cm.Name ?? cm.AssemblyName ?? $"dynamic@{cm.Address:x}");
                        continue;
                    }
                    var name = cm.Name ?? cm.AssemblyName ?? $"module_{cm.ImageBase:x}";
                    if (byBase.TryGetValue(cm.ImageBase, out var existing))
                        byBase[cm.ImageBase] = existing with { InClrModuleList = true, ClrLayout = cm.Layout, SizeHint = Math.Max(existing.SizeHint, cm.Size), ClrModuleAddress = cm.Address };
                    else
                        byBase[cm.ImageBase] = new ModuleCandidate(FileNameFromClrName(name), name, cm.ImageBase, cm.Size, false, true, cm.Layout, cm.Address);
                }
            }
        }

        return byBase.Values.OrderBy(m => m.ImageBase).ToList();
    }

    /// <summary>Desktop CLR names byte[]-loaded assemblies by display name ("X, Version=..., Culture=..."): reduce to X.dll.</summary>
    internal static string FileNameFromClrName(string name)
    {
        if (name.Contains(", Version=", StringComparison.Ordinal)) return name[..name.IndexOf(',')] + ".dll";
        return System.IO.Path.GetFileName(name);
    }

    public ExtractionResult Extract(ModuleCandidate module)
    {
        var r = new ExtractionResult { Module = module };
        try
        {
            ExtractCore(module, r);
        }
        catch (Exception ex)
        {
            r.FileBytes = null;
            r.Error = $"{ex.GetType().Name}: {ex.Message}";
        }
        return r;
    }

    private void ExtractCore(ModuleCandidate module, ExtractionResult r)
    {
        // 1. Headers. One page is enough for the DOS header + e_lfanew; read more if SizeOfHeaders says so.
        var head = ReadZeroFilled(module.ImageBase, Page, out _, out int headMissing);
        if (headMissing > 0) throw new InvalidDataException("PE header page is not in the dump");
        if (BinaryPrimitives.ReadUInt16LittleEndian(head) != 0x5A4D) throw new InvalidDataException("no MZ signature at image base");

        PEHeaders headers = ParseHeaders(module.ImageBase, head, out _);
        var opt = headers.PEHeader ?? throw new InvalidDataException("no optional header");
        r.IsManaged = headers.CorHeader != null;

        // 2. Layout: trust CLR when it knows; otherwise probe where the CLI metadata ('BSJB') actually is.
        (r.LayoutUsed, r.LayoutEvidence) = DecideLayout(module, headers);

        long fileSize = headers.SectionHeaders.Length == 0
            ? opt.SizeOfHeaders
            : headers.SectionHeaders.Max(s => (long)s.PointerToRawData + s.SizeOfRawData);
        fileSize = Math.Max(fileSize, opt.SizeOfHeaders);
        if (fileSize <= 0 || fileSize > MaxImage) throw new InvalidDataException($"implausible file size {fileSize}");

        byte[] file;
        if (r.LayoutUsed == ImageLayoutKind.Flat)
        {
            file = ReadZeroFilled(module.ImageBase, (int)fileSize, out int total, out int missing);
            r.PagesTotal = total; r.PagesMissing = missing;
        }
        else
        {
            file = new byte[fileSize];
            int total = 0, missing = 0;
            var hdr = ReadZeroFilled(module.ImageBase, (int)opt.SizeOfHeaders, out int t0, out int m0);
            total += t0; missing += m0;
            hdr.CopyTo(file, 0);
            foreach (var s in headers.SectionHeaders)
            {
                if (s.SizeOfRawData == 0) continue;
                // Copy only what the section actually occupies in memory; the rest of the raw data is file padding.
                int len = s.VirtualSize == 0 ? s.SizeOfRawData : Math.Min(s.SizeOfRawData, s.VirtualSize);
                if ((long)s.PointerToRawData + len > fileSize) throw new InvalidDataException($"section {s.Name} exceeds file");
                var data = ReadZeroFilled(module.ImageBase + (uint)s.VirtualAddress, len, out int t, out int m);
                total += t; missing += m;
                data.CopyTo(file, s.PointerToRawData);
            }
            r.PagesTotal = total; r.PagesMissing = missing;
            r.RelocationsReverted = RevertRelocations(file, headers, module.ImageBase);
        }

        r.FileBytes = file;
    }

    /// <summary>
    /// Parses headers through a zero-filled view of dump memory. Tries image layout first (COR header found by RVA),
    /// then flat layout (COR header found by file offset). PEHeaders throws if the COR header lands outside the view.
    /// </summary>
    private PEHeaders ParseHeaders(ulong imageBase, byte[] firstPage, out bool parsedAsImage)
    {
        int lfanew = BinaryPrimitives.ReadInt32LittleEndian(firstPage.AsSpan(0x3C));
        if (lfanew <= 0 || lfanew > Page - 0x200) throw new InvalidDataException("bad e_lfanew");
        uint sizeOfImage = BinaryPrimitives.ReadUInt32LittleEndian(firstPage.AsSpan(lfanew + 24 + 56));
        if (sizeOfImage == 0 || sizeOfImage > MaxImage) throw new InvalidDataException($"implausible SizeOfImage {sizeOfImage}");
        Exception? first = null;
        foreach (bool asImage in new[] { true, false })
        {
            try
            {
                using var view = new DumpMemoryStream(_target.DataReader, imageBase, sizeOfImage);
                var h = new PEHeaders(view, (int)sizeOfImage, isLoadedImage: asImage);
                parsedAsImage = asImage;
                return h;
            }
            catch (BadImageFormatException ex) { first ??= ex; }
        }
        throw first!;
    }

    private (ImageLayoutKind, string) DecideLayout(ModuleCandidate m, PEHeaders h)
    {
        if (m.ClrLayout == ModuleLayout.Flat) return (ImageLayoutKind.Flat, "clr:Flat");
        if (m.ClrLayout is ModuleLayout.Loaded or ModuleLayout.Mapped) return (ImageLayoutKind.Image, $"clr:{m.ClrLayout}");

        if (h.CorHeader != null)
        {
            int rva = h.CorHeader.MetadataDirectory.RelativeVirtualAddress;
            bool atRva = HasBsjb(m.ImageBase + (uint)rva);
            int off = RvaToFileOffset(h, rva);
            bool atFileOffset = off >= 0 && off != rva && HasBsjb(m.ImageBase + (uint)off);
            if (atRva && !atFileOffset) return (ImageLayoutKind.Image, "probe:BSJB@rva");
            if (atFileOffset && !atRva) return (ImageLayoutKind.Flat, "probe:BSJB@fileoffset");
            if (atRva) return (ImageLayoutKind.Image, "probe:ambiguous->image");
        }
        // OS loader lists are image-mapped by definition.
        return (ImageLayoutKind.Image, m.InNativeModuleList ? "os-module-list" : "default");
    }

    /// <summary>
    /// The loader patched every base-relocation target by (actualBase - preferredBase). Undo it so the file matches disk.
    /// Only possible when OptionalHeader.ImageBase still holds the preferred base. If the loader rewrote it
    /// (Windows does for relocated images), we can't know the delta and leave the bytes; metadata and IL are never relocated.
    /// </summary>
    private static int RevertRelocations(byte[] file, PEHeaders h, ulong actualBase)
    {
        ulong preferred = h.PEHeader!.ImageBase;
        if (preferred == actualBase) return 0;
        var dir = h.PEHeader.BaseRelocationTableDirectory;
        if (dir.Size == 0) return 0;
        int off = RvaToFileOffset(h, dir.RelativeVirtualAddress); // not TryGetDirectoryOffset: headers were parsed in image mode
        if (off < 0) return 0;
        long delta = (long)(actualBase - preferred);
        ulong lo = actualBase, hi = actualBase + (ulong)(uint)h.PEHeader.SizeOfImage;
        // Only revert slots the loader actually patched (value points into the loaded image). x64 loading of a PE32
        // IL-only image converts it to PE32+ and leaves the HIGHLOW reloc of the jmp [IAT] stub unapplied.
        int count = 0, end = Math.Min(file.Length, off + dir.Size);
        while (off + 8 <= end)
        {
            uint pageRva = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(off));
            int blockSize = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(off + 4));
            if (blockSize < 8) break;
            for (int e = off + 8; e + 2 <= off + blockSize && e + 2 <= end; e += 2)
            {
                ushort entry = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(e));
                int type = entry >> 12;
                if (type == 0) continue; // padding
                int rva = (int)pageRva + (entry & 0xFFF);
                int fo = RvaToFileOffset(h, rva);
                if (fo < 0) continue;
                if (type == 10 && fo + 8 <= file.Length)
                { var v = BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(fo)); if (v >= lo && v < hi) { BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(fo), (ulong)((long)v - delta)); count++; } }
                else if (type == 3 && fo + 4 <= file.Length)
                { var v = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(fo)); if (v >= lo && v < hi) { BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(fo), (uint)((long)v - delta)); count++; } }
            }
            off += blockSize;
        }
        return count;
    }

    private static int RvaToFileOffset(PEHeaders h, int rva)
    {
        foreach (var s in h.SectionHeaders)
            if (rva >= s.VirtualAddress && rva < s.VirtualAddress + Math.Max(s.VirtualSize, s.SizeOfRawData))
                return rva - s.VirtualAddress < s.SizeOfRawData ? s.PointerToRawData + rva - s.VirtualAddress : -1;
        return -1;
    }

    private bool HasBsjb(ulong addr)
    {
        Span<byte> b = stackalloc byte[4];
        return _target.DataReader.Read(addr, b) == 4 && BinaryPrimitives.ReadUInt32LittleEndian(b) == 0x424A5342;
    }

    /// <summary>Reads [addr, addr+len) page by page. Missing pages stay zero; nothing shifts.</summary>
    private byte[] ReadZeroFilled(ulong addr, int len, out int pagesTotal, out int pagesMissing)
    {
        var buf = new byte[len];
        pagesTotal = 0; pagesMissing = 0;
        int pos = 0;
        while (pos < len)
        {
            ulong cur = addr + (ulong)pos;
            int inPage = (int)(Page - (cur % Page));
            int chunk = Math.Min(inPage, len - pos);
            int read = _target.DataReader.Read(cur, buf.AsSpan(pos, chunk));
            pagesTotal++;
            if (read < chunk)
            {
                pagesMissing++;
                buf.AsSpan(pos + Math.Max(0, read), chunk - Math.Max(0, read)).Clear();
            }
            pos += chunk;
        }
        return buf;
    }
}

/// <summary>Read-only stream over [base, base+length) of dump memory; unreadable bytes read as zero.</summary>
internal sealed class DumpMemoryStream(IDataReader reader, ulong @base, long length) : Stream
{
    private long _pos;
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position { get => _pos; set => _pos = value; }
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        int n = (int)Math.Min(buffer.Length, Math.Max(0, length - _pos));
        if (n == 0) return 0;
        var dst = buffer[..n];
        int got = reader.Read(@base + (ulong)_pos, dst);
        if (got < n) dst[Math.Max(0, got)..].Clear(); // zero-fill; PEHeaders only needs headers + COR header
        _pos += n;
        return n;
    }
    public override long Seek(long offset, SeekOrigin origin) => _pos = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _pos + offset, _ => length + offset };
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
