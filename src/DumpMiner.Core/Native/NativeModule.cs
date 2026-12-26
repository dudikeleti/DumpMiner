// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Native;

/// <summary>
/// A module of the dumped process as unwinding reads it: from the dump's memory, and where the dump lacks the pages,
/// from the same build of the file on this machine, in the symbol cache, or on a symbol server.
/// </summary>
internal sealed class NativeModule : IDisposable
{
    private readonly IDataReader _memory;
    private readonly Func<ModuleInfo, LoadedImageFile?> _findFile;
    private readonly Func<NativeModule, SymbolTable?>? _findSymbols;
    private readonly Lock _lock = new();
    private readonly Lock _symbolsLock = new();
    private bool _fileSought;
    private LoadedImageFile? _file;
    private bool _unwindRead;
    private UnwindTable? _unwind;
    private bool _exportsRead;
    private SymbolTable? _exports;
    private bool _symbolsRead;
    private SymbolTable? _symbols;

    /// <summary>A module of the dump.</summary>
    /// <param name="info">The module, as the dump records it.</param>
    /// <param name="memory">The dump's memory.</param>
    /// <param name="findFile">Finds the same build of the module's file, for what the dump's memory lacks.</param>
    /// <param name="findSymbols">Finds the names of the module's functions beyond its exports; null to read its exports only.</param>
    /// <param name="size">The size of its image; null for the one the dump records.</param>
    public NativeModule(ModuleInfo info, IDataReader memory, Func<ModuleInfo, LoadedImageFile?> findFile, Func<NativeModule, SymbolTable?>? findSymbols = null, ulong? size = null)
    {
        End = info.ImageBase + (size ?? (ulong)Math.Max(info.ImageSize, 0));
        Info = info;
        _memory = memory;
        _findFile = findFile;
        _findSymbols = findSymbols;
        FileName = DacLocator.FileName(info.FileName);
    }

    public ModuleInfo Info { get; }

    /// <summary>The module's file name, without its folder.</summary>
    public string FileName { get; }

    public ulong Base => Info.ImageBase;

    public ulong End { get; }

    public bool IsPE => Info.Kind == ModuleKind.PortableExecutable;

    public bool IsElf => Info.Kind == ModuleKind.Elf;

    /// <summary>Gets a value indicating whether a read needed the module's file and none of the same build was found.</summary>
    public bool FileMissing { get; private set; }

    public bool Contains(ulong address) => address >= Base && address < End;

    /// <summary>Reads the module's memory at <paramref name="address"/>; false when part of it is neither in the dump nor in the file.</summary>
    public bool TryRead(ulong address, Span<byte> buffer)
    {
        if (_memory.Read(address, buffer) == buffer.Length)
        {
            return true;
        }

        return address >= Base && File() is { } file && file.Read(address - Base, buffer) == buffer.Length;
    }

    public bool TryReadUInt32(ulong address, out uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        bool read = TryRead(address, bytes);
        value = read ? BitConverter.ToUInt32(bytes) : 0;
        return read;
    }

    /// <summary>The module's unwind table, read on first use; null when it has none, or it could not be read.</summary>
    public UnwindTable? Unwind
    {
        get
        {
            lock (_lock)
            {
                if (!_unwindRead)
                {
                    _unwindRead = true;
                    _unwind = IsElf ? ElfUnwindTable.TryRead(this) : IsPE ? PeUnwindTable.TryRead(this) : null;
                }

                return _unwind;
            }
        }
    }

    /// <summary>
    /// The path of the same build of the module's file that reads of what the dump lacks use: on this machine, or in
    /// the symbol cache; null when none was found.
    /// </summary>
    public string? ImagePath => Image()?.Path;

    /// <summary>The functions the module exports, read on first use; null when they could not be read.</summary>
    public SymbolTable? Exports
    {
        get
        {
            lock (_lock)
            {
                if (!_exportsRead)
                {
                    _exportsRead = true;
                    _exports = ExportTable.TryRead(this);
                }

                return _exports;
            }
        }
    }

    /// <summary>
    /// The names of the module's functions from its symbol table, debug file or PDB, found on first use; null when none
    /// was found, and its exports are all that name its functions.
    /// </summary>
    public SymbolTable? Symbols
    {
        get
        {
            // Finding the files reads the module's memory, which takes the other lock, and can download them.
            lock (_symbolsLock)
            {
                if (!_symbolsRead)
                {
                    _symbols = _findSymbols?.Invoke(this);
                    _symbolsRead = true;
                }

                return _symbols;
            }
        }
    }

    /// <summary>
    /// The function that holds <paramref name="address"/>, named by the module's symbols where they were found, else by
    /// its exports; null when neither names one there.
    /// </summary>
    public NativeSymbol? FindSymbol(ulong address) => Symbols?.Find(address, Unwind) ?? Exports?.Find(address, Unwind);

    public void Dispose()
    {
        lock (_lock)
        {
            _file?.Dispose();
        }
    }

    private LoadedImageFile? File()
    {
        lock (_lock)
        {
            LoadedImageFile? file = Image();
            FileMissing |= file is null;
            return file;
        }
    }

    private LoadedImageFile? Image()
    {
        lock (_lock)
        {
            if (!_fileSought)
            {
                _fileSought = true;
                _file = _findFile(Info);
            }

            return _file;
        }
    }
}
