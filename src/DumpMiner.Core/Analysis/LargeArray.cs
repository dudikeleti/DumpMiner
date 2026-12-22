// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;

namespace DumpMiner.Analysis;

/// <summary>
/// A fixed-length array of unmanaged values. A large one that the free memory cannot comfortably hold lives in a
/// temporary memory-mapped file instead of the process's memory, so the operating system can page it out: the reference
/// graph and dominator tree of a dump of tens of gigabytes can then be built on a machine with less free memory than
/// they need (<see cref="LargeArrays.Maps"/>). The file is deleted when the array is disposed, or at once where the OS
/// allows deleting an open file.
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
    public static LargeArray<T> Create(int length) => Create(length, writePages: true);

    // A large array in memory gets a value written on each of its pages at once: the operating system counts a page as
    // taken only once written, and the next array placed must see this one. A resized one is written by its copy and
    // by the values added later, which may never fill it.
    private static LargeArray<T> Create(int length, bool writePages)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        long bytes = (long)length * Unsafe.SizeOf<T>();
        if (!LargeArrays.Maps(bytes))
        {
            var array = new T[length];
            if (writePages && bytes >= LargeArrays.LargeBytes)
            {
                int step = Math.Max(1, Environment.SystemPageSize / Unsafe.SizeOf<T>());
                for (int i = 0; i < array.Length; i += step)
                {
                    array[i] = default;
                }

                array[^1] = default;
            }

            return new LargeArray<T>(array);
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
        LargeArray<T> resized = Create(length, writePages: false);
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

/// <summary>
/// A list of unmanaged values that grows by doubling a <see cref="LargeArray{T}"/>, so that once large it is memory-mapped
/// as the array is: a search path that follows a linked list of millions of objects, or the objects of a common type,
/// can then be paged out instead of taking the process's memory.
/// </summary>
internal sealed class LargeList<T> : IDisposable
    where T : unmanaged
{
    private const int InitialCapacity = 256;

    private LargeArray<T> _items = LargeArray<T>.Create(InitialCapacity);

    public int Count { get; private set; }

    /// <summary>The values, in the order they were added.</summary>
    public Span<T> Span => _items.Span[..Count];

    /// <summary>The value at <paramref name="index"/>, which must be below <see cref="Count"/>.</summary>
    public ref T this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Count, nameof(index));
            return ref _items.Span[index];
        }
    }

    public void Add(T value)
    {
        if (Count == _items.Length)
        {
            if (Count == Array.MaxLength)
            {
                throw new NotSupportedException($"A list can hold at most {Array.MaxLength:N0} values.");
            }

            _items = _items.Resize((int)Math.Min(Array.MaxLength, 2L * Count));
        }

        _items.Span[Count++] = value;
    }

    /// <summary>Removes the last value.</summary>
    public void RemoveLast()
    {
        ArgumentOutOfRangeException.ThrowIfZero(Count);
        Count--;
    }

    /// <summary>Removes every value, keeping the storage for the next ones.</summary>
    public void Clear() => Count = 0;

    /// <summary>Leaves out the values from <paramref name="count"/> on, which must be at most <see cref="Count"/>.</summary>
    public void Truncate(int count)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, Count);
        Count = count;
    }

    /// <summary>Hands the storage over, holding the values at the start, and leaves the list empty and unusable.</summary>
    public LargeArray<T> Detach()
    {
        LargeArray<T> items = _items;
        _items = LargeArray<T>.Create(0);
        Count = 0;
        return items;
    }

    public void Dispose() => ((IDisposable)_items).Dispose();
}

/// <summary>
/// A list of unmanaged values that grows by one more <see cref="LargeArray{T}"/>: it is never copied, so it takes little
/// more than its values where a <see cref="LargeList{T}"/> takes up to three times as much while it grows. The values are
/// not in one span.
/// </summary>
internal sealed class LargePages<T> : IDisposable
    where T : unmanaged
{
    // Pages large enough to be paged out one by one, for values of 32 bytes and more.
    private const int PageBits = 21;
    private const int PageLength = 1 << PageBits;

    private readonly List<LargeArray<T>> _pages = [];

    // Most lists are short, and grow to a page as a list does.
    private LargeList<T>? _first = new();

    public int Count { get; private set; }

    /// <summary>The value at <paramref name="index"/>, which must be below <see cref="Count"/>.</summary>
    public ref T this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Count, nameof(index));
            return ref _first is not null ? ref _first[index] : ref _pages[index >> PageBits].Span[index & (PageLength - 1)];
        }
    }

    public void Add(T value)
    {
        if (_first is not null)
        {
            _first.Add(value);
            Count++;
            if (Count == PageLength)
            {
                _pages.Add(_first.Detach());
                _first = null;
            }

            return;
        }

        if (Count == Array.MaxLength)
        {
            throw new NotSupportedException($"A list can hold at most {Array.MaxLength:N0} values.");
        }

        if ((Count & (PageLength - 1)) == 0)
        {
            _pages.Add(LargeArray<T>.Create(PageLength));
        }

        _pages[Count >> PageBits].Span[Count & (PageLength - 1)] = value;
        Count++;
    }

    public void Dispose()
    {
        _first?.Dispose();
        foreach (IDisposable page in _pages)
        {
            page.Dispose();
        }
    }
}

/// <summary>Where <see cref="LargeArray{T}"/> keeps its values.</summary>
internal static class LargeArrays
{
    /// <summary>Arrays below this many bytes always live in the process's memory.</summary>
    internal const long LargeBytes = 64L << 20;

    private static readonly AsyncLocal<long?> MappedBytesOverride = new();

    // Bytes of the open dumps.
    private static long s_dumps;

    /// <summary>
    /// Whether an array of <paramref name="bytes"/> goes to a memory-mapped file: when it is large and would take more
    /// than half of the room left. The room is the lesser of what the .NET runtime can still allocate and what the
    /// operating system has free, less the open dumps, whose pages sit in the file cache that the system counts as free
    /// but that the analysis reads again and again. While there is room an array stays in memory, which is faster: the
    /// pages of a mapped file are written to disk as they fill, gigabytes for the dominator tree of a heap of shared
    /// objects. Where there is not, the operating system can page the file out instead of the analysis running out of
    /// memory or reading the dump from disk again.
    /// </summary>
    internal static bool Maps(long bytes) =>
        MappedBytesOverride.Value is { } from
            ? bytes > 0 && bytes >= from
            : bytes >= LargeBytes && bytes > Math.Min(FreeMemory.Runtime(), FreeMemory.System() - Volatile.Read(ref s_dumps)) / 2;

    /// <summary>Counts the <paramref name="bytes"/> of an open dump as taken until the result is disposed.</summary>
    internal static IDisposable KeepRoomFor(long bytes)
    {
        Interlocked.Add(ref s_dumps, bytes);
        return new Release(bytes);
    }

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

    private sealed class Release(long bytes) : IDisposable
    {
        private long _bytes = bytes;

        public void Dispose() => Interlocked.Add(ref s_dumps, -Interlocked.Exchange(ref _bytes, 0));
    }
}
