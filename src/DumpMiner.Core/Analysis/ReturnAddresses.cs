// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Reads the managed methods of a thread's stack from its memory, for a stack the walk does not get through: a call
/// pushes the address it returns to, in the method that made the call. Stack memory also holds stale values and code
/// addresses that no call pushed, so only addresses that follow a call instruction and that the stack holds many times
/// over, as recursion leaves them, are read.
/// </summary>
internal static class ReturnAddresses
{
    private const int ChunkBytes = 64 * 1024;
    private const int PageSize = 4096;

    // Below this a word is a small number, not an address of code.
    private const ulong MinCodeAddress = 0x10000;

    // The longest call instruction looked for before a return address: FF /2 with a SIB byte and a 32-bit displacement.
    private const int MaxCallLength = 7;

    /// <summary>
    /// The managed methods that return addresses on the stack of <paramref name="thread"/> return to, innermost first, of
    /// the addresses the stack holds at least <paramref name="minCount"/> times; empty when the dump does not show where
    /// the thread's stack is.
    /// </summary>
    public static IReadOnlyList<string> Repeated(ClrThread thread, int minCount, CancellationToken cancellationToken)
    {
        ClrRuntime runtime = thread.Runtime;
        IDataReader reader = runtime.DataTarget.DataReader;
        if (Frames(runtime, reader, thread) is not var (start, end))
        {
            return [];
        }

        // Words that point into the stack itself, such as saved frame pointers, are not code.
        Dictionary<ulong, int> counts = [];
        foreach (ulong word in Words(reader, start, end, cancellationToken))
        {
            if (word >= MinCodeAddress && (word < start || word >= end))
            {
                counts[word] = counts.GetValueOrDefault(word) + 1;
            }
        }

        Dictionary<ulong, string> methods = [];
        Span<byte> code = stackalloc byte[MaxCallLength];
        foreach ((ulong address, int count) in counts)
        {
            // The instruction before the return address is the call, which belongs to the calling method even when the
            // call is the method's last instruction.
            if (count >= minCount && runtime.GetMethodByInstructionPointer(address - 1) is { } method && FollowsCall(reader, address, code))
            {
                methods.Add(address, ClrMapping.MethodName(method));
            }
        }

        if (methods.Count == 0)
        {
            return [];
        }

        List<string> names = [];
        foreach (ulong word in Words(reader, start, end, cancellationToken))
        {
            if (methods.TryGetValue(word, out string? name))
            {
                names.Add(name);
            }
        }

        return names;
    }

    /// <summary>
    /// Whether the instruction that ends just before <paramref name="code"/>'s end is a call: on x64 and x86 a relative
    /// call (<c>E8</c>) or an indirect one (<c>FF /2</c>), on Arm64 a <c>BL</c> or a <c>BLR</c>.
    /// </summary>
    /// <param name="architecture">The dump's architecture.</param>
    /// <param name="code">The bytes before a return address: 7 on x64 and x86, 4 on Arm64.</param>
    internal static bool FollowsCall(Architecture architecture, ReadOnlySpan<byte> code) => architecture switch
    {
        Architecture.X64 or Architecture.X86 => FollowsX86Call(code),
        Architecture.Arm64 => code.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(code[^4..]) is var instruction
            && ((instruction & 0xFC000000) == 0x94000000 || (instruction & 0xFFFFFC1F) == 0xD63F0000),
        _ => false,
    };

    // A dump that lacks the code, as a minidump can, cannot tell; the address is then kept on the count alone.
    private static bool FollowsCall(IDataReader reader, ulong address, Span<byte> buffer)
    {
        Span<byte> code = buffer[..(reader.Architecture == Architecture.Arm64 ? 4 : MaxCallLength)];
        return reader.Read(address - (ulong)code.Length, code) != code.Length || FollowsCall(reader.Architecture, code);
    }

    private static bool FollowsX86Call(ReadOnlySpan<byte> code)
    {
        if (code.Length >= 5 && code[^5] == 0xE8)
        {
            return true;
        }

        // FF, then a ModRM byte whose reg field is 2, then the SIB byte and displacement the ModRM byte calls for.
        for (int length = 2; length <= code.Length; length++)
        {
            byte modRM = code[^(length - 1)];
            if (code[^length] == 0xFF && ((modRM >> 3) & 7) == 2 && IndirectCallLength(modRM, length > 2 ? code[^(length - 2)] : (byte)0) == length)
            {
                return true;
            }
        }

        return false;
    }

    private static int IndirectCallLength(byte modRM, byte sib)
    {
        int mod = modRM >> 6;
        int rm = modRM & 7;
        int length = rm == 4 ? 3 : 2;
        return (mod, rm) switch
        {
            (3, _) => 2,
            (1, _) => length + 1,
            (2, _) => length + 4,
            (_, 5) => 6,
            (_, 4) when (sib & 7) == 5 => length + 4,
            _ => length,
        };
    }

    /// <summary>
    /// Where the thread's frames are: from its stack pointer up to the base of its stack. The Linux runtime handles a
    /// stack overflow on the thread's alternate signal stack, where the dump then saves the thread's registers; the frames
    /// then fill the thread's stack from its lowest address. Null when the dump holds no registers for the thread or does
    /// not show where its stack is.
    /// </summary>
    private static (ulong Start, ulong End)? Frames(ClrRuntime runtime, IDataReader reader, ClrThread thread)
    {
        byte[] context = new byte[ThreadRegisters.ContextSize];
        if (ThreadRegisters.Read(reader, thread.OSThreadId, context) is not var (stackPointer, _) || Bounds(runtime, reader, thread, context) is not var (stackBase, stackLimit))
        {
            return null;
        }

        return stackLimit <= stackPointer && stackPointer < stackBase ? (stackPointer, stackBase) : (stackLimit, stackBase);
    }

    /// <summary>
    /// The base and the limit of the thread's stack: from its environment block in a Windows dump, else where the runtime
    /// caches them in its native thread object (see <see cref="HeapGraph.FindCachedStackBounds"/>).
    /// </summary>
    private static (ulong Base, ulong Limit)? Bounds(ClrRuntime runtime, IDataReader reader, ClrThread thread, byte[] context)
    {
        if (IsStack(thread.StackBase, thread.StackLimit))
        {
            return (thread.StackBase, thread.StackLimit);
        }

        List<(ulong ThreadAddress, ulong StackPointer)> threads = [];
        foreach (ClrThread other in runtime.Threads)
        {
            if (other is { IsAlive: true, OSThreadId: not 0 } && ThreadRegisters.Read(reader, other.OSThreadId, context) is var (stackPointer, _))
            {
                threads.Add((other.Address, stackPointer));
            }
        }

        return HeapGraph.FindCachedStackBounds(reader, runtime, threads) is { } offsets
            && reader.ReadPointer(thread.Address + (ulong)offsets.BaseOffset, out ulong stackBase)
            && reader.ReadPointer(thread.Address + (ulong)offsets.LimitOffset, out ulong stackLimit)
            && IsStack(stackBase, stackLimit)
                ? (stackBase, stackLimit)
                : null;

        static bool IsStack(ulong stackBase, ulong stackLimit) => stackLimit != 0 && stackBase > stackLimit && stackBase - stackLimit <= HeapGraph.MaxStackBytes;
    }

    /// <summary>The pointer-sized words from <paramref name="start"/> to <paramref name="end"/>, without the pages the dump lacks.</summary>
    private static IEnumerable<ulong> Words(IDataReader reader, ulong start, ulong end, CancellationToken cancellationToken)
    {
        int pointerSize = reader.PointerSize;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(ChunkBytes);
        try
        {
            ulong address = start & ~(ulong)(pointerSize - 1);
            while (address < end)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = reader.Read(address, buffer.AsSpan(0, (int)Math.Min(ChunkBytes, end - address))) / pointerSize * pointerSize;
                if (read == 0)
                {
                    address = (address & ~(ulong)(PageSize - 1)) + PageSize;
                    continue;
                }

                for (int offset = 0; offset < read; offset += pointerSize)
                {
                    yield return pointerSize == sizeof(ulong)
                        ? BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(offset))
                        : BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset));
                }

                address += (ulong)read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
