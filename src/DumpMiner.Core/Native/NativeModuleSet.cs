// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using DumpMiner.Symbols;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Native;

/// <summary>The modules of a dump, by address, each read on first use.</summary>
internal sealed class NativeModuleSet : IDisposable
{
    /// <summary>Windows starts every allocation at a multiple of this, so no two of them share a block of this size.</summary>
    private const ulong AllocationGranularity = 0x10000;

    private const ulong WindowsPageSize = 0x1000;

    private readonly NativeModule[] _modules;
    private readonly ulong[] _bases;
    private readonly bool _isWindows;
    private readonly Func<ulong, ulong?>? _allocationBase;

    /// <summary>The modules of <paramref name="target"/>, with the ELF images <paramref name="map"/> shows ClrMD leaves out.</summary>
    public NativeModuleSet(DataTarget target, DumpMemoryMap? map, SymbolStoreFileLocator files)
        : this(
            DumpModules.WithKernelImage(target, map),
            target.DataReader,
            info => Open(info, files),
            new NativeSymbolFiles(files, NativeSymbolFiles.DefaultDebugFolders).Find,
            address => map?.AnyRegionAt(address)?.AllocationBase,
            module => ModuleImage.Size(module, target.DataReader, map))
    {
    }

    /// <summary>
    /// The modules <paramref name="modules"/> names, read from <paramref name="memory"/>, or where it lacks pages, from the
    /// file <paramref name="findFile"/> finds; their functions named by what <paramref name="findSymbols"/> finds, and
    /// by their exports. <paramref name="allocationBase"/> gives where the allocation that holds an address starts, when
    /// the dump tells, and <paramref name="size"/> the size of a module's image, when it is not the one the dump records.
    /// </summary>
    public NativeModuleSet(
        IEnumerable<ModuleInfo> modules,
        IDataReader memory,
        Func<ModuleInfo, LoadedImageFile?> findFile,
        Func<NativeModule, SymbolTable?>? findSymbols = null,
        Func<ulong, ulong?>? allocationBase = null,
        Func<ModuleInfo, ulong>? size = null)
    {
        _isWindows = memory.TargetPlatform == OSPlatform.Windows;
        _allocationBase = allocationBase;
        _modules = [.. modules
            .Where(m => m.ImageSize > 0)
            .OrderBy(m => m.ImageBase)
            .Select(m => new NativeModule(m, memory, findFile, findSymbols, size?.Invoke(m)))];
        _bases = [.. _modules.Select(m => m.Base)];
    }

    /// <summary>The module that holds <paramref name="address"/>; null when none does.</summary>
    public NativeModule? Find(ulong address)
    {
        int index = LastStartingAtOrBefore(address);

        // Mappings can overlap, as a module mapped twice: the latest start that still holds the address wins.
        for (int i = index; i >= 0 && i > index - 8; i--)
        {
            if (_modules[i].Contains(address))
            {
                return _modules[i];
            }
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="address"/> is in the page that Windows 11 24H2, Windows Server 2025 and later map right
    /// after the image of a module they can patch while it runs, such as ntdll, and that belongs to no module.
    /// </summary>
    /// <remarks>
    /// After ntdll it holds the functions of Control Flow Guard that every guarded indirect call goes through. One entry
    /// of unwind information covers the page's code, and says that it keeps nothing on the stack.
    /// </remarks>
    public bool InImageExtension(ulong address) =>
        _isWindows && LastStartingAtOrBefore(address) is >= 0 and var index
        && _modules[index] is { IsPE: true } module && address >= module.End && address - module.End < WindowsPageSize
        && (module.End % AllocationGranularity != 0 || _allocationBase?.Invoke(address) == module.Base);

    private int LastStartingAtOrBefore(ulong address)
    {
        int index = Array.BinarySearch(_bases, address);
        return index < 0 ? ~index - 1 : index;
    }

    public void Dispose()
    {
        foreach (NativeModule module in _modules)
        {
            module.Dispose();
        }
    }

    private static LoadedImageFile? Open(ModuleInfo module, SymbolStoreFileLocator files)
    {
        string? path = module.Kind switch
        {
            ModuleKind.PortableExecutable => files.FindPEImage(module.FileName, module.IndexTimeStamp, module.IndexFileSize, checkProperties: true),
            ModuleKind.Elf => files.FindElfImage(module.FileName, module.BuildId)?.Path,
            _ => null,
        };
        return path is null ? null : LoadedImageFile.Open(path);
    }
}
