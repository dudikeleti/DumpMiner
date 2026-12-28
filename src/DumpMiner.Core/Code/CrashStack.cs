// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>What made the innermost method of a crash stop.</summary>
internal enum CrashStop
{
    /// <summary>The processor refused the instruction, and the runtime made an exception of it.</summary>
    Fault,

    /// <summary>
    /// What the method called was refused memory: a stub between it and the method it calls, the object of the call; or a
    /// helper of the runtime, such as the write barrier, the address that it was told to store a reference at.
    /// </summary>
    FaultInCall,

    /// <summary>Code threw the exception.</summary>
    Throw,
}

/// <summary>The frames an exception went through, from the one that threw it on, with what the thread's stack still holds of them.</summary>
internal sealed class CrashStack
{
    // The collector makes regions of 1, 2 or 4 MiB, by how much memory it may reserve.
    private const ulong SmallestRegion = 1 << 20;
    private const int FirstVersionWithRegions = 7;
    private const int FirstVersionThatKeepsStarts = 9;

    private CrashStack(IReadOnlyList<CrashFrame> frames, CrashStop stop)
    {
        Frames = frames;
        Stop = stop;
    }

    /// <summary>The frames, innermost first. While the thread is still where it threw, they go on to the thread's start.</summary>
    public IReadOnlyList<CrashFrame> Frames { get; }

    public CrashStop Stop { get; }

    /// <summary>The frame at a position; null past the last one.</summary>
    public CrashFrame? this[int index] => index >= 0 && index < Frames.Count ? Frames[index] : null;

    /// <summary>The frames of an exception; null when it has none, or the method that threw or what the processor refused in it is not known.</summary>
    /// <param name="session">The open dump.</param>
    /// <param name="runtime">The runtime.</param>
    /// <param name="code">Reads the methods' IL.</param>
    /// <param name="exception">The exception.</param>
    /// <param name="thread">The thread that threw it; null when it is not known.</param>
    public static CrashStack? Read(DumpSession session, ClrRuntime runtime, CodeReader code, ClrException exception, ClrThread? thread)
    {
        List<ClrStackFrame> recorded = [.. ExceptionStack.Frames(exception)];
        if (recorded is not [{ Method: { } thrower } first, ..])
        {
            return null;
        }

        IReadOnlyList<DacFrame> live = thread is null ? [] : session.Dac?.Frames(thread.OSThreadId) ?? [];
        int at = live.Index().Where(f => f.Item.StackPointer == first.StackPointer && f.Item.InstructionPointer - first.InstructionPointer <= 1)
            .Select(static f => f.Index).DefaultIfEmpty(-1).First();
        ClrStackFrame[] walked = at < 0 || live[at].RuntimeFrame == 0 ? [] : [.. ThreadWalk.Frames(thread!, includeContext: true)];
        int above = Array.FindIndex(walked, f => f.Kind == ClrStackFrameKind.Runtime && f.StackPointer == live[at].RuntimeFrame);
        string? runtimeFrame = above < 0 ? null : walked[above].FrameName;

        NativeCode? native = NativeCode.At(session, runtime, thrower.Type.Module, first.InstructionPointer + 1, returns: true);
        ulong? refused = Refused(session, runtime, code, first.InstructionPointer, native, runtimeFrame);
        if (runtimeFrame == ThreadWalk.FaultFrameName && above + 1 < walked.Length && walked[above + 1].InstructionPointer == live[at].InstructionPointer)
        {
            switch (ThreadWalk.Faulted(walked[above + 1], session.Dac))
            {
                case true:
                    refused = live[at].InstructionPointer;
                    break;
                case false:
                    refused = null;
                    break;
                case null when refused is null && native is not null && !MayFollowStub(session, runtime, code, native, live[at].InstructionPointer):
                    refused = live[at].InstructionPointer;
                    break;
                case null when refused is null:
                    return null;
            }
        }

        bool exact = refused is not null;
        CrashStop stop = exact ? CrashStop.Fault
            : runtimeFrame is null || runtimeFrame == ThrowRegisters.FrameName || runtimeFrame.StartsWith(HeapGraph.HelperFrame, StringComparison.Ordinal) ? CrashStop.Throw
            : CrashStop.FaultInCall;

        List<CrashFrame> frames = [];

        bool collected = thread is not null && IsCollectedSince(runtime, exception, thread);
        StaleObjects Stale(ClrMethod method, ulong address) => !collected ? StaleObjects.None
            : frames.Count > 0 || IsInterruptible(session, runtime, code, method, address) ? StaleObjects.InRegisters
            : StaleObjects.InRegistersAndStack;

        if (at >= 0)
        {
            foreach ((int index, DacFrame frame) in live.Index().Skip(at))
            {
                bool faulted = frames.Count == 0 && exact;
                if ((frames.Count == 0 ? thrower : MethodAt(index)) is not { } method)
                {
                    // The dump does not tell which method this is: the next frame did not call the last one.
                    break;
                }

                // The frame of a fault has every register, also when a helper that the method called was refused.
                bool allRegisters = frames.Count == 0 && (exact || runtimeFrame == ThreadWalk.FaultFrameName);
                frames.Add(new CrashFrame(session, runtime, code, method, frame.InstructionPointer, faulted, faulted ? session.Dac!.AtFault(thread!.OSThreadId, frame) : frame, allRegisters, Stale(method, frame.InstructionPointer), IsResumer(MethodAt(index + 1)),
                    faulted ? address => session.Dac!.MarkedWithin(thread!.OSThreadId, frame, address) : null));
            }
        }
        else
        {
            foreach (ClrStackFrame frame in recorded.TakeWhile(static f => f.Method is not null))
            {
                bool faulted = frames.Count == 0 && exact;
                frames.Add(new CrashFrame(session, runtime, code, frame.Method!, faulted ? refused!.Value : frame.InstructionPointer + 1, faulted, null, faulted, StaleObjects.None, resumed: false));
            }
        }

        return new CrashStack(frames, stop);

        ClrMethod? MethodAt(int index) => index < live.Count ? runtime.GetMethodByInstructionPointer(live[index].InstructionPointer - 1) : null;

        // The runtime calls a method that it suspended again from a stub of its own, whose name a minidump of Windows lacks.
        static bool IsResumer(ClrMethod? caller) => caller?.Name is null or "IL_STUB_AsyncResume";
    }

    // Whether there has been a garbage collection since the method stopped. The exception was made after that, so that one which
    // outlived a collection shows it. A collection also takes the memory away that a thread allocates from.
    private static bool IsCollectedSince(ClrRuntime runtime, ClrException exception, ClrThread thread)
    {
        ulong next = thread.AllocationContext.Start;
        if (next == 0)
        {
            return true;
        }

        if (runtime.Heap.GetSegmentByAddress(exception.Address) is { } segment)
        {
            return segment.GetGeneration(exception.Address) is not (Generation.Generation0 or Generation.Unknown);
        }

        // A minidump of Windows does not say where the heap's segments are. With regions, what outlives a collection is in
        // another one than what the program allocates after it.
        return exception.Address >= next || exception.Address / SmallestRegion != next / SmallestRegion || !UsesRegions(runtime);
    }

    // The runtime's own collector uses regions since .NET 7; clrgc is the one that still has segments.
    private static bool UsesRegions(ClrRuntime runtime) => runtime.ClrInfo is { Flavor: ClrFlavor.Core } clr
        && MajorVersion(clr) >= FirstVersionWithRegions
        && !runtime.DataTarget.EnumerateModules().Any(static m => Path.GetFileNameWithoutExtension(m.FileName.Replace('\\', '/')).Equals("clrgc", StringComparison.OrdinalIgnoreCase));

    private static int MajorVersion(ClrInfo clr) => ObjectHeaders.MajorVersion(DumpSession.ProductVersion(clr.ModuleInfo.FileName), clr.Version);

    // Whether a collection reports what the method that threw holds. The compiler makes all code of a debug build interruptible.
    private static bool IsInterruptible(DumpSession session, ClrRuntime runtime, CodeReader code, ClrMethod method, ulong address) =>
        GcInfoHeader.Of(session, runtime, address) is ({ Header: { } header }, var offset) ? header.IsInterruptibleAt(offset) : code.Compiled.BuiltForDebugging(method.Type.Module);

    /// <summary>
    /// The instruction that was refused, by the address that the exception kept; null when that is inside a call. Since
    /// .NET 9 it is where the instruction starts, and before that the byte ahead of it, as it is of the end of a call.
    /// </summary>
    private static ulong? Refused(DumpSession session, ClrRuntime runtime, CodeReader code, ulong kept, NativeCode? native, string? runtimeFrame)
    {
        // Of a part of the code, only that a call ends there can be seen, and the frame on the stack tells more.
        if (native is null || (!native.IsWhole && runtimeFrame is not null))
        {
            return null;
        }

        // Of a part that is only read from the next byte on, nothing shows that an instruction starts there.
        if (!native.IsWhole && native.Instructions[0].IP == kept + 1)
        {
            return RefusedInstruction.MayFollowCall(session, kept + 1) ? null : MajorVersion(runtime.ClrInfo) >= FirstVersionThatKeepsStarts ? kept : kept + 1;
        }

        // What takes one byte, such as the one that widens a number ahead of its division, is never refused for a value.
        bool startsNext = native.IndexOf(kept + 1) >= 0;
        if (native.IndexOf(kept) is >= 0 and var index && !(startsNext && native.Instructions[index].Length == 1))
        {
            // Outside of Windows it is also where a call ends that led to a stub.
            return session.Target.DataReader.TargetPlatform != OSPlatform.Windows && native.IndexBefore(kept) is >= 0 and var last && native.IsCall(last) && TailCalls.MayEndInStub(runtime, code, native, last) ? null : kept;
        }

        bool endsCall = native.IndexBefore(kept + 1) is >= 0 and var before && native.IsCall(before);
        return endsCall || (native.IsWhole && !startsNext) ? null : startsNext ? kept + 1 : kept;
    }

    // Whether a call ends at an address that can have led to a stub which finds the method of an interface: outside of Windows,
    // the runtime then keeps the address as if the method's own instruction there was refused.
    private static bool MayFollowStub(DumpSession session, ClrRuntime runtime, CodeReader code, NativeCode native, ulong address) =>
        session.Target.DataReader.TargetPlatform == OSPlatform.Windows || native.IndexBefore(address) is not (>= 0 and var last) || !native.IsCall(last) || TailCalls.MayEndInStub(runtime, code, native, last);

    /// <summary>
    /// The frame that called the one at a position. The code of a handler runs as a method of its own above the frame of
    /// the method it belongs to, which has the call.
    /// </summary>
    public int CallerOf(int index)
    {
        CrashFrame frame = Frames[index];
        if (frame.IsInHandler)
        {
            for (int i = index + 1; i < Frames.Count; i++)
            {
                if (Frames[i].Method.MethodDesc == frame.Method.MethodDesc)
                {
                    return i + 1;
                }
            }
        }

        return index + 1;
    }

    /// <summary>Whether a frame's method is the program's own.</summary>
    public static bool IsProgram(CrashFrame frame) => RuleSupport.IsProgramFrame(ClrMapping.MethodName(frame.Method), ClrMapping.FileName(frame.Method.Type.Module.Name));
}
