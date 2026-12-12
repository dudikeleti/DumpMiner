// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Immutable;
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

    public const string NoIL = "The runtime keeps no IL for this method: it is abstract, implemented by the runtime or in native code, or was generated at run time.";

    public const string RuntimeMade =
        "The runtime made this method, as it makes IL stubs for calls between managed and native code: its IL uses tokens of the runtime's own, not of its module's metadata, so it is not read.";

    public static (MethodIL? IL, string? Note) Read(DumpSession session, ClrMethod method)
    {
        if (method.GetILInfo() is not { Address: not 0 } info)
        {
            return (null, NoIL);
        }

        if ((method.MetadataToken & 0xFFFFFF) == 0)
        {
            return (null, RuntimeMade);
        }

        var sources = new ModuleSources(session, method.Type.Module);
        (MetadataReaderProvider Provider, ModuleFileSource Source)? metadata = sources.Metadata();
        try
        {
            if (ReadFromDump(session.Target.DataReader.Read, info) is { } bytes && Parse(bytes) is { } fromDump)
            {
                return (Describe(fromDump, info, ModuleFileSource.Dump, metadata, method), null);
            }

            if (sources.File() is not { } file)
            {
                return (null, $"The dump lacks the method's IL, and {sources.FileNote}");
            }

            using var pe = new PEReader(File.OpenRead(file.Path));
            int rva = pe.GetMetadataReader().GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(method.MetadataToken & 0xFFFFFF)).RelativeVirtualAddress;
            return rva == 0
                ? (null, "The same build of the module, found outside the dump, has no IL for this method.")
                : (Describe(BodyParts.Of(pe.GetMethodBody(rva)), info, file.Source, metadata, method), null);
        }
        catch (BadImageFormatException ex)
        {
            return (null, $"The method's IL could not be read: {ex.Message}");
        }
        finally
        {
            metadata?.Provider.Dispose();
        }
    }

    private static MethodIL Describe(BodyParts body, ILInfo info, ModuleFileSource source, (MetadataReaderProvider Provider, ModuleFileSource Source)? metadata, ClrMethod method)
    {
        var names = new ILNames(metadata?.Provider.GetMetadataReader(), method.MetadataToken);
        return new MethodIL
        {
            Source = source,
            Address = Hex.Address(info.Address),
            SizeBytes = body.IL.Length,
            MaxStack = body.MaxStack,
            InitLocals = body.InitLocals,
            LocalSignature = body.LocalSignature.IsNil ? null : ILNames.Token(MetadataTokens.GetToken(body.LocalSignature)),
            MetadataSource = metadata?.Source,
            Instructions = ILDecoder.Decode(body.IL, names),
            ExceptionClauses = [.. body.Regions.Select(r => new ExceptionClause(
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
                r.Kind == ExceptionRegionKind.Filter ? r.FilterOffset : null))],
            Locals = body.LocalSignature.IsNil ? [] : names.Locals(body.LocalSignature),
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
                return BodyParts.Of(MethodBodyBlock.Create(new BlobReader(start, bytes.Length)));
            }
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>What the report needs of a method body, copied out of the memory the body was parsed from.</summary>
    private sealed record BodyParts(byte[] IL, int MaxStack, bool InitLocals, StandaloneSignatureHandle LocalSignature, ImmutableArray<ExceptionRegion> Regions)
    {
        public static BodyParts Of(MethodBodyBlock body) =>
            new(body.GetILBytes() ?? [], body.MaxStack, body.LocalVariablesInitialized, body.LocalSignature, body.ExceptionRegions);
    }
}
