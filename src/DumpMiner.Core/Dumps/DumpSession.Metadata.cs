// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

public sealed partial class DumpSession
{
    private readonly Lock _metadataLock = new();
    private VerifierModules? _verifierModules;
    private readonly Dictionary<ulong, (byte[]? Image, string? Failure)> _changedMetadata = [];
    private bool _descriptorRead;
    private RuntimeDataDescriptor? _descriptor;
    private string? _descriptorFailure;
    private RuntimeAsyncMethods? _asyncMethods;
    private bool _asyncMethodsRead;

    /// <summary>
    /// Reads the dumped process's memory as the runtime's data access library reads it: from the dump, and where the dump
    /// lacks memory of a module, as heap dumps lack most images, from the same build of the module's file.
    /// </summary>
    /// <returns>The bytes read from the start of <paramref name="buffer"/>.</returns>
    internal int ReadWithImages(ulong address, Span<byte> buffer) =>
        Dac is { } dac ? dac.Read(address, buffer) : Math.Max(Target.DataReader.Read(address, buffer), 0);

    /// <summary>
    /// The metadata the runtime keeps of the module at <paramref name="module"/> when something changed it while the
    /// process ran, such as a profiler that defined references and strings for the IL it wrote, rebuilt into one metadata
    /// image; null, with <c>Failure</c> saying why, when the runtime kept the module's own metadata or what it changed
    /// could not be read. <c>Changed</c> is whether the runtime changed it, null when that is not known.
    /// </summary>
    internal (byte[]? Image, bool? Changed, string? Failure) ChangedMetadata(ClrModule module)
    {
        lock (_metadataLock)
        {
            if (Descriptor(out string? failure) is not { } descriptor)
            {
                return (null, null, failure);
            }

            if (RuntimeMetadata.IsWritable(descriptor, ReadWithImages, module.Address) is not { } changed)
            {
                return (null, null, descriptor.TryGetOffset("PEAssembly", "MDImportIsRW", out _)
                    ? "The dump lacks the runtime's record of whether it changed the module's metadata."
                    : "The runtime does not describe whether it changed a module's metadata: only .NET 11 and later do.");
            }

            if (!changed)
            {
                return (null, false, null);
            }

            if (!_changedMetadata.TryGetValue(module.Address, out (byte[]? Image, string? Failure) found))
            {
                byte[]? image = RuntimeMetadata.Read(descriptor, ReadWithImages, module.Address, out string? readFailure);
                _changedMetadata[module.Address] = found = (image, readFailure);
            }

            return (found.Image, true, found.Failure);
        }
    }

    /// <summary>
    /// The method definition token and IL header address of each body a profiler gave a method of
    /// <paramref name="module"/> with <c>SetILFunctionBody</c>; null, with <paramref name="failure"/> saying why, when the
    /// dump or the runtime's description of its data structures does not tell.
    /// </summary>
    internal IReadOnlyList<(uint Token, ulong IL)>? ProfilerBodies(ClrModule module, out string? failure)
    {
        lock (_metadataLock)
        {
            return Descriptor(out failure) is { } descriptor ? DynamicILTable.Read(descriptor, ReadWithImages, module.Address, out failure) : null;
        }
    }

    /// <summary>
    /// Which code each method descriptor runs where runtime async gave its method two; null for a runtime before .NET 11,
    /// and when the dump lacks the runtime's description of its data structures.
    /// </summary>
    internal RuntimeAsyncMethods? AsyncMethods
    {
        get
        {
            lock (_metadataLock)
            {
                if (!_asyncMethodsRead)
                {
                    _asyncMethodsRead = true;
                    _asyncMethods = Descriptor(out _) is { } descriptor ? RuntimeAsyncMethods.TryCreate(descriptor, ReadWithImages) : null;
                }

                return _asyncMethods;
            }
        }
    }

    /// <summary>The assemblies the dumped process loaded, as ILVerify reads them, made on first use and kept for the session.</summary>
    internal VerifierModules VerifierModules
    {
        get
        {
            lock (_ownedLock)
            {
                if (_verifierModules is null)
                {
                    _verifierModules = new VerifierModules(this);
                    _owned.Add(_verifierModules);
                }

                return _verifierModules;
            }
        }
    }

    private RuntimeDataDescriptor? Descriptor(out string? failure)
    {
        if (!_descriptorRead)
        {
            _descriptorRead = true;
            // The structures read through the descriptor are read with 8-byte pointers.
            bool wide = Target.DataReader.PointerSize == 8;
            _descriptor = Runtime is { } runtime && wide ? RuntimeDataDescriptor.TryRead(ReadWithImages, runtime.ClrInfo.ContractDescriptorAddress) : null;
            _descriptorFailure = _descriptor is not null ? null
                : Runtime is null ? "No runtime was opened."
                : !wide ? "Only the runtime's structures of a 64-bit process are read."
                : MajorVersion(Runtime.ClrInfo) is { } major and < 11
                    ? $"Only .NET 11 and later describe where the runtime keeps a module's changed metadata and the IL profilers give its methods, and the dump is of .NET {major}."
                    : "The dump lacks the runtime's description of its data structures, which .NET 10 and later publish.";
        }

        failure = _descriptorFailure;
        return _descriptor;
    }

    // ClrMD reads the file version of a Linux runtime as 0.0; the shared framework folder names the product version.
    internal static int? MajorVersion(ClrInfo clr) =>
        Version.TryParse(ProductVersion(clr.ModuleInfo.FileName)?.Split('-', 2)[0], out Version? product) ? product.Major
        : clr.Version is { Major: > 0 } file ? file.Major
        : null;
}
