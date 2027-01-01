// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using DumpMiner.Native;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>The runtime's walk of a thread's stack, which every reader of a thread's frames goes through.</summary>
internal static class ThreadWalk
{
    /// <summary>The runtime's frame that keeps the registers of an instruction which the processor refused.</summary>
    public const string FaultFrameName = "FaultingExceptionFrame";

    // CONTEXT_EXCEPTION_ACTIVE, the same for every architecture.
    private const uint ExceptionActive = 0x0800_0000;

    /// <summary>Whether a damaged dump lost the stack of <paramref name="thread"/> (see <see cref="LostStacks"/>), so that it has neither frames nor roots.</summary>
    public static bool IsLost(ClrThread thread) => thread.Runtime.DataTarget.DataReader is WalkContextReader walk && walk.LacksStack(thread.OSThreadId);

    /// <summary>What the runtime reports that <paramref name="thread"/> references from its stack and registers; nothing where the dump lost the stack.</summary>
    public static IEnumerable<ClrStackRoot> Roots(ClrThread thread) => IsLost(thread) ? [] : thread.EnumerateStackRoots();

    /// <summary>
    /// The frames the runtime's walk lists for <paramref name="thread"/>, innermost first; none where it finds none, as on a
    /// thread that runs only native code, and where the dump lost the stack. For such a thread ClrMD gives one, from a buffer
    /// that nothing was written to: what was read last into that memory, such as the outermost frame of the thread walked
    /// before, <c>Main</c> among them. A walk starts in managed code only where the thread's registers stand (or those of its
    /// <see cref="ManagedCallers"/>), and otherwise at a frame of the runtime. Where the library cannot walk from the managed
    /// caller, that is the one frame.
    /// </summary>
    /// <param name="thread">The thread.</param>
    /// <param name="includeContext">Whether to read each frame's registers.</param>
    /// <param name="maxFrames">The most frames to read; null for ClrMD's own limit.</param>
    public static IEnumerable<ClrStackFrame> Frames(ClrThread thread, bool includeContext = false, int? maxFrames = null) =>
        IsLost(thread) ? [] : Walked(thread, includeContext, maxFrames) ?? ManagedCaller(thread);

    /// <summary>Whether <see cref="Frames"/> has only the method that called native code, since the library cannot walk from it.</summary>
    public static bool IsManagedCallerOnly(ClrThread thread) => !IsLost(thread) && Walked(thread, includeContext: false, maxFrames: null) is null && ManagedCaller(thread) is not [];

    /// <summary>
    /// Whether managed code called the outermost method that the library lists: it ends the walk there, as where native code did,
    /// when the dump lacks what the runtime keeps of the caller. A heap dump that .NET 8 writes on Windows lacks that of a thread
    /// in cooperative mode.
    /// </summary>
    /// <param name="frames">The frames of the walk, read with their registers.</param>
    /// <param name="dac">The runtime's data access library.</param>
    public static bool IsCalledByManaged(ClrStackFrame[] frames, DacProcess dac)
    {
        if (Environment.GetEnvironmentVariable("PROBEDIAG") is not null && frames is [.., { Kind: ClrStackFrameKind.ManagedMethod } end])
        {
            ClrRuntime r = end.Thread!.Runtime;
            IDataReader m = r.DataTarget.DataReader;
            DacCodeHeader? header = dac.CodeHeaderAt(end.InstructionPointer);
            Console.WriteLine($"DIAG end {end.Method?.Signature} ip {end.InstructionPointer:x} sp {end.StackPointer:x} frames {frames.Length} context {end.Context.Length} header {header?.Kind} {header?.Start:x} {header?.Size:x}");
            if (header is not null && end.Context.Length >= Marshal.SizeOf<AMD64Context>())
            {
                foreach (bool exact in new[] { true, false })
                {
                    var regs = X64Registers.From(MemoryMarshal.Read<AMD64Context>(end.Context));
                    regs.RipIsExact = exact;
                    var step = PeUnwindTable.OfCompiled(m, header.Start, header.Size).Unwind(regs, new StackMemory(m));
                    Console.WriteLine($"DIAG exact {exact} step stop {step.Stop} caller {step.Caller?.Rip:x} sp {step.Caller?.StackPointer:x} method {(step.Caller is { } c ? r.GetMethodByInstructionPointer(c.Rip)?.Signature : null)} compiled {(step.Caller is { } d ? ClrCode.IsCompiledCaller(r, d.Rip) : null)} walk {m.GetType().Name} caller-of-native {(m as WalkContextReader)?.ManagedCaller(end.Thread.OSThreadId)?.Rip:x}");
                }
            }
        }

        if (frames is not [.., { Kind: ClrStackFrameKind.ManagedMethod, Thread.Runtime: { DataTarget.DataReader: { Architecture: Architecture.X64 } memory } runtime } last]
            || last.Context.Length < Marshal.SizeOf<AMD64Context>() || dac.CodeHeaderAt(last.InstructionPointer) is not { Kind: DacJitKind.Jit } code)
        {
            return false;
        }

        var registers = X64Registers.From(MemoryMarshal.Read<AMD64Context>(last.Context));
        registers.RipIsExact = CodeAddress(last, frames.Length > 1 ? frames[^2] : null, dac) == last.InstructionPointer;
        return PeUnwindTable.OfCompiled(memory, code.Start, code.Size).Unwind(registers, new StackMemory(memory)).Caller is { } caller && runtime.GetMethodByInstructionPointer(caller.Rip) is not null;
    }

    // What the library lists; null when that is nothing.
    private static IEnumerable<ClrStackFrame>? Walked(ClrThread thread, bool includeContext, int? maxFrames)
    {
        IEnumerable<ClrStackFrame> frames = maxFrames is { } most ? thread.EnumerateStackTrace(includeContext, most) : thread.EnumerateStackTrace(includeContext);
        return frames.Take(2).ToArray() switch
        {
            [] => null,
            [{ Kind: ClrStackFrameKind.ManagedMethod } only] when !IsWhereItStarts(thread, only) => null,
            _ => frames,
        };
    }

    // The library starts no walk at code whose unwind information the dump lacks, as a heap dump that .NET 8 writes on
    // Windows can. The native frames lead to that code even so, and its method can have a name.
    private static ClrStackFrame[] ManagedCaller(ClrThread thread)
    {
        if (thread.Runtime.DataTarget.DataReader is not WalkContextReader walk
            || walk.ManagedCaller(thread.OSThreadId) is not { } caller
            || thread.Runtime.GetMethodByInstructionPointer(caller.Rip) is not { } method)
        {
            return [];
        }

        byte[] context = new byte[Marshal.SizeOf<AMD64Context>()];
        return walk.GetThreadContext(thread.OSThreadId, AMD64Context.Context | AMD64Context.ContextControl | AMD64Context.ContextInteger, context)
            ? [new ClrStackFrame(thread, context, caller.Rip, caller.StackPointer, ClrStackFrameKind.ManagedMethod, method, frameName: null)]
            : [];
    }

    /// <summary>
    /// The address of the code that <paramref name="frame"/> runs, for its place in the method's IL and source: a caller's
    /// frame stands at the instruction after its call, which can belong to the next line. So does the innermost frame of a
    /// thread that is walked from managed code whose call has not returned (see <see cref="ManagedCallers"/>). A frame whose
    /// own instruction the processor refused stands at that instruction, and the one before it can belong to another line.
    /// Where that cannot be told, the runtime's word counts.
    /// </summary>
    /// <param name="frame">The frame, walked with its registers.</param>
    /// <param name="above">The frame that the walk lists before it; null when it is the innermost.</param>
    /// <param name="dac">The runtime's data access library; null when it is not at hand.</param>
    public static ulong CodeAddress(ClrStackFrame frame, ClrStackFrame? above, DacProcess? dac)
    {
        bool returnsHere = above is null
            ? frame.Thread is { } thread && thread.Runtime.DataTarget.DataReader is WalkContextReader walk && walk.ManagedCaller(thread.OSThreadId) is { RipIsExact: false }
            : !(above.FrameName == FaultFrameName && (Faulted(frame, dac) ?? IsMarked(frame)));
        return returnsHere ? frame.InstructionPointer - 1 : frame.InstructionPointer;
    }

    /// <summary>
    /// Whether the processor refused the instruction that a frame stands at; false when it refused one of a helper that the
    /// method called right before it, such as the write barrier, and null when that cannot be told.
    /// </summary>
    /// <param name="frame">A frame right below one of the runtime named <see cref="FaultFrameName"/>, walked with its registers.</param>
    /// <param name="dac">The runtime's data access library; null when it is not at hand.</param>
    public static bool? Faulted(ClrStackFrame frame, DacProcess? dac)
    {
        ReadOnlySpan<byte> context = frame.Context;
        if (frame.Thread?.Runtime is not { DataTarget.DataReader: { } memory, ClrInfo: var clr })
        {
            return false;
        }

        bool x64 = memory.Architecture == Architecture.X64, windows = memory.TargetPlatform == OSPlatform.Windows, marked = IsMarked(frame);

        // Before .NET 9, the runtime of Windows never has the flag; that of the others leaves it for a stub.
        return x64 && (marked ? !windows : windows && clr.Version.Major is > 0 and < 9) && context.Length >= Marshal.SizeOf<AMD64Context>()
            ? RefusedInstruction.IsOwn(frame, X64Registers.From(MemoryMarshal.Read<AMD64Context>(context)), dac, marked)
            : marked;
    }

    // Whether the runtime says that the method's own instruction was refused. For a helper, it has the method stand after the
    // call, and clears the flag.
    private static bool IsMarked(ClrStackFrame frame)
    {
        int flags = frame.Thread?.Runtime.DataTarget.DataReader.Architecture == Architecture.X64 ? (int)Marshal.OffsetOf<AMD64Context>(nameof(AMD64Context.ContextFlags)) : 0;
        return frame.Context.Length >= flags + sizeof(uint) && (BinaryPrimitives.ReadUInt32LittleEndian(frame.Context[flags..]) & ExceptionActive) != 0;
    }

    // Where the registers cannot be read, as those of an architecture that DumpMiner does not know, the frame is taken as given.
    private static bool IsWhereItStarts(ClrThread thread, ClrStackFrame frame) =>
        ThreadRegisters.WalkStart(thread.Runtime.DataTarget.DataReader, thread.OSThreadId, new byte[ThreadRegisters.ContextSize]) is not { } registers
        || registers == (frame.InstructionPointer, frame.StackPointer);
}
