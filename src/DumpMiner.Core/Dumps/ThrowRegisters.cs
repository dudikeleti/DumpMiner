// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// Gives the runtime's data access library the registers of the code that threw an exception. Until it is handled, a frame
/// of the runtime (<c>SoftwareExceptionFrame</c>) on the thread's stack points to where each of them was saved. Up to .NET 10
/// the library follows these addresses of the dump in its own process when it reads what the stack references, and so
/// crashes the process that asked, as SOS's <c>gcroot</c> does, or reports what happens to be there. .NET 11's library reads
/// them from the dump. For the earlier ones, the frame is read with addresses in this process, where the registers' values are.
/// </summary>
internal sealed unsafe class ThrowRegisters
{
    // The frame starts with its kind, the next frame and the return address. The pointers come next, and then a CONTEXT.
    private const int ReturnAddressOffset = 2 * sizeof(ulong);
    private const int PointersOffset = 3 * sizeof(ulong);
    private const int LeastFrameSize = 1024;

    private const int FirstMajorVersionThatReadsThem = 11;

    // The registers are saved by the runtime's code for a throw, which holds the frame itself, or in the frame.
    private const ulong MaxDistance = 0x100000;

    private const int PageSize = 4096;

    // Of the places tried for the values. Each is larger than the one before, so that the last ones are far from all others.
    private const int LargestPlace = 4 * 1024 * 1024;

    private readonly Dictionary<ulong, int> _frames;
    private readonly int[] _slots;
    private readonly ulong* _place;
    private readonly ulong* _values;
    private readonly int _count;

    private ThrowRegisters(Dictionary<ulong, int> frames, int[] slots, IDataReader dump, List<ulong> values)
    {
        (_frames, _slots, _count) = (frames, slots, values.Count);
        _place = PlaceFor(dump, values.Count, out _values);
        CollectionsMarshal.AsSpan(values).CopyTo(new Span<ulong>(_values, _count));
    }

    ~ThrowRegisters() => NativeMemory.Free(_place);

    /// <summary>The name of the runtime's frame below the code that threw an exception.</summary>
    public const string FrameName = "SoftwareExceptionFrame";

    /// <summary>
    /// The registers in the frames of the threads of <paramref name="runtime"/> that throw; null when no thread does, its
    /// frame is not laid out as in .NET 10, or the runtime's library reads them itself. A thread has such a frame before the
    /// runtime notes its exception, so the frames are looked for on every thread.
    /// </summary>
    /// <param name="runtime">The runtime.</param>
    /// <param name="lostStacks">The threads whose stacks the dump lost.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public static ThrowRegisters? Find(ClrRuntime runtime, IReadOnlySet<uint> lostStacks, CancellationToken cancellationToken)
    {
        // Of an unknown version, the frame is read this way too, which is right for .NET 11 as well.
        if (ObjectHeaders.MajorVersion(DumpSession.ProductVersion(runtime.ClrInfo.ModuleInfo.FileName), runtime.ClrInfo.Version) is >= FirstMajorVersionThatReadsThem and < int.MaxValue)
        {
            return null;
        }

        IDataReader dump = runtime.DataTarget.DataReader;
        int[] slots = SavedRegisters(dump);
        if (slots.Length == 0)
        {
            return null;
        }

        Dictionary<ulong, int> frames = [];
        List<ulong> values = [];
        foreach (ulong frame in DacProcess.RuntimeFrames(runtime, runtime.Threads.Where(t => t.IsAlive && !lostStacks.Contains(t.OSThreadId)), FrameName))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Values(dump, frame, slots) is { } saved && frames.TryAdd(frame, values.Count))
            {
                values.AddRange(saved);
            }
        }

        return frames.Count > 0 ? new ThrowRegisters(frames, slots, dump, values) : null;
    }

    /// <summary>Reads the memory of <paramref name="dump"/>, and the values that the frames' pointers lead to.</summary>
    public int Read(IDataReader dump, ulong address, Span<byte> buffer)
    {
        // It reads each value by itself. What else the dump holds there is the dump's, if it does (see PlaceFor).
        ulong offset = address - (ulong)_values;
        if (buffer.Length == sizeof(ulong) && address >= (ulong)_values && offset < (ulong)_count * sizeof(ulong) && offset % sizeof(ulong) == 0)
        {
            MemoryMarshal.Write(buffer, _values[offset / sizeof(ulong)]);
            return sizeof(ulong);
        }

        int read = dump.Read(address, buffer);
        // The library reads the frame as a whole. A read of a part of it, or from another place, gets what the dump holds.
        if (read >= LeastFrameSize && _frames.TryGetValue(address, out int first))
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                MemoryMarshal.Write(buffer[(PointersOffset + _slots[i] * sizeof(ulong))..], (ulong)(_values + first + i));
            }
        }

        return read;
    }

    // Where the pointers to the registers that a call preserves are in a KNONVOLATILE_CONTEXT_POINTERS: on x64 the 16 vector
    // registers come first, and then Rax, Rcx, Rdx, Rbx, Rsp, Rbp, Rsi, Rdi and R8 to R15; on Arm64 X19 to X28, Fp and Lr.
    private static int[] SavedRegisters(IDataReader dump) => dump.Architecture switch
    {
        Architecture.X64 when dump.TargetPlatform == OSPlatform.Windows => [16 + 3, 16 + 5, 16 + 6, 16 + 7, 16 + 12, 16 + 13, 16 + 14, 16 + 15],
        Architecture.X64 => [16 + 3, 16 + 5, 16 + 12, 16 + 13, 16 + 14, 16 + 15],
        Architecture.Arm64 => [.. Enumerable.Range(0, 12)],
        _ => [],
    };

    private static ulong[]? Values(IDataReader dump, ulong frame, int[] slots)
    {
        ulong[] values = new ulong[slots.Length];
        for (int i = 0; i < slots.Length; i++)
        {
            bool isSaved = dump.ReadPointer(frame + PointersOffset + (ulong)slots[i] * sizeof(ulong), out ulong at) && at > frame && at - frame <= MaxDistance;
            if (!(isSaved && dump.ReadPointer(at, out values[i])) && !TryReadKept(dump, frame, slots[i], out values[i]))
            {
                return null;
            }
        }

        return values;
    }

    // The value of a register in the frame's CONTEXT, which the runtime wrote with the pointers. Only the pointers lead to what
    // the GC has written since. The CONTEXT starts at the first multiple of 16 bytes after the pointers, which take 256 bytes
    // on x64 and 160 on Arm64.
    private static bool TryReadKept(IDataReader dump, ulong frame, int slot, out ulong value)
    {
        value = 0;
        (ulong context, int firstSlot, int instructionPointer) = dump.Architecture == Architecture.X64
            ? (frame + 288, 0x78 - 16 * sizeof(ulong), 0xf8)
            : (frame + 192, 0xa0, 0x108);
        return dump.ReadPointer(frame + ReturnAddressOffset, out ulong returnAddress) && returnAddress != 0
            && dump.ReadPointer(context + (ulong)instructionPointer, out ulong kept) && kept == returnAddress
            && dump.ReadPointer(context + (ulong)(firstSlot + slot * sizeof(ulong)), out value);
    }

    // The library also reads the values as if from the dump, so they are best where the dump holds nothing. The heap of the GC
    // is no such place: on macOS, two processes often have theirs at the same address. Where all places tried are taken, the
    // last one is used all the same, since without one the library ends this process.
    private static ulong* PlaceFor(IDataReader dump, int count, out ulong* values)
    {
        List<nint> taken = [];
        try
        {
            for (int length = count; ; length *= 8)
            {
                ulong* place = (ulong*)NativeMemory.Alloc((nuint)length, sizeof(ulong));
                for (int first = 0; first + count <= length; first += PageSize / sizeof(ulong))
                {
                    values = place + first;
                    if (!HoldsAny(dump, (ulong)values, (ulong)count * sizeof(ulong)))
                    {
                        return place;
                    }
                }

                if (length > LargestPlace / sizeof(ulong))
                {
                    values = place;
                    return place;
                }

                // Kept until the search ends, so that the next one is elsewhere.
                taken.Add((nint)place);
            }
        }
        finally
        {
            taken.ForEach(static p => NativeMemory.Free((void*)p));
        }
    }

    private static bool HoldsAny(IDataReader dump, ulong start, ulong length)
    {
        for (ulong at = start; at < start + length; at += PageSize)
        {
            if (dump.Read(at, out byte _))
            {
                return true;
            }
        }

        return dump.Read(start + length - 1, out byte _);
    }
}
