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

    /// <summary>The static field of <c>System.Environment</c> that holds the command line the runtime started the app with.</summary>
    private const string CommandLineArgsField = "s_commandLineArgs";

    /// <summary>The longest path read from the heap, the longest a Windows path can be.</summary>
    private const int MaxPathLength = 32_767;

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
    /// The app the process runs, by its file name without <c>.dll</c> or <c>.exe</c>: the program the runtime was
    /// started with, as the managed heap records it, or, without the heap, the one .NET assembly in the process with a
    /// managed entry point. Null when the dump holds neither, when no assembly has a managed entry point, or when
    /// assemblies of different names do.
    /// </summary>
    /// <param name="target">The dump.</param>
    /// <param name="runtime">The opened runtime, if any.</param>
    public static string? EntryAssembly(DataTarget target, ClrRuntime? runtime) =>
        (runtime is null ? null : StartedProgram(runtime)) ?? AssemblyWithEntryPoint(target, runtime);

    /// <summary>
    /// The file name, without <c>.dll</c> or <c>.exe</c>, of the first command-line argument the runtime set when it
    /// started the app, which is the path of the assembly it runs (or of the executable, for a single-file app); null
    /// when the dump lacks the managed heap or the runtime set none, as .NET Framework does not.
    /// </summary>
    internal static string? StartedProgram(ClrRuntime runtime)
    {
        ClrStaticField? field;
        try
        {
            // A dump damaged in its headers can leave the runtime without a core library, which ClrMD then gives as null.
            field = runtime.BaseClassLibrary?.GetTypeByName("System.Environment")?.GetStaticFieldByName(CommandLineArgsField);
        }
        catch (Exception ex) when (IsDamage(ex))
        {
            return null;
        }

        if (field is null)
        {
            return null;
        }

        foreach (ClrAppDomain domain in runtime.AppDomains)
        {
            try
            {
                ClrObject args = field.ReadObject(domain);
                if (args.IsValid && args.IsArray && args.AsArray() is { Length: > 0 } array
                    && array.GetObjectValue(0) is { IsValid: true, Type.IsString: true } first
                    && first.AsString(MaxPathLength) is { Length: > 0 } path)
                {
                    return AssemblyFileStem(path);
                }
            }
            catch (Exception ex) when (IsDamage(ex))
            {
                // A damaged heap: the app's name is extra, so it never stops a dump from opening.
            }
        }

        return null;
    }

    /// <summary>
    /// The file name, without <c>.dll</c> or <c>.exe</c>, of the one .NET assembly in the process with a managed entry
    /// point; null when none has one, when assemblies of different names do, or when the dump lacks their headers.
    /// </summary>
    /// <param name="target">The dump.</param>
    /// <param name="runtime">
    /// The opened runtime, whose module list holds every assembly it loaded; without it, the dump's module list, which
    /// holds them on Linux, where a core lists every mapped file, but not on macOS, whose dumps list only Mach-O images,
    /// and not always on Windows, whose dumps list only what the system loader loaded. A Windows dump written with the
    /// heap but not all memory holds no assembly's headers.
    /// </param>
    internal static string? AssemblyWithEntryPoint(DataTarget target, ClrRuntime? runtime)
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
        catch (Exception ex) when (IsDamage(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// Whether reading a damaged or cut-short dump threw <paramref name="ex"/>: ClrMD reports a read past the end of a
    /// cut-short file as running out of memory.
    /// </summary>
    internal static bool IsDamage(Exception ex) =>
        ex is BadImageFormatException or InvalidOperationException or IOException or ArgumentException or OverflowException
            or OutOfMemoryException { InnerException: IOException };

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
