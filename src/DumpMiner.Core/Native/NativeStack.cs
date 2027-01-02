// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Native;

/// <summary>
/// A thread's whole stack: the frames the runtime's walk lists, with the native frames between and around them, as a
/// native debugger's <c>k</c> shows them with SOS's <c>clrstack -f</c>.
/// </summary>
/// <remarks>
/// <para>
/// Native code is unwound from every point where its registers are known: the registers the dump saved for the
/// thread, those the runtime recorded at each of its transition frames, where managed code returns to native code,
/// and those of the native caller of the outermost managed frame, where the module that holds the frame's precompiled
/// code has its unwind information. Each run of native frames ends where unwinding reaches managed code, which the
/// runtime's walk lists, or at the stack's first frame.
/// </para>
/// <para>
/// Frames are ordered by stack address, innermost first; the runtime's frames keep their order. The frames of a signal
/// handler that runs on a stack of its own come first, whichever of the thread's stack that stack lies above. Where
/// unwinding cannot go on, no frame is guessed: the last frame found says why with an <see cref="UnwindNote"/>.
/// </para>
/// </remarks>
internal static class NativeStack
{
    /// <summary>Most native frames read in one run.</summary>
    public const int MaxNativeFrames = 1024;

    // The most registers that a stub of the runtime saves on the stack while it looks for the code to jump to.
    private const ulong MaxWordsSavedByStub = 2;

    private static readonly int ContextSize = Marshal.SizeOf<AMD64Context>();

    /// <summary>Whether native frames of a dump of <paramref name="reader"/>'s platform are unwound.</summary>
    public static bool Supports(IDataReader reader) =>
        reader.Architecture == Architecture.X64 && reader.TargetPlatform is var os && (os == OSPlatform.Windows || os == OSPlatform.Linux);

    /// <summary>The entries of the thread's stack, innermost first.</summary>
    /// <param name="modules">The dump's modules.</param>
    /// <param name="memory">The dump's memory.</param>
    /// <param name="runtime">The runtime, which knows managed code; null when none was opened.</param>
    /// <param name="osThreadId">The thread's operating system ID.</param>
    /// <param name="frames">The frames the runtime's walk lists, innermost first, read with their registers.</param>
    /// <param name="cut">Whether the runtime's walk stopped before the outermost frame, so managed code called the last of <paramref name="frames"/>.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    public static IReadOnlyList<StackEntry> Read(
        NativeModuleSet modules, IDataReader memory, ClrRuntime? runtime, uint osThreadId, IReadOnlyList<ClrStackFrame> frames, bool cut, CancellationToken cancellationToken) =>
        Read(modules, memory, runtime, osThreadId, frames, cut, reachedManaged: null, cancellationToken);

    /// <summary>
    /// The registers of the managed code that called the native code the thread runs, as its call returns to them; null when
    /// the thread runs managed code, or when unwinding reaches none.
    /// </summary>
    public static X64Registers? ManagedCaller(NativeModuleSet modules, IDataReader memory, ClrRuntime runtime, uint osThreadId, CancellationToken cancellationToken)
    {
        X64Registers? caller = null;
        Read(modules, memory, runtime, osThreadId, [], cut: false, registers => caller ??= registers, cancellationToken);
        return caller;
    }

    /// <summary>
    /// Whether the thread runs none of .NET's code: unwinding from where it stopped leads through the runtime, or other native
    /// code, to the function of the operating system that starts threads. False when that cannot be told.
    /// </summary>
    public static bool RunsNativeCodeOnly(NativeModuleSet modules, IDataReader memory, ClrRuntime runtime, uint osThreadId, CancellationToken cancellationToken)
    {
        if (!Supports(memory))
        {
            return false;
        }

        // A zero that a damaged dump has in place of a return address looks like the end too, but is not in such a library.
        NativeEntry[] frames = [.. Read(modules, memory, runtime, osThreadId, [], cut: false, cancellationToken).Cast<NativeEntry>()];
        HashSet<ulong> managed = [.. runtime.EnumerateModules().Select(static m => m.ImageBase)];
        return frames.All(f => f is { Note: null, Module: { } module } && !managed.Contains(module.Base))
            && frames is [.., { Module.FileName: var outermost }] && NativeWait.IsSystemLibrary(outermost)
            && frames.Any(static f => !NativeWait.IsSystemLibrary(f.Module!.FileName));
    }

    private static List<StackEntry> Read(
        NativeModuleSet modules, IDataReader memory, ClrRuntime? runtime, uint osThreadId, IReadOnlyList<ClrStackFrame> frames, bool cut, Action<X64Registers>? reachedManaged, CancellationToken cancellationToken)
    {
        var stack = new StackMemory(memory);
        HashSet<ulong> managedStackPointers = [.. frames.Where(f => f.Kind == ClrStackFrameKind.ManagedMethod).Select(f => f.StackPointer)];
        HashSet<ulong> managedInstructions = [.. frames.Where(f => f.Kind == ClrStackFrameKind.ManagedMethod).Select(f => f.InstructionPointer)];
        // An address the thread returns to, unless it is exactly where the thread stopped.
        bool IsManaged(ulong address, bool exact = false) => managedInstructions.Contains(address)
            || runtime is not null && (exact ? ClrCode.IsCompiledCode(runtime, address) : ClrCode.IsCompiledCaller(runtime, address));

        // A thread stops in the runtime's write barrier as managed code stores a reference in an object: the barrier has
        // no unwind information and keeps nothing on the stack, so the code that called it is on top of it.
        bool InWriteBarrier(X64Registers registers) =>
            runtime is not null && stack.TryReadPointer(registers.StackPointer, out ulong caller) && IsManaged(caller) && ClrCode.InRuntimeCopy(runtime, memory, registers.Rip);

        // The caller of a stub that the runtime generated: a few instructions that a call goes through, to find the method that
        // implements an interface's or to count the calls of one, and then jump on. They have no unwind information, and no
        // list of the runtime's heaps names all of them. But code that a thread in cooperative mode runs outside every module,
        // and that no method was compiled to, is one. A stub saves two registers at most, above the return address: it can
        // lead to managed code from any depth, and to native code from the top only, where a saved register is no address of code.
        bool cooperative = runtime?.Threads.Any(t => t.OSThreadId == osThreadId && t.GCMode == GCMode.Cooperative) ?? false;
        X64Registers? StubCaller(X64Registers registers)
        {
            for (ulong saved = 0; cooperative && registers.RipIsExact && saved <= MaxWordsSavedByStub; saved++)
            {
                ulong at = registers.StackPointer + (saved * sizeof(ulong));
                if (stack.TryReadPointer(at, out ulong caller) && (IsManaged(caller) || saved == 0 && modules.Find(caller) is not null))
                {
                    X64Registers calling = registers.Clone();
                    calling.Set(X64Registers.Rsp, at);
                    return calling;
                }
            }

            return null;
        }

        List<(X64Registers Registers, NativeFrameSource Source, int After)> starts = [];
        if (ThreadRegisters.OfX64(memory, osThreadId) is { } stopped)
        {
            starts.Add((stopped, NativeFrameSource.ThreadContext, -1));
        }

        for (int i = 0; i < frames.Count; i++)
        {
            if (frames[i].Kind == ClrStackFrameKind.Runtime && frames[i].Context.Length >= ContextSize)
            {
                X64Registers registers = X64Registers.From(MemoryMarshal.Read<AMD64Context>(frames[i].Context));
                // Where the runtime's walk left managed code: the native code that called it, after the call.
                registers.RipIsExact = false;
                if (registers.Rip != 0 && !IsManaged(registers.Rip) && !starts.Any(s => s.Registers.Rip == registers.Rip && s.Registers.StackPointer == registers.StackPointer))
                {
                    starts.Add((registers, NativeFrameSource.RuntimeFrame, i));
                }
            }
        }

        // The outermost frame the runtime lists, when managed, was called by native code the runtime kept no record of.
        // A method precompiled into a module has unwind information there, which finds that caller.
        if (!cut && frames.Count > 0 && frames[^1] is { Kind: ClrStackFrameKind.ManagedMethod } outermost && outermost.Context.Length >= ContextSize
            && modules.Find(outermost.InstructionPointer) is { Unwind: { } precompiled })
        {
            X64Registers registers = X64Registers.From(MemoryMarshal.Read<AMD64Context>(outermost.Context));
            registers.RipIsExact = starts is [{ Source: NativeFrameSource.ThreadContext, Registers: var thread }, ..] && thread.Rip == registers.Rip && thread.StackPointer == registers.StackPointer;
            if (precompiled.Unwind(registers, stack) is { Caller: { Rip: not 0 } caller } step && caller.StackPointer > registers.StackPointer && !IsManaged(caller.Rip))
            {
                starts.Add((caller, step.Source, frames.Count - 1));
            }
        }

        List<NativeEntry> native = [];
        HashSet<(ulong, ulong)> seen = [];
        // The stack addresses of frames on a stack of their own, such as a signal handler's alternate stack, innermost.
        (ulong Low, ulong High)? signalStack = null;
        foreach (var (registers, source, after) in starts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // The managed frame a run must reach first, if any: it may not go past it.
            Walk(registers, source, frames.Skip(after + 1).FirstOrDefault(f => f.Kind == ClrStackFrameKind.ManagedMethod));
        }

        void Walk(X64Registers registers, NativeFrameSource source, ClrStackFrame? next)
        {
            NativeEntry? last = null;
            ulong? interruptedFrom = null;
            bool crossedSignal = false;
            ulong? bound = next?.StackPointer;
            // A walk that starts above the managed frame it must reach first runs on another stack, as a signal handler
            // on its alternate stack does, until it crosses back to the interrupted code.
            bool otherStack = bound is { } first && registers.StackPointer > first;
            for (int count = 0; ; count++)
            {
                if (count == MaxNativeFrames)
                {
                    Note(UnwindNote.TooManyFrames);
                    return;
                }

                ulong ip = registers.Rip, sp = registers.StackPointer;
                if (IsManaged(ip, registers.RipIsExact))
                {
                    // The runtime's signal handler can describe the code it interrupted as its caller without leaving its
                    // own stack: that code is the managed frame the runtime lists next.
                    if (!managedStackPointers.Contains(sp) && !(otherStack && ip == next?.InstructionPointer))
                    {
                        Note(UnwindNote.ManagedCodeNotListed);
                    }

                    if (last is not null)
                    {
                        reachedManaged?.Invoke(registers);
                    }

                    return;
                }

                if (bound is { } managedSp && sp > managedSp && !otherStack)
                {
                    Note(UnwindNote.PassedManagedFrame);
                    return;
                }

                if (!seen.Add((ip, sp)))
                {
                    // Another run, from the runtime's registers or the thread's, already went on from here.
                    return;
                }

                NativeModule? module = modules.Find(ip);
                last = new NativeEntry(ip, sp, registers.RipIsExact, module, source, null) { InterruptedFrom = interruptedFrom };
                native.Add(last);
                if (otherStack)
                {
                    signalStack = signalStack is (var low, var high) ? (Math.Min(low, sp), Math.Max(high, sp)) : (sp, sp);
                }

                UnwindStep step;
                if (module is null && (runtime is not null && ClrCode.InPrecodeHeap(runtime, ip) || modules.InImageExtension(ip) || InWriteBarrier(registers)))
                {
                    // A thread stopped in a precode, as when it called a method that was not compiled yet, in Control Flow
                    // Guard's check of an indirect call, or in the runtime's write barrier.
                    step = UnwindStep.ReturnAddress(registers.Clone(), stack, NativeFrameSource.LeafFunction);
                }
                else if (module is null && StubCaller(registers) is { } calling)
                {
                    step = UnwindStep.ReturnAddress(calling, stack, NativeFrameSource.LeafFunction);
                }
                else
                {
                    step = module?.Unwind?.Unwind(registers, stack) ?? UnwindStep.Failed(module is null ? UnwindNote.NotInModule : UnwindNote.NoUnwindInfo);
                    if (step is { Caller: null, EndOfStack: false } && NativeTransfer.Find(registers, target => target == ip, memory, modules) is not [])
                    {
                        // Nothing ran at the address, whatever is there: a bad function pointer goes to memory that is no
                        // code, or not there at all.
                        step = UnwindStep.ReturnAddress(registers.Clone(), stack, NativeFrameSource.LeafFunction);
                    }
                }

                if (step.EndOfStack)
                {
                    return;
                }

                if (step.Caller is not { } caller)
                {
                    Note(step.Stop is UnwindNote.NoUnwindInfo or UnwindNote.UnwindInfoUnreadable && module is { FileMissing: true } ? UnwindNote.ImageNotFound : step.Stop ?? UnwindNote.UnwindInfoUnreadable);
                    return;
                }

                // A signal handler can run on its own stack, below or above the thread's: crossing back is allowed once.
                if (caller.StackPointer <= sp && !(caller.RipIsExact && !crossedSignal))
                {
                    Note(UnwindNote.NotProgressing);
                    return;
                }

                crossedSignal |= caller.StackPointer <= sp;
                otherStack &= caller.StackPointer > sp;
                interruptedFrom = step.Source == NativeFrameSource.InterruptedContext ? sp : null;
                registers = caller;
                source = step.Source;
            }

            void Note(UnwindNote note)
            {
                if (last is not null)
                {
                    native[^1] = last with { Note = note };
                }
            }
        }

        // Frames on the signal handler's stack, whichever of the thread's they lie above, are innermost: they are ordered
        // among themselves, and before the thread's own, by their offset into that stack.
        ulong Order(ulong sp) => signalStack is (var low, var high) && sp >= low && sp <= high ? sp - low : sp;
        return Merge(frames, native, Order, cut);
    }

    // Native frames go before the first runtime frame whose stack address is above theirs. The runtime's frames are not
    // sorted by stack address (a transition frame lives in its caller's frame, above the callee it stands for), so a
    // native frame waits for every remaining runtime frame to be above it.
    private static List<StackEntry> Merge(IReadOnlyList<ClrStackFrame> frames, List<NativeEntry> native, Func<ulong, ulong> order, bool cut)
    {
        native.Sort((a, b) => order(a.StackPointer).CompareTo(order(b.StackPointer)));
        var lowestFrom = new ulong[frames.Count + 1];
        lowestFrom[frames.Count] = ulong.MaxValue;
        for (int i = frames.Count - 1; i >= 0; i--)
        {
            lowestFrom[i] = Math.Min(lowestFrom[i + 1], order(frames[i].StackPointer));
        }

        List<StackEntry> merged = new(frames.Count + native.Count);
        int next = 0;
        for (int i = 0; i < frames.Count; i++)
        {
            while (next < native.Count && order(native[next].StackPointer) < lowestFrom[i])
            {
                merged.Add(native[next++]);
            }

            merged.Add(new RuntimeEntry(i, null));
        }

        merged.AddRange(native.Skip(next));

        // A managed frame that the runtime lists last, or that only a frame of the runtime follows, was called by
        // native code whose registers nothing recorded, unless the walk stopped before its caller.
        for (int i = merged.Count - 1; i >= 0 && !cut; i--)
        {
            if (merged[i] is RuntimeEntry { Index: var index } entry && frames[index].Kind == ClrStackFrameKind.ManagedMethod)
            {
                if (i == merged.Count - 1)
                {
                    merged[i] = entry with { Note = UnwindNote.NoCallerRegisters };
                }

                break;
            }

            if (merged[i] is NativeEntry)
            {
                break;
            }
        }

        return merged;
    }
}

/// <summary>An entry of a thread's whole stack.</summary>
internal abstract record StackEntry;

/// <summary>A frame the runtime's walk lists.</summary>
/// <param name="Index">Its position in the runtime's walk.</param>
/// <param name="Note">Why the native frames past it are not shown; null when there are none or they are.</param>
internal sealed record RuntimeEntry(int Index, UnwindNote? Note) : StackEntry;

/// <summary>A native frame.</summary>
/// <param name="InstructionPointer">Where the frame was stopped, or for every frame but the first of a run, where its call returns to.</param>
/// <param name="StackPointer">The frame's stack pointer.</param>
/// <param name="InstructionPointerIsExact">Whether <paramref name="InstructionPointer"/> is where the frame stopped rather than a return address.</param>
/// <param name="Module">The module that holds the instruction; null when none does.</param>
/// <param name="Source">How the frame's registers were found.</param>
/// <param name="Note">Why the frames past it were not found; null when they were, or it started the thread.</param>
internal sealed record NativeEntry(ulong InstructionPointer, ulong StackPointer, bool InstructionPointerIsExact, NativeModule? Module, NativeFrameSource Source, UnwindNote? Note) : StackEntry
{
    /// <summary>
    /// For a frame the operating system interrupted (<see cref="NativeFrameSource.InterruptedContext"/>), the stack
    /// pointer of the frame unwinding went through to find it: Windows' exception dispatcher, or the signal handler's
    /// return trampoline, where the operating system saved the interrupted registers. Null for other frames.
    /// </summary>
    public ulong? InterruptedFrom { get; init; }

    /// <summary>The function that holds the frame's instruction, with the instruction's offset in it; null when not known.</summary>
    public NativeSymbol? Symbol()
    {
        // A return address can be the first byte after its function, when the call is the function's last instruction.
        ulong lookup = InstructionPointerIsExact ? InstructionPointer : InstructionPointer - 1;
        return Module?.FindSymbol(lookup) is { } found
            ? found with { Offset = found.Offset + (InstructionPointer - lookup) }
            : null;
    }
}
