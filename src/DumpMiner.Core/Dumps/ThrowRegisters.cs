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
internal sealed class ThrowRegisters
{
    // The frame starts with its kind, the next frame and the return address. The pointers come next, and then a CONTEXT.
    private const int PointersOffset = 3 * sizeof(ulong);
    private const int LeastFrameSize = 1024;

    private const int FirstMajorVersionThatReadsThem = 11;

    // The registers are saved by the runtime's code for a throw, which holds the frame itself, or in the frame.
    private const ulong MaxDistance = 0x100000;

    private readonly Dictionary<ulong, int> _frames;
    private readonly int[] _slots;
    private readonly ulong[] _values;
    private readonly ulong _start;

    private ThrowRegisters(Dictionary<ulong, int> frames, int[] slots, ulong[] values)
    {
        (_frames, _slots, _values) = (frames, slots, values);
        _start = AddressOf(values);
    }

    /// <summary>The name of the runtime's frame below the code that threw an exception.</summary>
    public const string FrameName = "SoftwareExceptionFrame";

    /// <summary>
    /// The registers in the frames of the threads of <paramref name="runtime"/> that throw; null when no thread does, its
    /// frame is not laid out as in .NET 10, or the runtime's library reads them itself.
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
        Dictionary<ulong, int> frames = [];
        List<ulong> values = [];
        foreach (ClrThread thread in slots.Length == 0 ? [] : runtime.Threads.Where(t => t.IsAlive && (t.LastThrown is not null || t.LostItsException) && !lostStacks.Contains(t.OSThreadId)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (ClrStackFrame frame in ThreadWalk.Frames(thread).Where(static f => f is { Kind: ClrStackFrameKind.Runtime, FrameName: FrameName }))
            {
                if (Values(dump, frame.StackPointer, slots) is { } saved && frames.TryAdd(frame.StackPointer, values.Count))
                {
                    values.AddRange(saved);
                }
            }
        }

        if (Environment.GetEnvironmentVariable("THROWDIAG") is not null && slots.Length > 0)
        {
            foreach (ClrThread thread in runtime.Threads.Where(static t => t.IsAlive))
            {
                foreach (ClrStackFrame frame in thread.EnumerateStackTrace().Where(static f => f is { Kind: ClrStackFrameKind.Runtime, FrameName: FrameName }))
                {
                    if (frames.ContainsKey(frame.StackPointer))
                    {
                        Console.Error.WriteLine($"THROW kept thread {thread.OSThreadId:x} frame {frame.StackPointer:x}");
                        continue;
                    }

                    string at = string.Join(' ', slots.Select(i => dump.ReadPointer(frame.StackPointer + PointersOffset + (ulong)i * sizeof(ulong), out ulong p) ? $"{(long)(p - frame.StackPointer):x}{(dump.ReadPointer(p, out _) ? "" : "!")}" : "?"));
                    Console.Error.WriteLine($"THROW LEFT OUT thread {thread.OSThreadId:x} frame {frame.StackPointer:x} thrown {thread.LastThrown is not null} lost {thread.LostItsException} lostStack {lostStacks.Contains(thread.OSThreadId)} walked {ThreadWalk.Frames(thread).Any(f => f.StackPointer == frame.StackPointer && f.Kind == ClrStackFrameKind.Runtime)} saved at {at}");
                }
            }

            ulong[] probe = GC.AllocateUninitializedArray<ulong>(Math.Max(values.Count, 1), pinned: true);
            Console.Error.WriteLine($"THROW frames {frames.Count} copy at {AddressOf(probe):x} taken {dump.Read(AddressOf(probe), out byte _)}");
            GC.KeepAlive(probe);
        }

        if (frames.Count == 0)
        {
            return null;
        }

        // The library also reads the values as if from the dump, so they have to be where the dump holds nothing.
        ulong[] copy = GC.AllocateUninitializedArray<ulong>(values.Count, pinned: true);
        values.CopyTo(copy);
        return dump.Read(AddressOf(copy), out byte _) ? null : new ThrowRegisters(frames, slots, copy);
    }

    /// <summary>Reads the memory of <paramref name="dump"/>, and the values that the frames' pointers lead to.</summary>
    public int Read(IDataReader dump, ulong address, Span<byte> buffer)
    {
        ReadOnlySpan<byte> values = MemoryMarshal.AsBytes(_values.AsSpan());
        if (address >= _start && address - _start < (ulong)values.Length)
        {
            values = values[(int)(address - _start)..];
            int length = Math.Min(values.Length, buffer.Length);
            values[..length].CopyTo(buffer);
            return length;
        }

        int read = dump.Read(address, buffer);
        // The library reads the frame as a whole. A read of a part of it, or from another place, gets what the dump holds.
        if (read >= LeastFrameSize && _frames.TryGetValue(address, out int first))
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                MemoryMarshal.Write(buffer[(PointersOffset + _slots[i] * sizeof(ulong))..], _start + (ulong)(first + i) * sizeof(ulong));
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
            if (!dump.ReadPointer(frame + PointersOffset + (ulong)slots[i] * sizeof(ulong), out ulong at) || at <= frame || at - frame > MaxDistance || !dump.ReadPointer(at, out values[i]))
            {
                return null;
            }
        }

        return values;
    }

    private static ulong AddressOf(ulong[] pinned) => (ulong)Marshal.UnsafeAddrOfPinnedArrayElement(pinned, 0);
}
