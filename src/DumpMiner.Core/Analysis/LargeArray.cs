// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;

namespace DumpMiner.Analysis;

/// <summary>
/// A fixed-length array of unmanaged values. A large one lives in a temporary memory-mapped file instead of the
/// process's memory, so the operating system can page it out: the reference graph of a dump of tens of gigabytes can
/// then be built on a machine with less free memory than it needs. The file is deleted when the array is disposed, or
/// at once where the OS allows deleting an open file.
/// </summary>
internal sealed unsafe class LargeArray<T> : MemoryManager<T>
    where T : unmanaged
{
    private readonly T[]? _array;
    private readonly MemoryMappedFile? _file;
    private readonly MemoryMappedViewAccessor? _view;
    private readonly int _length;
    private byte* _pointer;

    private LargeArray(T[] array)
    {
        _array = array;
        _length = array.Length;
    }

    private LargeArray(MemoryMappedFile file, MemoryMappedViewAccessor view, int length)
    {
        _file = file;
        _view = view;
        _length = length;
        byte* pointer = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        _pointer = pointer + view.PointerOffset;
    }

    public int Length => _length;

    /// <summary>Whether the values live in a memory-mapped file.</summary>
    public bool IsMapped => _file is not null;

    public Span<T> Span => _array ?? new Span<T>(_pointer, _length);

    /// <summary>Allocates a zeroed array.</summary>
    public static LargeArray<T> Create(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        long bytes = (long)length * Unsafe.SizeOf<T>();
        if (bytes == 0 || bytes < LargeArrays.MappedBytes)
        {
            return new LargeArray<T>(new T[length]);
        }

        string path = Path.Combine(Path.GetTempPath(), $"dumpminer-{Environment.ProcessId}-{Guid.NewGuid():N}.tmp");
        FileStream stream;
        try
        {
            // Allocated up front: a sparse file on a full disk would fail on a later page write, and kill the process.
            stream = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
                BufferSize = 0,
                Options = FileOptions.DeleteOnClose,
                PreallocationSize = bytes,
            });
        }
        catch (IOException ex)
        {
            throw new IOException($"Cannot reserve {bytes:N0} bytes in the temporary folder {Path.GetTempPath()}: {ex.Message}", ex);
        }

        MemoryMappedFile? file = null;
        try
        {
            stream.SetLength(bytes);
            file = MemoryMappedFile.CreateFromFile(stream, mapName: null, bytes, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: false);
            if (!OperatingSystem.IsWindows())
            {
                // The mapping keeps the data; the name is not needed, and the file then goes away even if the process dies.
                File.Delete(path);
            }

            return new LargeArray<T>(file, file.CreateViewAccessor(0, bytes, MemoryMappedFileAccess.ReadWrite), length);
        }
        catch
        {
            if (file is null)
            {
                stream.Dispose();
            }
            else
            {
                file.Dispose();
            }

            throw;
        }
    }

    /// <summary>A new array with the first <paramref name="length"/> values of this one; this one is disposed.</summary>
    public LargeArray<T> Resize(int length)
    {
        LargeArray<T> resized = Create(length);
        Span[..Math.Min(length, _length)].CopyTo(resized.Span);
        ((IDisposable)this).Dispose();
        return resized;
    }

    public override Span<T> GetSpan() => Span;

    public override MemoryHandle Pin(int elementIndex = 0)
    {
        if (_array is not null)
        {
            return new Memory<T>(_array)[elementIndex..].Pin();
        }

        return new MemoryHandle(_pointer + ((long)elementIndex * Unsafe.SizeOf<T>()));
    }

    public override void Unpin()
    {
    }

    protected override void Dispose(bool disposing)
    {
        if (_view is not null && _pointer is not null)
        {
            _view.SafeMemoryMappedViewHandle.ReleasePointer();
            _pointer = null;
        }

        _view?.Dispose();
        _file?.Dispose();
    }
}

/// <summary>Settings of <see cref="LargeArray{T}"/>.</summary>
internal static class LargeArrays
{
    private const long DefaultMappedBytes = 64L << 20;

    private static readonly AsyncLocal<long?> MappedBytesOverride = new();

    /// <summary>Arrays of at least this many bytes are memory-mapped.</summary>
    public static long MappedBytes => MappedBytesOverride.Value ?? DefaultMappedBytes;

    /// <summary>Maps arrays from <paramref name="bytes"/> bytes in the calling flow until the result is disposed; for tests.</summary>
    public static IDisposable MapFrom(long bytes)
    {
        long? previous = MappedBytesOverride.Value;
        MappedBytesOverride.Value = bytes;
        return new Restore(previous);
    }

    private sealed class Restore(long? previous) : IDisposable
    {
        public void Dispose() => MappedBytesOverride.Value = previous;
    }
}
