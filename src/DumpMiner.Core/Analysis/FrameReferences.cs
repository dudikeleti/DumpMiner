// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Which frame of a thread holds which reference. The runtime reports that from the GC information of the frame's code,
/// and reports nothing of a frame whose information the dump lacks: a heap dump that .NET 10 writes on Windows has only
/// its first bytes for code that was compiled at run time, which is most of a program's own. Of the frame that a thread
/// runs it may report too little, because the information is exact only where a collection can stop the code. What such a
/// frame may hold besides is read from its part of the stack and from the registers it keeps values in, so it can include
/// what the frame no longer uses.
/// </summary>
internal static class FrameReferences
{
    // A frame of compiled code is far smaller than this; only one that allocates on the stack can be larger.
    private const int MaxFrameBytes = 64 * 1024;

    /// <summary>
    /// The words that the thread's frames refer to objects with, each with the stack pointer of its frame, innermost frame
    /// first. Those that the runtime reports are objects. Another is an address in the managed heap that may be no object,
    /// so ask <see cref="ObjectReader.At"/> before asking for its type.
    /// </summary>
    /// <param name="thread">The thread.</param>
    /// <param name="session">Tells of which frames the runtime reports too little; null to take only what it reports.</param>
    public static IEnumerable<(ulong Address, ulong StackPointer, bool Reported)> Of(ClrThread thread, DumpSession? session)
    {
        List<(ulong Address, ulong StackPointer, bool Reported)> references = [];
        foreach (ClrStackRoot root in thread.EnumerateStackRoots())
        {
            if (root.StackFrame is { } frame)
            {
                references.Add((root.Object.Address, frame.StackPointer, Reported: true));
            }
        }

        if (session is not null)
        {
            HashSet<ulong> reported = [.. references.Select(static r => r.StackPointer)];
            ClrStackFrame[] frames =
            [
                .. ThreadWalk.Frames(thread, includeContext: true, maxFrames: ClrMapping.MaxStackDepth).Where(static f => f.Kind == ClrStackFrameKind.ManagedMethod),
            ];
            // The frame that the thread runs need not be the first: one of the runtime's own can stand above it.
            (ulong, ulong)? running = ThreadRegisters.WalkStart(thread.Runtime.DataTarget.DataReader, thread.OSThreadId, new byte[ThreadRegisters.ContextSize]);
            // A recursion repeats one return address thousands of times.
            Dictionary<ulong, (bool Missing, bool Exact)> information = [];
            for (int i = 0; i < frames.Length; i++)
            {
                (ulong instruction, ulong stackPointer) = (frames[i].InstructionPointer, frames[i].StackPointer);
                bool runs = running == (instruction, stackPointer);
                if (!runs && reported.Contains(stackPointer))
                {
                    continue;
                }

                if (!information.TryGetValue(instruction, out (bool Missing, bool Exact) gc))
                {
                    information.Add(instruction, gc = InformationAt(session, thread.Runtime, instruction));
                }

                if (gc.Missing || (runs && !gc.Exact))
                {
                    references.AddRange(Words(thread, frames[i], i + 1 < frames.Length ? frames[i + 1] : null).Select(word => (word, stackPointer, Reported: false)));
                }
            }
        }

        return references.OrderBy(static r => r.StackPointer);
    }

    // Whether the dump lacks the GC information of the code at an address, and whether it is exact for a thread that runs the
    // code there. The runtime's library gives no header of code whose size it cannot read, which the information starts with.
    private static (bool Missing, bool Exact) InformationAt(DumpSession session, ClrRuntime runtime, ulong instruction)
    {
        if (session.Dac is { } dac && dac.CodeHeaderAt(instruction) is not { GCInfo: not 0 })
        {
            return (true, false);
        }

        return GcInfoHeader.Of(session, runtime, instruction) is var (reading, offset)
            ? (reading.Missing, reading.Header?.ReportsRunningCodeAt(offset) != false)
            : (false, true);
    }

    /// <summary>
    /// The bytes at a frame's stack pointer that belong to the method it calls: x64 Windows has every caller keep room there
    /// for four arguments, which the method called may use as it likes.
    /// </summary>
    public static int HomeOfArguments(IDataReader reader) => reader.Architecture == Architecture.X64 && reader.TargetPlatform == OSPlatform.Windows ? 32 : 0;

    // A method saves the registers of its caller among its own words, so those words are the caller's. A register that a
    // caller has with the same value is one that this method leaves alone.
    private static IEnumerable<ulong> Words(ClrThread thread, ClrStackFrame frame, ClrStackFrame? caller)
    {
        IDataReader reader = thread.Runtime.DataTarget.DataReader;
        ulong[] kept = KeptRegisters(reader, frame.Context);
        ulong[] ofCaller = caller is null ? [] : KeptRegisters(reader, caller.Context);
        HashSet<ulong> words = [.. kept.Where((value, i) => i >= ofCaller.Length || ofCaller[i] != value)];

        byte[] registers = new byte[ThreadRegisters.ContextSize];
        if (ThreadRegisters.Pointers(reader, thread.OSThreadId, registers) == (frame.InstructionPointer, frame.StackPointer))
        {
            // The method runs, and can hold anything in any register.
            words.UnionWith(ThreadRegisters.Read(reader, thread.OSThreadId, registers)?.Registers ?? []);
            words.ExceptWith(ofCaller);
        }

        // The outermost method's frame, which native code called, ends above the frame pointer that it saved there.
        int home = HomeOfArguments(reader);
        ulong end = caller?.StackPointer ?? FramePointer(reader, frame.Context);
        if (end > frame.StackPointer)
        {
            byte[] stack = new byte[Math.Min(end - frame.StackPointer, MaxFrameBytes)];
            int read = reader.Read(frame.StackPointer + (ulong)home, stack);
            for (int offset = 0; offset + reader.PointerSize <= read; offset += reader.PointerSize)
            {
                if (ThreadActivity.Word(stack.AsSpan(offset), reader.PointerSize) is var word && !ofCaller.Contains(word))
                {
                    words.Add(word);
                }
            }
        }

        ClrHeap heap = thread.Runtime.Heap;
        return words.Where(word => word % (ulong)reader.PointerSize == 0 && heap.GetSegmentByAddress(word) is not null);
    }

    private static ulong FramePointer(IDataReader reader, ReadOnlySpan<byte> context) => reader.Architecture switch
    {
        Architecture.X64 when MemoryMarshal.TryRead(context, out AMD64Context x64) => x64.Rbp,
        Architecture.X86 when MemoryMarshal.TryRead(context, out X86Context x86) => x86.Ebp,
        _ => 0,
    };

    // The registers that a method has to give back to its caller as they were, in an order that is always the same.
    private static ulong[] KeptRegisters(IDataReader reader, ReadOnlySpan<byte> context)
    {
        switch (reader.Architecture)
        {
            case Architecture.X64 when MemoryMarshal.TryRead(context, out AMD64Context x64):
                ulong[] everywhere = [x64.Rbx, x64.Rbp, x64.R12, x64.R13, x64.R14, x64.R15];
                return reader.TargetPlatform == OSPlatform.Windows ? [.. everywhere, x64.Rsi, x64.Rdi] : everywhere;
            case Architecture.Arm64 when MemoryMarshal.TryRead(context, out Arm64Context arm64):
                return [arm64.X19, arm64.X20, arm64.X21, arm64.X22, arm64.X23, arm64.X24, arm64.X25, arm64.X26, arm64.X27, arm64.X28];
            case Architecture.X86 when MemoryMarshal.TryRead(context, out X86Context x86):
                return [x86.Ebx, x86.Esi, x86.Edi];
            default:
                return [];
        }
    }
}
