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
    private readonly Lock _lock = new();
    private bool _fileSought;
    private LoadedImageFile? _file;
    private bool _unwindRead;
    private UnwindTable? _unwind;
    private bool _exportsRead;
    private ExportTable? _exports;

    public NativeModule(ModuleInfo info, IDataReader memory, Func<ModuleInfo, LoadedImageFile?> findFile)
    {
        Info = info;
        _memory = memory;
        _findFile = findFile;
        FileName = DacLocator.FileName(info.FileName);
    }

    public ModuleInfo Info { get; }

    /// <summary>The module's file name, without its folder.</summary>
    public string FileName { get; }

    public ulong Base => Info.ImageBase;

    public ulong End => Info.ImageBase + (ulong)Math.Max(Info.ImageSize, 0);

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

    /// <summary>The functions the module exports, read on first use; null when they could not be read.</summary>
    public ExportTable? Exports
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
            if (!_fileSought)
            {
                _fileSought = true;
                _file = _findFile(Info);
            }

            FileMissing |= _file is null;
            return _file;
        }
    }
}
