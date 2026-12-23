// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using DumpMiner.Memory;
using DumpMiner.Symbols;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Native;

/// <summary>The modules of a dump, by address, each read on first use.</summary>
internal sealed class NativeModuleSet : IDisposable
{
    private readonly NativeModule[] _modules;
    private readonly ulong[] _bases;

    /// <summary>The modules of <paramref name="target"/>, with the ELF images <paramref name="map"/> shows ClrMD leaves out.</summary>
    public NativeModuleSet(DataTarget target, DumpMemoryMap? map, SymbolStoreFileLocator files)
        : this(DumpModules.WithKernelImage(target, map), target.DataReader, info => Open(info, files), new NativeSymbolFiles(files, NativeSymbolFiles.DefaultDebugFolders).Find)
    {
    }

    /// <summary>
    /// The modules <paramref name="modules"/> names, read from <paramref name="memory"/>, or where it lacks pages, from the
    /// file <paramref name="findFile"/> finds; their functions named by what <paramref name="findSymbols"/> finds, and
    /// by their exports.
    /// </summary>
    public NativeModuleSet(IEnumerable<ModuleInfo> modules, IDataReader memory, Func<ModuleInfo, LoadedImageFile?> findFile, Func<NativeModule, SymbolTable?>? findSymbols = null)
    {
        _modules = [.. modules
            .Where(m => m.ImageSize > 0)
            .OrderBy(m => m.ImageBase)
            .Select(m => new NativeModule(m, memory, findFile, findSymbols))];
        _bases = [.. _modules.Select(m => m.Base)];
    }

    /// <summary>The module that holds <paramref name="address"/>; null when none does.</summary>
    public NativeModule? Find(ulong address)
    {
        int index = Array.BinarySearch(_bases, address);
        if (index < 0)
        {
            index = ~index - 1;
        }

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
