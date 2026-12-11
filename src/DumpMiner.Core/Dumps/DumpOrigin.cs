// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using DumpMiner.Modules;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Win32.SafeHandles;

namespace DumpMiner.Dumps;

/// <summary>What a dump says about where it came from: when it was written and which app it is of.</summary>
internal static class DumpOrigin
{
    /// <summary>Offset of <c>TimeDateStamp</c> in a <c>MINIDUMP_HEADER</c>, after the signature, version, stream count, stream directory and checksum.</summary>
    private const int MinidumpTimeOffset = 20;

    /// <summary>The MethodDef table, the table of a managed entry point's token.</summary>
    private const int MethodDefTable = 0x06;

    /// <summary>
    /// When the dump was written, from a minidump's header; null for the other formats, which record no time, and for a
    /// header without one.
    /// </summary>
    public static DateTimeOffset? CapturedAt(string path)
    {
        using SafeFileHandle file = File.OpenHandle(path);
        Span<byte> header = stackalloc byte[MinidumpTimeOffset + sizeof(uint)];
        if (!DumpFormat.TryRead(file, 0, header) || BinaryPrimitives.ReadUInt32LittleEndian(header) != DumpFormat.MinidumpSignature)
        {
            return null;
        }

        uint seconds = BinaryPrimitives.ReadUInt32LittleEndian(header[MinidumpTimeOffset..]);
        return seconds == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(seconds);
    }

    /// <summary>
    /// The file name, without <c>.dll</c> or <c>.exe</c>, of the one .NET assembly in the process with a managed entry
    /// point; null when none has one, when assemblies of different names do, or when the dump lacks their headers.
    /// </summary>
    /// <param name="target">The dump.</param>
    /// <param name="runtime">
    /// The opened runtime, whose module list holds every assembly it loaded; without it, the dump's module list, which
    /// holds them on Linux, where a core lists every mapped file, but not on macOS, whose dumps list only Mach-O images,
    /// and not always on Windows, whose dumps list only what the system loader loaded.
    /// </param>
    public static string? EntryAssembly(DataTarget target, ClrRuntime? runtime)
    {
        IEnumerable<(ulong ImageBase, string? Path)> images = runtime is not null
            ? runtime.EnumerateModules().Where(static m => !m.IsDynamic).Select(static m => (m.ImageBase, m.Name))
            : target.EnumerateModules().Where(static m => m.Kind == ModuleKind.PortableExecutable).Select(static m => (m.ImageBase, (string?)m.FileName));

        string? found = null;
        foreach ((ulong imageBase, string? path) in images)
        {
            if (imageBase == 0 || string.IsNullOrEmpty(path) || ReadCorHeader(target, imageBase) is not { } cor || !HasManagedEntryPoint(cor))
            {
                continue;
            }

            string name = AssemblyFileStem(path);
            if (found is null)
            {
                found = name;
            }
            else if (!string.Equals(found, name, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        return found;
    }

    /// <summary>
    /// The CLI header at <paramref name="imageBase"/>, or null where a damaged or cut-short dump cannot give it: the app's
    /// name is extra, so it never stops a dump from opening.
    /// </summary>
    private static CorHeader? ReadCorHeader(DataTarget target, ulong imageBase)
    {
        try
        {
            return PeImageRebuilder.ReadCorHeader(target.DataReader.Read, imageBase);
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or ArgumentException or OutOfMemoryException { InnerException: IOException })
        {
            return null;
        }
    }

    /// <summary>Whether the entry point is a managed method of the assembly itself, not native code or another module's.</summary>
    internal static bool HasManagedEntryPoint(CorHeader cor) =>
        (cor.Flags & CorFlags.NativeEntryPoint) == 0 && cor.EntryPointTokenOrRelativeVirtualAddress >>> 24 == MethodDefTable;

    /// <summary>The file name of a Windows or Unix path, without a <c>.dll</c> or <c>.exe</c> extension.</summary>
    internal static string AssemblyFileStem(string path)
    {
        string name = path[(path.AsSpan().LastIndexOfAny('/', '\\') + 1)..];
        return name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }
}
