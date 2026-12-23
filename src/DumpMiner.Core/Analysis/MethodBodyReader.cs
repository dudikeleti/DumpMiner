// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Reads a method's IL body and its module's metadata from the dump, or, for what the dump lacks, from the same build
/// of the module found as module extraction finds it.
/// </summary>
internal static class MethodBodyReader
{
    private const int TinyHeaderSize = 1;
    private const int FatHeaderSize = 12;
    private const byte TinyFormat = 0x2;
    private const ushort FatFormat = 0x3;
    private const ushort MoreSections = 0x8;
    private const byte FatSection = 0x40;
    private const byte MoreSectionsFollow = 0x80;
    private const int MaxBodyBytes = 1 << 24;
    private const int MaxSections = 64;

    public const string RuntimeMade =
        "The runtime made this method, as it makes IL stubs for calls between managed and native code: its IL uses tokens of the runtime's own, not of its module's metadata, so it is not read.";

    public const string Generated = "The method was generated while the program ran, so no module defines its IL.";

    /// <summary>
    /// The IL the runtime compiles the method from: what a profiler gave it while the process ran, when one replaced the
    /// method's body or made a ReJIT version of it, else the IL its module defines.
    /// </summary>
    public static (MethodIL? IL, string? Note) Read(DumpSession session, ClrMethod method)
    {
        (MethodIL? il, string? note, _) = ReadWithBody(session, method);
        return (il, note);
    }

    /// <summary>
    /// As <see cref="Read"/>, with the method body's bytes as stored, header to its last section, for checks the
    /// decoded IL cannot carry; the bytes are there when the IL could not be decoded from them too, and null when they
    /// were not read.
    /// </summary>
    internal static (MethodIL? IL, string? Note, byte[]? Body) ReadWithBody(DumpSession session, ClrMethod method)
    {
        if ((method.MetadataToken & 0xFFFFFF) == 0 || method.MethodDesc == 0)
        {
            return ReadModule(session, method);
        }

        if (session.Dac is not { } dac)
        {
            return Unconfirmed(ReadModule(session, method), $"Whether a profiler replaced this IL is not known: {Sentence(session.DacFailure ?? "the runtime's data access library could not be loaded.")}");
        }

        DacRuntimeIL? runtime = dac.RuntimeIL(method.MethodDesc, out string? failure);
        if (failure is not null)
        {
            return Unconfirmed(ReadModule(session, method), $"Whether a profiler replaced this IL is not known: {Sentence(failure)}");
        }

        if (runtime is null)
        {
            return ReadModule(session, method);
        }

        if (runtime.HeaderAddress == 0)
        {
            // A ReJIT version a profiler gave no IL of its own compiles from the module's.
            (MethodIL? moduleIL, string? note, byte[]? bytes) = ReadModule(session, method);
            string own = string.Create(CultureInfo.InvariantCulture, $"The profiler gave ReJIT version {runtime.RejitId} no IL of its own, so the runtime compiles it from the IL the module defines.");
            return (moduleIL is null ? null : moduleIL with { Origin = MethodILOrigin.Rejit, OriginNote = own, RejitId = runtime.RejitId }, note, bytes);
        }

        (MethodILOrigin origin, string who, string? originNote) = runtime.Origin switch
        {
            // The runtime keeps the IL of a module emitted with Reflection.Emit in the table it keeps profilers' bodies in.
            DacILOrigin.Profiler when method.Type.Module.IsDynamic => (MethodILOrigin.Module, "The program emitted the method while it ran", EmittedNote),
            DacILOrigin.Profiler => (MethodILOrigin.Profiler, "A profiler replaced the method's body with SetILFunctionBody", null),
            _ => (MethodILOrigin.Rejit, $"A profiler made ReJIT version {runtime.RejitId} of the method", null),
        };
        byte[]? body = ReadBodyAt(session.ReadWithImages, runtime.HeaderAddress, out string? unread);
        if (body is null)
        {
            return (null, $"{who}, and the dump lacks that IL at {Hex.Address(runtime.HeaderAddress)}: {unread}", null);
        }

        if (Parse(body) is not { } parts)
        {
            return (null, $"{who}, and the bytes at {Hex.Address(runtime.HeaderAddress)} are not a valid method body, so its IL is not decoded; the verification says what is wrong with them.", body);
        }

        var sources = new ModuleSources(session, method.Type.Module);
        (MetadataReaderProvider Provider, ModuleFileSource Source)? metadata = NamesOf(session, sources, method.Type.Module, out MetadataChange? change, out string? metadataNote);
        try
        {
            ulong code = runtime.HeaderAddress + (ulong)(parts.Layout.Header.Bytes.Length / 2);
            MethodIL il = Describe(parts, code, ModuleFileSource.Dump, metadata, method.MetadataToken) with
            {
                Origin = origin,
                OriginNote = originNote,
                RejitId = runtime.RejitId,
                MetadataChange = change,
                MetadataNote = MetadataNoteOf(change, metadataNote),
            };
            return (il, null, body);
        }
        finally
        {
            metadata?.Provider.Dispose();
        }
    }

    /// <summary>What the origin of the IL of a method of a module emitted while the program ran leaves open.</summary>
    internal const string EmittedNote =
        "The program emitted this module while it ran (Reflection.Emit). The runtime keeps its methods' IL where it keeps a body a profiler gives with SetILFunctionBody, so such a body would read the same.";

    private static (MethodIL? IL, string? Note, byte[]? Body) Unconfirmed((MethodIL? IL, string? Note, byte[]? Body) read, string why) =>
        read.IL is null ? read : (read.IL with { Origin = null, OriginNote = why }, read.Note, read.Body);

    internal static string Sentence(string text) =>
        text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..].TrimEnd('.') + ".";

    /// <summary>
    /// The IL the method's module defines, read from the dump, or, for what the dump lacks, from the same build of the
    /// module found as module extraction finds it; with the body's bytes when they were read.
    /// </summary>
    internal static (MethodIL? IL, string? Note, byte[]? Body) ReadModule(DumpSession session, ClrMethod method)
    {
        ILInfo? info = method.GetILInfo() is { Address: not 0 } found ? found : null;
        int rid = method.MetadataToken & 0xFFFFFF;
        if (rid == 0)
        {
            return (null, info is null ? Generated : RuntimeMade, null);
        }

        var sources = new ModuleSources(session, method.Type.Module);
        (MetadataReaderProvider Provider, ModuleFileSource Source)? metadata = NamesOf(session, sources, method.Type.Module, out MetadataChange? change, out string? metadataNote);
        string? why = MetadataNoteOf(change, metadataNote);
        try
        {
            if (info is null)
            {
                // The runtime reads a method's IL from its module's image, so the dump lacks it when it lacks that image,
                // as heap dumps can, and ClrMD gives nothing: the metadata says whether there is IL and where it is.
                (MethodIL? fromFile, string? note, byte[]? bytes) = FromMetadata(sources, metadata, method.Type.Module, method.MetadataToken);
                return (fromFile is null ? null : fromFile with { MetadataChange = change, MetadataNote = why }, note, bytes);
            }

            if (ReadFromDump(session.Target.DataReader.Read, info) is { } bytesFromDump && Parse(bytesFromDump) is { } fromDump)
            {
                return (Describe(fromDump, info.Address, ModuleFileSource.Dump, metadata, method.MetadataToken) with { MetadataChange = change, MetadataNote = why }, null, bytesFromDump);
            }

            if (sources.File() is not { } file)
            {
                return (null, $"The dump lacks the method's IL, and {sources.FileNote}", null);
            }

            using var pe = new PEReader(File.OpenRead(file.Path));
            int rva = pe.GetMetadataReader().GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(rid)).RelativeVirtualAddress;
            if (rva == 0)
            {
                return (null, "The same build of the module, found outside the dump, has no IL for this method.", null);
            }

            (BodyParts parts, byte[] stored) = BodyParts.WithBytes(pe, rva);
            return (Describe(parts, info.Address, file.Source, metadata, method.MetadataToken) with { MetadataChange = change, MetadataNote = why }, null, stored);
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
        {
            return (null, $"The method's IL could not be read: {ex.Message}", null);
        }
        finally
        {
            metadata?.Provider.Dispose();
        }
    }

    /// <summary>
    /// The metadata to name tokens with: what the runtime keeps of the module when it changed it while the process ran,
    /// as a profiler that defined references for the IL it wrote changes it, else the module's own.
    /// </summary>
    internal static (MetadataReaderProvider Provider, ModuleFileSource Source)? NamesOf(DumpSession session, ModuleSources sources, ClrModule module, out MetadataChange? change) =>
        NamesOf(session, sources, module, out change, out _);

    /// <summary>
    /// As <see cref="NamesOf(DumpSession, ModuleSources, ClrModule, out MetadataChange?)"/>, with why the changed
    /// metadata could not be read, or why whether it changed is not known; null otherwise.
    /// </summary>
    internal static (MetadataReaderProvider Provider, ModuleFileSource Source)? NamesOf(DumpSession session, ModuleSources sources, ClrModule module, out MetadataChange? change, out string? note)
    {
        (byte[]? image, bool? changed, string? failure) = session.ChangedMetadata(module);
        note = failure;
        if (image is not null)
        {
            var runtime = MetadataReaderProvider.FromMetadataImage(ImmutableCollectionsMarshal.AsImmutableArray(image));
            change = sources.Metadata() is { } own && SameShape(own.Provider, runtime.GetMetadataReader()) ? MetadataChange.Unchanged : MetadataChange.Read;
            return (runtime, ModuleFileSource.Dump);
        }

        change = changed switch
        {
            true => MetadataChange.Unread,
            false => MetadataChange.Unchanged,
            null => null,
        };
        return sources.Metadata();
    }

    // Why the names come from the module's own metadata although the runtime's may differ; null when they do not.
    private static string? MetadataNoteOf(MetadataChange? change, string? failure) => change switch
    {
        MetadataChange.Unread => $"The runtime made the module's metadata changeable, as a profiler does to add references for the IL it writes, but its copy could not be read from the dump: {Sentence(failure ?? "the dump lacks it.")}",
        null => $"Whether the runtime changed the module's metadata is not known: {Sentence(failure ?? "the dump does not say.")}",
        _ => null,
    };

    // Whether the module's own metadata has the rows and heaps the runtime's copy has: then the copy was opened for
    // changes, as a profiler opens it, but nothing was added.
    private static bool SameShape(MetadataReaderProvider own, MetadataReader runtime)
    {
        using (own)
        {
            MetadataReader file = own.GetMetadataReader();
            return Enum.GetValues<HeapIndex>().All(h => file.GetHeapSize(h) == runtime.GetHeapSize(h))
                && Enumerable.Range(0, MetadataTokens.TableCount).All(t => file.GetTableRowCount((TableIndex)t) == runtime.GetTableRowCount((TableIndex)t));
        }
    }

    /// <summary>Where <paramref name="il"/>, or the names it uses, was read outside the dump, which lacks it; null when the dump has both.</summary>
    internal static ModuleFileSource? ReadOutsideTheDump(MethodIL il) =>
        il.Source is not ModuleFileSource.Dump ? il.Source : il.MetadataSource is { } names and not ModuleFileSource.Dump ? names : null;

    /// <summary>
    /// The IL of the method named <paramref name="name"/> that <paramref name="type"/> defines, found by the metadata of
    /// its module rather than among the methods ClrMD lists, which leave out one whose native code ClrMD cannot describe:
    /// a heap dump can lack the code's GC information, as one of .NET 10 on Windows does for code compiled without
    /// optimizations. The IL is read from the module's file, as for a method the runtime has not compiled. Null when the
    /// metadata, read, defines no such method.
    /// </summary>
    public static (MethodIL? IL, string? Note)? ReadDefined(DumpSession session, ClrType type, string name) => ReadDefined(session, type, name, out _);

    /// <summary>
    /// The IL of the method named <paramref name="name"/> that <paramref name="type"/> defines, read with
    /// <paramref name="session"/> as <see cref="ReadDefined(DumpSession, ClrType, string)"/> reads it, and its
    /// <paramref name="token"/>: the method's metadata token, or 0 when no method was found.
    /// </summary>
    public static (MethodIL? IL, string? Note)? ReadDefined(DumpSession session, ClrType type, string name, out int token)
    {
        token = 0;
        if (type.MetadataToken >> 24 != 0x02 || (type.MetadataToken & 0xFFFFFF) == 0)
        {
            return (null, Generated);
        }

        var sources = new ModuleSources(session, type.Module);
        (MetadataReaderProvider Provider, ModuleFileSource Source)? metadata = sources.Metadata();
        try
        {
            if (metadata?.Provider.GetMetadataReader() is not { } reader || (type.MetadataToken & 0xFFFFFF) > reader.GetTableRowCount(TableIndex.TypeDef))
            {
                return (null, $"The dump lacks the module's metadata, and {(sources.FileNote.Length > 0 ? sources.FileNote : "the module's file has no metadata that could be read.")}");
            }

            foreach (MethodDefinitionHandle handle in reader.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle(type.MetadataToken & 0xFFFFFF)).GetMethods())
            {
                if (reader.StringComparer.Equals(reader.GetMethodDefinition(handle).Name, name))
                {
                    token = MetadataTokens.GetToken(handle);
                    (MethodIL? il, string? note, _) = FromMetadata(sources, metadata, type.Module, token);
                    return (il, note);
                }
            }

            return null;
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
        {
            return (null, $"The method's IL could not be read: {ex.Message}");
        }
        finally
        {
            metadata?.Provider.Dispose();
        }
    }

    private static (MethodIL? IL, string? Note, byte[]? Body) FromMetadata(
        ModuleSources sources, (MetadataReaderProvider Provider, ModuleFileSource Source)? metadata, ClrModule module, int token)
    {
        int rid = token & 0xFFFFFF;
        if (metadata?.Provider.GetMetadataReader() is not { } reader || rid > reader.GetTableRowCount(TableIndex.MethodDef))
        {
            return (null, $"The dump lacks the method's IL and its module's metadata, and {(sources.FileNote.Length > 0 ? sources.FileNote : "the module's file has no metadata that could be read.")}", null);
        }

        MethodDefinition definition = reader.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(rid));
        if (WhyNoIL(definition) is { } why)
        {
            return (null, why, null);
        }

        if (sources.File() is not { } file)
        {
            return (null, $"The dump lacks the method's IL, and {sources.FileNote}", null);
        }

        using var pe = new PEReader(File.OpenRead(file.Path));
        int rva = definition.RelativeVirtualAddress;
        if (file.OtherSystem is not null)
        {
            // The build for another system has the same IL at another place, so the process's place for it is known only
            // from metadata the dump holds.
            MetadataReader own = pe.GetMetadataReader();
            rva = rid <= own.GetTableRowCount(TableIndex.MethodDef) ? own.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(rid)).RelativeVirtualAddress : 0;
            if (rva == 0 || metadata is not { Source: ModuleFileSource.Dump })
            {
                return (null, "The dump lacks the method's IL and does not record where it is in the process.", null);
            }
        }

        if (CodeAddress(module, sources.Layout(), pe, definition.RelativeVirtualAddress, rva) is not { } address)
        {
            return (null, "The dump lacks the method's IL, and does not record where the module's image is in the process.", null);
        }

        (BodyParts body, byte[] stored) = BodyParts.WithBytes(pe, rva);
        return (Describe(body, address, file.Source, metadata, token), null, stored);
    }

    /// <summary>Why the module's metadata gives a method no IL; null when it gives the method IL.</summary>
    internal static string? WhyNoIL(MethodDefinition definition)
    {
        MethodImplAttributes code = definition.ImplAttributes & MethodImplAttributes.CodeTypeMask;
        return (definition.Attributes & MethodAttributes.Abstract) != 0 ? "The method is abstract, so it has no IL."
            : (definition.Attributes & MethodAttributes.PinvokeImpl) != 0 ? "The method calls native code through P/Invoke, so it has no IL."
            : code == MethodImplAttributes.Runtime || (definition.ImplAttributes & MethodImplAttributes.InternalCall) != 0 ? "The runtime implements the method, so it has no IL."
            : code == MethodImplAttributes.Native ? "The method is native code, so it has no IL."
            : definition.RelativeVirtualAddress == 0 ? "The module's metadata gives the method no IL."
            : null;
    }

    /// <summary>
    /// Where the IL code of the body at <paramref name="rva"/> starts in the process, after its header, as the runtime
    /// finds it: at that offset from the image base when the image is laid out as loaded, at the matching file offset
    /// when it is laid out as its file; null when the dump does not record the image base or its layout.
    /// </summary>
    /// <param name="module">The module that defines the method.</param>
    /// <param name="layout">How its image is laid out in the process.</param>
    /// <param name="file">The module's file.</param>
    /// <param name="rva">Where the process's build has the body.</param>
    /// <param name="rvaInFile">Where <paramref name="file"/> has it, which is elsewhere in the build for another system.</param>
    internal static ulong? CodeAddress(ClrModule module, ImageLayout? layout, PEReader file, int rva, int rvaInFile)
    {
        if (module.ImageBase == 0 || layout is null || (layout == ImageLayout.Flat && rva != rvaInFile))
        {
            return null;
        }

        int offset = rva;
        if (layout == ImageLayout.Flat && !file.PEHeaders.TryGetDirectoryOffset(new DirectoryEntry(rva, 1), out offset))
        {
            return null;
        }

        BlobReader header = file.GetSectionData(rvaInFile).GetReader();
        byte first = header.ReadByte();
        int headerSize = (first & 0x3) == TinyFormat ? TinyHeaderSize : (header.ReadByte() >> 4) * 4;
        return module.ImageBase + (ulong)offset + (ulong)headerSize;
    }

    private static MethodIL Describe(BodyParts body, ulong address, ModuleFileSource source, (MetadataReaderProvider Provider, ModuleFileSource Source)? metadata, int token)
    {
        var names = new ILNames(metadata?.Provider.GetMetadataReader(), token);
        (IReadOnlyList<LocalVariable> locals, string? signature) = body.LocalSignature.IsNil ? ([], null) : names.Locals(body.LocalSignature);
        return new MethodIL
        {
            Origin = MethodILOrigin.Module,
            OriginNote = null,
            RejitId = null,
            MetadataChange = null,
            MetadataNote = null,
            Source = source,
            Address = Hex.Address(address),
            SizeBytes = body.IL.Length,
            MaxStack = body.MaxStack,
            InitLocals = body.InitLocals,
            LocalSignature = body.LocalSignature.IsNil ? null : ILNames.Token(MetadataTokens.GetToken(body.LocalSignature)),
            LocalSignatureBytes = signature,
            Header = body.Layout.Header,
            MetadataSource = metadata?.Source,
            Instructions = ILDecoder.Decode(body.IL, names),
            ExceptionClauses = [.. body.Regions.Select((r, i) =>
            {
                StoredClause stored = body.Layout.Clauses[i];
                return new ExceptionClause(
                    r.Kind switch
                    {
                        ExceptionRegionKind.Catch => ExceptionClauseKind.Catch,
                        ExceptionRegionKind.Filter => ExceptionClauseKind.Filter,
                        ExceptionRegionKind.Finally => ExceptionClauseKind.Finally,
                        ExceptionRegionKind.Fault => ExceptionClauseKind.Fault,
                        _ => ExceptionClauseKind.Unknown,
                    },
                    r.TryOffset,
                    r.TryLength,
                    r.HandlerOffset,
                    r.HandlerLength,
                    r.Kind == ExceptionRegionKind.Catch ? names.Type(r.CatchType) : null,
                    r.Kind == ExceptionRegionKind.Filter ? r.FilterOffset : null,
                    stored.Flags,
                    r.Kind == ExceptionRegionKind.Catch ? ILNames.Token((int)stored.ClassTokenOrFilterOffset) : null,
                    stored.Fat,
                    stored.Bytes);
            })],
            Locals = locals,
        };
    }

    /// <summary>
    /// Reads the whole body, header and exception sections included, that ends at the IL code <paramref name="info"/>
    /// points to; null when the dump lacks part of it or the header does not match the code's size.
    /// </summary>
    internal static byte[]? ReadFromDump(ReadMemory read, ILInfo info)
    {
        if (info.Length is <= 0 or > MaxBodyBytes || info.Address < FatHeaderSize)
        {
            return null;
        }

        Span<byte> header = stackalloc byte[FatHeaderSize];
        int headerSize;
        bool moreSections = false;
        if (read(info.Address - TinyHeaderSize, header[..TinyHeaderSize]) == TinyHeaderSize && (header[0] & 0x3) == TinyFormat && header[0] >> 2 == info.Length)
        {
            headerSize = TinyHeaderSize;
        }
        else if (read(info.Address - FatHeaderSize, header) == FatHeaderSize
            && BinaryPrimitives.ReadUInt16LittleEndian(header) is var flags && (flags & 0x3) == FatFormat && flags >> 12 == FatHeaderSize / 4
            && BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) == (uint)info.Length)
        {
            headerSize = FatHeaderSize;
            moreSections = (flags & MoreSections) != 0;
        }
        else
        {
            return null;
        }

        ulong start = info.Address - (ulong)headerSize;
        long length = headerSize + info.Length;
        Span<byte> section = stackalloc byte[4];
        while (moreSections)
        {
            length = (length + 3) & ~3L;
            if (read(start + (ulong)length, section) != section.Length)
            {
                return null;
            }

            int dataSize = (section[0] & FatSection) != 0 ? section[1] | section[2] << 8 | section[3] << 16 : section[1];
            if (dataSize < section.Length || length + dataSize > MaxBodyBytes)
            {
                return null;
            }

            length += dataSize;
            moreSections = (section[0] & MoreSectionsFollow) != 0;
        }

        byte[] body = new byte[length];
        return read(start, body) == body.Length ? body : null;
    }

    /// <summary>
    /// Reads the whole body that starts, header first, at <paramref name="address"/>: as many bytes as its header and
    /// sections say, so that a malformed body is still read for checking. Null, with <paramref name="failure"/> saying why,
    /// when the dump lacks its first bytes or they are no body header.
    /// </summary>
    internal static byte[]? ReadBodyAt(ReadMemory read, ulong address, out string? failure)
    {
        Span<byte> header = stackalloc byte[FatHeaderSize];
        if (read(address, header[..TinyHeaderSize]) != TinyHeaderSize)
        {
            failure = "the dump lacks that memory.";
            return null;
        }

        long length;
        bool moreSections = false;
        if ((header[0] & 0x3) == TinyFormat)
        {
            length = TinyHeaderSize + (header[0] >> 2);
        }
        else if (read(address, header) == FatHeaderSize && (BinaryPrimitives.ReadUInt16LittleEndian(header) & 0x3) == FatFormat)
        {
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(header);
            length = Math.Max(flags >> 12, 0) * 4L + BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
            moreSections = (flags & MoreSections) != 0;
        }
        else
        {
            failure = $"its first byte, 0x{header[0]:x2}, starts neither a tiny nor a fat method header.";
            return null;
        }

        Span<byte> section = stackalloc byte[4];
        for (int sections = 0; moreSections && length < MaxBodyBytes && sections < MaxSections; sections++)
        {
            length = (length + 3) & ~3L;
            if (read(address + (ulong)length, section) != section.Length)
            {
                break;
            }

            int dataSize = (section[0] & FatSection) != 0 ? section[1] | section[2] << 8 | section[3] << 16 : section[1];
            length += Math.Max(dataSize, section.Length);
            moreSections = (section[0] & MoreSectionsFollow) != 0;
        }

        byte[] body = new byte[Math.Min(length, MaxBodyBytes)];
        int got = read(address, body);
        failure = null;
        return got == body.Length ? body : got > 0 ? body[..got] : null;
    }

    /// <summary>The IL of a method the runtime describes, as <see cref="Read"/> finds it, before it is written as text; null when it is not read.</summary>
    internal static MethodBodyCode? ReadCode(DumpSession session, ClrMethod method) => CodeOf(ReadWithBody(session, method).Body);

    /// <summary>The IL its module defines for a method, from its image in the dump, else from the same build of its file; null when neither has it.</summary>
    internal static MethodBodyCode? ReadCode(DumpSession session, ClrModule module, MethodDefinition method)
    {
        int rva = method.RelativeVirtualAddress;
        if (WhyNoIL(method) is not null)
        {
            return null;
        }

        var sources = new ModuleSources(session, module);
        try
        {
            if (module.ImageBase != 0 && !module.IsDynamic)
            {
                (PEHeaders headers, ImageLayout layout) = PeImageRebuilder.ReadHeaders(session.ReadWithImages, module.ImageBase, sources.Layout());
                int offset = layout == ImageLayout.Loaded ? rva : PeImageRebuilder.RvaToFileOffset(headers, rva);
                if (offset > 0 && CodeOf(ReadBodyAt(session.ReadWithImages, module.ImageBase + (ulong)offset, out _)) is { } fromDump)
                {
                    return fromDump;
                }
            }

            // The build for another system has the same IL at another place.
            if (sources.File() is not { OtherSystem: null } file)
            {
                return null;
            }

            using var pe = new PEReader(File.OpenRead(file.Path));
            return CodeOf(BodyParts.WithBytes(pe, rva).Bytes);
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static MethodBodyCode? CodeOf(byte[]? body) => body is not null && Parse(body) is { } parts ? new MethodBodyCode(parts.IL, parts.LocalSignature, parts.Regions) : null;

    private static unsafe BodyParts? Parse(byte[] bytes)
    {
        try
        {
            fixed (byte* start = bytes)
            {
                return BodyParts.Of(MethodBodyBlock.Create(new BlobReader(start, bytes.Length)), bytes);
            }
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>What the report needs of a method body, copied out of the memory the body was parsed from.</summary>
    private sealed record BodyParts(byte[] IL, int MaxStack, bool InitLocals, StandaloneSignatureHandle LocalSignature, ImmutableArray<ExceptionRegion> Regions, MethodBodyLayout Layout)
    {
        /// <param name="body">The parsed body.</param>
        /// <param name="bytes">The body's bytes, header to its last section.</param>
        /// <exception cref="BadImageFormatException">The bytes do not lay out the clauses the parsed body has.</exception>
        public static BodyParts Of(MethodBodyBlock body, ReadOnlySpan<byte> bytes) =>
            MethodBodyLayout.Read(bytes[..Math.Min(body.Size, bytes.Length)]) is { } layout && layout.Clauses.Count == body.ExceptionRegions.Length
                ? new(body.GetILBytes() ?? [], body.MaxStack, body.LocalVariablesInitialized, body.LocalSignature, body.ExceptionRegions, layout)
                : throw new BadImageFormatException("The method body's header or exception sections could not be read.");

        /// <summary>The body at <paramref name="rva"/> of a module's file.</summary>
        public static BodyParts Of(PEReader file, int rva) => WithBytes(file, rva).Parts;

        /// <summary>The body at <paramref name="rva"/> of a module's file, and its bytes, header to its last section.</summary>
        public static (BodyParts Parts, byte[] Bytes) WithBytes(PEReader file, int rva)
        {
            MethodBodyBlock body = file.GetMethodBody(rva);
            byte[] bytes = [.. file.GetSectionData(rva).GetContent(0, body.Size)];
            return (Of(body, bytes), bytes);
        }
    }
}

/// <summary>A method's IL as it is stored.</summary>
/// <param name="IL">The bytes of its instructions.</param>
/// <param name="Locals">The signature of its local variables; nil when it has none.</param>
/// <param name="Regions">Its protected regions and their handlers.</param>
internal sealed record MethodBodyCode(byte[] IL, StandaloneSignatureHandle Locals, ImmutableArray<ExceptionRegion> Regions);
