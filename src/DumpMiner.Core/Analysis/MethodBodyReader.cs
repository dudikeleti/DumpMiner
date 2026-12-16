// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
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

    public const string RuntimeMade =
        "The runtime made this method, as it makes IL stubs for calls between managed and native code: its IL uses tokens of the runtime's own, not of its module's metadata, so it is not read.";

    public const string Generated = "The method was generated while the program ran, so no module defines its IL.";

    public static (MethodIL? IL, string? Note) Read(DumpSession session, ClrMethod method)
    {
        ILInfo? info = method.GetILInfo() is { Address: not 0 } found ? found : null;
        int rid = method.MetadataToken & 0xFFFFFF;
        if (rid == 0)
        {
            return (null, info is null ? Generated : RuntimeMade);
        }

        var sources = new ModuleSources(session, method.Type.Module);
        (MetadataReaderProvider Provider, ModuleFileSource Source)? metadata = sources.Metadata();
        try
        {
            if (info is null)
            {
                // The runtime reads a method's IL from its module's image, so the dump lacks it when it lacks that image,
                // as heap dumps can, and ClrMD gives nothing: the metadata says whether there is IL and where it is.
                return FromMetadata(sources, metadata, method.Type.Module, method.MetadataToken);
            }

            if (ReadFromDump(session.Target.DataReader.Read, info) is { } bytes && Parse(bytes) is { } fromDump)
            {
                return (Describe(fromDump, info.Address, ModuleFileSource.Dump, metadata, method.MetadataToken), null);
            }

            if (sources.File() is not { } file)
            {
                return (null, $"The dump lacks the method's IL, and {sources.FileNote}");
            }

            using var pe = new PEReader(File.OpenRead(file.Path));
            int rva = pe.GetMetadataReader().GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(rid)).RelativeVirtualAddress;
            return rva == 0
                ? (null, "The same build of the module, found outside the dump, has no IL for this method.")
                : (Describe(BodyParts.Of(pe, rva), info.Address, file.Source, metadata, method.MetadataToken), null);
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
                    return FromMetadata(sources, metadata, type.Module, token);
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

    private static (MethodIL? IL, string? Note) FromMetadata(
        ModuleSources sources, (MetadataReaderProvider Provider, ModuleFileSource Source)? metadata, ClrModule module, int token)
    {
        int rid = token & 0xFFFFFF;
        if (metadata?.Provider.GetMetadataReader() is not { } reader || rid > reader.GetTableRowCount(TableIndex.MethodDef))
        {
            return (null, $"The dump lacks the method's IL and its module's metadata, and {(sources.FileNote.Length > 0 ? sources.FileNote : "the module's file has no metadata that could be read.")}");
        }

        MethodDefinition definition = reader.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(rid));
        if (WhyNoIL(definition) is { } why)
        {
            return (null, why);
        }

        if (sources.File() is not { } file)
        {
            return (null, $"The dump lacks the method's IL, and {sources.FileNote}");
        }

        using var pe = new PEReader(File.OpenRead(file.Path));
        if (CodeAddress(module, sources.Layout(), pe, definition.RelativeVirtualAddress) is not { } address)
        {
            return (null, "The dump lacks the method's IL, and does not record where the module's image is in the process.");
        }

        BodyParts body = BodyParts.Of(pe, definition.RelativeVirtualAddress);
        return (Describe(body, address, file.Source, metadata, token), null);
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
    internal static ulong? CodeAddress(ClrModule module, ImageLayout? layout, PEReader file, int rva)
    {
        if (module.ImageBase == 0 || layout is null)
        {
            return null;
        }

        int offset = rva;
        if (layout == ImageLayout.Flat && !file.PEHeaders.TryGetDirectoryOffset(new DirectoryEntry(rva, 1), out offset))
        {
            return null;
        }

        BlobReader header = file.GetSectionData(rva).GetReader();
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
        public static BodyParts Of(PEReader file, int rva)
        {
            MethodBodyBlock body = file.GetMethodBody(rva);
            return Of(body, file.GetSectionData(rva).GetContent(0, body.Size).AsSpan());
        }
    }
}
