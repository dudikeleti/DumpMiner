// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Finds the parts of a managed module that code views read: its metadata from the dump, and the same build of its file
/// outside the dump for what the dump lacks, looked up as module extraction looks it up.
/// </summary>
internal sealed class ModuleSources(DumpSession session, ClrModule module)
{
    private const int MaxMetadataBytes = 1 << 28;
    private bool _looked;
    private ModuleFile? _file;

    /// <summary>Why <see cref="File"/> found nothing, as the end of a sentence; empty before it is called or when it found a file.</summary>
    public string FileNote { get; private set; } = string.Empty;

    /// <summary>The module's metadata and where it was read; null when neither the dump nor a file of the same build has it.</summary>
    public (MetadataReaderProvider Provider, ModuleFileSource Source)? Metadata()
    {
        if (MetadataInDump(session.Target.DataReader.Read, module) is { } inDump)
        {
            return (inDump, ModuleFileSource.Dump);
        }

        if (File() is not { } file)
        {
            return null;
        }

        try
        {
            using var pe = new PEReader(System.IO.File.OpenRead(file.Path));
            return pe.HasMetadata ? (MetadataReaderProvider.FromMetadataImage(pe.GetMetadata().GetContent()), file.Source) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>The metadata of <paramref name="module"/> as the dump holds it; null when the dump lacks it.</summary>
    public static MetadataReaderProvider? MetadataInDump(ReadMemory read, ClrModule module)
    {
        if (module.MetadataLength is > 0 and <= MaxMetadataBytes && module.MetadataAddress != 0)
        {
            byte[] image = new byte[module.MetadataLength];
            if (read(module.MetadataAddress, image) == image.Length && image.AsSpan().StartsWith("BSJB"u8))
            {
                return MetadataReaderProvider.FromMetadataImage([.. image]);
            }
        }

        return null;
    }

    /// <summary>
    /// How the module's image is laid out in the process: as the runtime says, or, where it does not say (the .NET
    /// Framework), as loaded when Windows lists a module at its image base, since the Windows loader maps an image by its
    /// sections; null when neither tells.
    /// </summary>
    public ImageLayout? Layout() =>
        PeImageRebuilder.LayoutOf(module.Layout)
        ?? (module.ImageBase != 0 && session.Target.DataReader.TargetPlatform == OSPlatform.Windows
            && session.Target.EnumerateModules().Any(m => m.ImageBase == module.ImageBase)
            ? ImageLayout.Loaded
            : null);

    /// <summary>
    /// The module's PE file: rebuilt from the dump when it holds every page of the image, else the same build of the file
    /// found outside it; null, with <see cref="FileNote"/> saying why, when neither has it.
    /// </summary>
    public (byte[] File, ModuleFileSource Source)? Image()
    {
        if (module.ImageBase != 0 && !module.IsDynamic)
        {
            try
            {
                RebuiltImage image = PeImageRebuilder.Rebuild(session.Target.DataReader.Read, module.ImageBase, PeImageRebuilder.LayoutOf(module.Layout));
                if (image.PagesMissing == 0)
                {
                    return (image.File, ModuleFileSource.Dump);
                }
            }
            catch (InvalidDataException)
            {
                // Not a PE image the dump holds: look for the file.
            }
        }

        if (File() is not { } file)
        {
            return null;
        }

        try
        {
            return (System.IO.File.ReadAllBytes(file.Path), file.Source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FileNote = $"the module's file {file.Path} could not be read: {ex.Message}";
            return null;
        }
    }

    /// <summary>The same build of the module's file outside the dump; null, with <see cref="FileNote"/> saying why, when none is found.</summary>
    public ModuleFile? File()
    {
        if (_looked)
        {
            return _file;
        }

        _looked = true;
        string? name = module.Name ?? module.AssemblyName;
        if (module.IsDynamic || name is null)
        {
            FileNote = "the module was generated at run time, so it has no file.";
            return null;
        }

        if (Build() is not (not 0 and var timeStamp, not 0 and var imageSize))
        {
            FileNote = "the dump does not record the module's build, so no file of the same build could be looked for.";
            return null;
        }

        // The .NET Framework names assemblies loaded from bytes by display name; FindImage wants a path or file name.
        _file = session.Files.FindImage(name.Contains(", Version=", StringComparison.Ordinal) ? ModuleExtractor.FileNameOf(name) : name, timeStamp, imageSize);
        if (_file is null)
        {
            FileNote = "no file of the same build of the module was found on this machine, in the symbol cache or on a symbol server.";
        }

        return _file;
    }

    /// <summary>The module's PE build stamp and image size: from the dump's module list, else from its PE header in the dump.</summary>
    private (int TimeStamp, int ImageSize) Build()
    {
        foreach (ModuleInfo info in session.Target.EnumerateModules())
        {
            if (info.ImageBase == module.ImageBase && info.IndexTimeStamp != 0 && info.IndexFileSize != 0)
            {
                return (info.IndexTimeStamp, info.IndexFileSize);
            }
        }

        Span<byte> dos = stackalloc byte[0x40];
        Span<byte> header = stackalloc byte[24 + 60];
        ReadMemory read = session.Target.DataReader.Read;
        return module.ImageBase != 0 && PeImageRebuilder.HasPEHeader(read, module.ImageBase)
            && read(module.ImageBase, dos) == dos.Length
            && read(module.ImageBase + (uint)BinaryPrimitives.ReadInt32LittleEndian(dos[0x3C..]), header) == header.Length
            ? (BinaryPrimitives.ReadInt32LittleEndian(header[8..]), BinaryPrimitives.ReadInt32LittleEndian(header[(24 + 56)..]))
            : (0, 0);
    }
}
