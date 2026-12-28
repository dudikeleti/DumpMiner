// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a stack report as Markdown, for people: the thread, its frames in a table, then what each frame keeps alive.</summary>
public static class MarkdownStackWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(StackReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine((report.Thread, report.ThreadDetails) switch
        {
            ({ } thread, _) => string.Create(Invariant, $"# Stack of thread {thread.ManagedThreadId} (OS 0x{thread.OSThreadId:x})"),
            (null, { } os) => string.Create(Invariant, $"# Stack of OS thread 0x{os.OSThreadId:x}"),
            _ => $"# Stack in {Escape(Path.GetFileName(report.Dump.Path))}",
        });
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Thread is { } read)
        {
            List<string> roles = [read.IsAlive ? "running" : report.ThreadDetails is { IsUnstarted: true } ? "not started" : "ended"];
            if (read.IsFinalizer)
            {
                roles.Add("the finalizer thread");
            }

            if (read.IsGc)
            {
                roles.Add("a garbage collector thread");
            }

            string bounds = read is { StackBase: { } stackBase, StackLimit: { } stackLimit }
                ? $"stack {stackLimit} to {stackBase}"
                : "stack bounds not recorded in the dump";
            writer.WriteLine($"- Thread: {string.Join(", ", roles)}, native thread object {read.Address}, {bounds}");
            if (read.CurrentException is { } exception)
            {
                writer.WriteLine($"- Current exception: {exception.Address} ({Escape(exception.Type)})");
            }
        }

        if (report.ThreadDetails is { } details)
        {
            WriteDetails(details, writer);
        }

        if (report.ThreadNote is { } threadNote)
        {
            writer.WriteLine();
            writer.WriteLine(threadNote == StackThreadNote.NoRuntimeThread
                ? "The runtime has no record of this thread, so it never ran .NET code: it is a thread the runtime started for itself or one of native code, and its frames are all native."
                : $"The runtime lists no frames of it: {Words(threadNote)}.");
        }

        if (report.Frames is not { } frames)
        {
            WriteFooter(report, writer);
            return;
        }

        writer.WriteLine();
        string shown = frames.Items.Count == frames.Total
            ? string.Empty
            : frames.Items.Count == 0 ? ", none shown" : string.Create(Invariant, $", {frames.Items[0].Index:N0} to {frames.Items[^1].Index:N0} shown");
        writer.WriteLine(string.Create(Invariant, $"{frames.Total:N0} {(frames.Total == 1 ? "frame" : "frames")}{(frames.TotalIsLowerBound ? " read" : string.Empty)}, innermost first{shown}."));
        if (frames.TotalIsLowerBound)
        {
            writer.WriteLine();
            writer.WriteLine(string.Create(Invariant, $"The runtime's walk stopped at {ClrMapping.MaxStackDepth:N0} frames, as in runaway recursion or a corrupt stack: the thread has more, and its outermost frames are not listed."));
        }

        if (frames.Items.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("| # | Frame | Stack pointer | MethodDesc | IL offset | Source |");
            writer.WriteLine("| ---: | --- | --- | --- | --- | --- |");
            foreach (ThreadFrame frame in frames.Items)
            {
                // The signature tells overloads apart, such as Monitor.Enter(System.Object) and Monitor.Enter(System.Object, Boolean ByRef).
                string name = frame.Kind switch
                {
                    FrameKind.Runtime => $"[{Escape(frame.Name)}]",
                    FrameKind.Native => NativeName(frame),
                    _ => $"{Escape(frame.Method?.Signature ?? frame.Name)}{(frame.Module is { } module ? $" ({Escape(module)})" : string.Empty)}",
                };
                writer.WriteLine(string.Create(Invariant, $"| {frame.Index:N0} | {name} | {frame.StackPointer} | {frame.Method?.MethodDesc} | {IlText(frame)} | {SourceText(frame)} |"));
            }
        }

        ThreadFrame[] stops = [.. frames.Items.Where(f => f.UnwindNote is not (null or UnwindNote.CallerMemoryMissing))];
        if (stops.Length > 0)
        {
            writer.WriteLine();
            writer.WriteLine("Where native frames could not be followed further, so none is shown past it:");
            writer.WriteLine();
            foreach (ThreadFrame frame in stops)
            {
                writer.WriteLine(string.Create(Invariant, $"- Frame {frame.Index:N0}: {NoteText(frame.UnwindNote!.Value)}"));
            }
        }

        if (frames.Items.FirstOrDefault(static f => f.UnwindNote == UnwindNote.CallerMemoryMissing) is { } cut)
        {
            writer.WriteLine();
            writer.WriteLine(string.Create(Invariant, $"Frame {cut.Index:N0} is not where the thread started: {NoteText(UnwindNote.CallerMemoryMissing)}"));
        }

        if (report.NativeFramesNote is { } nativeNote)
        {
            writer.WriteLine();
            writer.WriteLine(nativeNote switch
            {
                NativeFramesNote.UnsupportedPlatform => $"Native frames are not listed: DumpMiner unwinds native code on x64 Windows and Linux dumps, not on {report.Dump.OS} {report.Dump.Architecture}.",
                _ => $"Native frames are not listed: {Words(nativeNote)}.",
            });
        }

        if (report.RootsNote is { } note)
        {
            writer.WriteLine();
            writer.WriteLine(note switch
            {
                StackRootsNote.ExceptionDispatch => "The objects the frames keep alive were not read: the thread is throwing an exception, and this runtime's data access library crashes the process that reads them for such a thread.",
                StackRootsNote.NoThreadContext => "The stack was not walked: the dump holds no registers for this thread.",
                StackRootsNote.StackNotInDump => "The stack was not walked: the dump is damaged and does not hold it.",
                StackRootsNote.NoFrames => "The runtime's stack walk found no .NET frame: the thread runs no managed code, or it stopped in native code that the walk cannot get past, as a thread that overflowed its stack can on Windows. For a stack overflow, `analyze` reads the methods that recursed from return addresses on the stack (DM0013).",
                StackRootsNote.NoManagedCode => "The thread runs no managed code, so the garbage collector finds no references on its stack. A word there that holds an object's address is left from earlier work, and DumpMiner does not count it as a reference to the object.",
                _ => $"The objects the frames keep alive were not read: {Words(note)}.",
            });
        }

        ThreadFrame[] holding = [.. frames.Items.Where(f => f.Roots is { Count: > 0 })];
        if (holding.Length > 0)
        {
            writer.WriteLine();
            writer.WriteLine("Objects the frames keep alive:");
            foreach (ThreadFrame frame in holding)
            {
                writer.WriteLine();
                writer.WriteLine(string.Create(Invariant, $"- Frame {frame.Index:N0}, {Escape(frame.Name)}:"));
                foreach (StackRoot root in frame.Roots!)
                {
                    writer.WriteLine($"  - {RootText(root)}");
                }
            }
        }

        // Frames whose GC information is missing are many on a Windows heap dump, so one paragraph names them all.
        int[] unreported = [.. frames.Items.Where(f => f.RootsNote == FrameRootsNote.GCInformationMissing).Select(f => f.Index)];
        if (unreported.Length > 0)
        {
            writer.WriteLine();
            string which = unreported.Length == 1
                ? string.Create(Invariant, $"Frame {unreported[0]:N0} keeps")
                : $"Frames {string.Join(", ", unreported.Select(i => i.ToString("N0", Invariant)))} keep";
            writer.WriteLine($"{which} no object alive by the runtime's report, which may be wrong: {RootsNoteText(FrameRootsNote.GCInformationMissing)}");
        }

        foreach (ThreadFrame frame in frames.Items.Where(f => f.RootsNote is { } note && note != FrameRootsNote.GCInformationMissing))
        {
            writer.WriteLine();
            string listed = frame.Roots is { Count: > 0 }
                ? string.Create(Invariant, $"The objects listed for frame {frame.Index:N0} may not be those it keeps alive")
                : string.Create(Invariant, $"Frame {frame.Index:N0} keeps no object alive by the runtime's report, which may be wrong");
            writer.WriteLine($"{listed}: {RootsNoteText(frame.RootsNote!.Value)}");
        }

        WriteVariables(report, frames, writer);
        WriteFooter(report, writer);
    }

    // The thread's row of the thread table, beyond what the thread line says.
    private static void WriteDetails(ThreadDetails details, TextWriter writer)
    {
        if (details.Name is { } name)
        {
            writer.WriteLine($"- Name: {Escape(name)}");
        }

        writer.WriteLine($"- Roles: {(details.Roles.Count == 0 ? "none known" : string.Join(", ", details.Roles.Select(r => Words(r))))}");
        if (details.State is { } state)
        {
            string flags = details.StateFlags is { Count: > 0 } set ? $" ({string.Join(", ", set.Select(f => Words(f)))})" : string.Empty;
            writer.WriteLine($"- State: {state}{flags}");
        }

        if (details.GcMode is { } mode)
        {
            writer.WriteLine(string.Create(Invariant, $"- GC mode: {Words(mode)}; lock count {details.LockCount}; apartment {(details.Apartment is { } apartment ? Words(apartment) : "not known")}; {(details.IsBackground == true ? "background" : "foreground")}"));
        }

        if (details.AllocationContext is { } context)
        {
            writer.WriteLine($"- GC alloc context: {context.Start}:{context.End}");
        }

        writer.WriteLine(string.Create(Invariant, $"- Debugger index: {(details.DebuggerIndex is { } index ? index.ToString(Invariant) : "none, the dump records no OS thread for it")}"));
    }

    private static void WriteVariables(StackReport report, StackFrames frames, TextWriter writer)
    {
        if (report.VariablesNote is { } note)
        {
            writer.WriteLine();
            writer.WriteLine($"The frames' arguments and local variables were not read: {Escape(note)}");
            return;
        }

        ThreadFrame[] managed = [.. frames.Items.Where(f => f.Kind == FrameKind.Managed)];
        if (managed.Length == 0)
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine("Arguments and local variables, where each frame stands:");
        foreach (ThreadFrame frame in managed)
        {
            writer.WriteLine();
            writer.WriteLine(string.Create(Invariant, $"- Frame {frame.Index:N0}, {Escape(frame.Name)}:"));
            if (frame.VariablesNote is FrameVariablesNote.NotWalked or FrameVariablesNote.SignatureNotRead or FrameVariablesNote.VariablesNotRead or FrameVariablesNote.Unknown)
            {
                writer.WriteLine($"  - Not read: {NoteText(frame.VariablesNote.Value)}");
                continue;
            }

            foreach (FrameVariable argument in frame.Arguments ?? [])
            {
                writer.WriteLine($"  - Argument {VariableText(argument)}");
            }

            foreach (FrameVariable local in frame.Locals ?? [])
            {
                writer.WriteLine($"  - Local {VariableText(local)}");
            }

            if (frame.VariablesNote is FrameVariablesNote.LocalsNotRead or FrameVariablesNote.AsyncWrapper)
            {
                writer.WriteLine($"  - Locals not read: {NoteText(frame.VariablesNote.Value)}");
            }
            else if (frame is { Arguments.Count: 0, Locals: [] or null })
            {
                writer.WriteLine("  - No arguments and no locals.");
            }
        }
    }

    // "libc.so.6!pthread_cond_wait+0x20d", "ntdll.dll!NtWaitForSingleObject+0x14 (nearest exported name)",
    // "libc.so.6+0x1a1e9c, where the thread was interrupted".
    private static string NativeName(ThreadFrame frame)
    {
        string nearest = frame.SymbolIsExact is false
            ? frame.SymbolFrom == NativeSymbolSource.Pdb ? " (nearest name in its PDB)" : " (nearest exported name)"
            : string.Empty;
        string interrupted = frame.FoundBy is NativeFrameSource.InterruptedContext ? ", where the thread was interrupted" : string.Empty;
        return $"{Escape(frame.Name)}{nearest}{interrupted}";
    }

    /// <summary>Why the references a frame lists may not be those it holds, as a clause that ends a sentence.</summary>
    internal static string RootsNoteText(FrameRootsNote note) => note switch
    {
        FrameRootsNote.StoppedOutsideSafePoint => "the thread stopped in it at an instruction where the runtime never stops a thread for a garbage collection, as in the method's prolog or an epilog, or between the calls of code it stops only at calls. A reference held there only for some instructions, as in a register, can be missing, or listed after it is gone; and in the prolog or an epilog, where the frame is not yet or no longer set up, a slot listed can be part of the frame that called it.",
        FrameRootsNote.GCInformationMissing => "neither the dump nor the module's file holds the GC information of the code, which the runtime reads to find what a frame holds, so it reports nothing; a Windows heap dump holds little of the GC information of code compiled while the process ran.",
        _ => $"{Words(note)}.",
    };

    private static string NoteText(UnwindNote note) => note switch
    {
        UnwindNote.ImageNotFound => "its module is not in the dump, and no file of the same build was found, so its unwind information was not read.",
        UnwindNote.NoUnwindInfo => "its module records no unwind information for its function.",
        UnwindNote.UnwindInfoUnreadable => "its module's unwind information for its function could not be read.",
        UnwindNote.NotInModule => "its code is in no module, such as code generated while the program ran, which records no unwind information.",
        UnwindNote.StackUnreadable => "the dump lacks the stack memory its caller's registers were saved in.",
        UnwindNote.NotProgressing => "unwinding did not move up the stack: the stack is damaged, or the unwind information does not match the code.",
        UnwindNote.ManagedCodeNotListed => "its caller is managed code that the runtime's walk does not list.",
        UnwindNote.PassedManagedFrame => "unwinding went past a managed frame without reaching managed code, so it does not match the runtime's walk.",
        UnwindNote.NoCallerRegisters => "native code called it; the runtime kept no record of the caller's registers, and DumpMiner reads unwind information only for precompiled methods.",
        UnwindNote.CallerMemoryMissing => "the frames past it are not shown, because the dump lacks what the runtime needs to find them, such as what it keeps about the caller's code.",
        UnwindNote.TooManyFrames => "the thread has more native frames than DumpMiner reads.",
        _ => $"{Words(note)}.",
    };

    private static string NoteText(FrameVariablesNote note) => note switch
    {
        FrameVariablesNote.NotWalked => "the runtime's data access library walked no frame here.",
        FrameVariablesNote.SignatureNotRead => "the runtime's data access library could not read the method's signature from its module's metadata.",
        FrameVariablesNote.LocalsNotRead => "the dump lacks the method's IL header, which lists them.",
        FrameVariablesNote.VariablesNotRead => "the runtime's data access library failed to read them from the dump.",
        FrameVariablesNote.AsyncWrapper => "this frame is the wrapper that the runtime writes around an async method, and its locals are its own.",
        _ => $"{Words(note)}.",
    };

    // "amount (System.Int32) = 25, in a register", "1 (System.Boolean): no location recorded here by the JIT compiler".
    private static string VariableText(FrameVariable variable)
    {
        string name = variable.Name is { } known ? Escape(known) : variable.Index.ToString(Invariant);
        string type = variable.Type is { } declared ? $" ({Escape(declared)})" : string.Empty;
        if (!variable.Available)
        {
            return $"{name}{type}: no location recorded here by the JIT compiler";
        }

        string value = variable switch
        {
            { Kind: ObjectValueKind.Reference, Address: null } => "null",
            { Kind: ObjectValueKind.Reference, Address: { } address } => $"{address} ({(variable.ObjectType is { } objectType ? Escape(objectType) : "no object starts there")})",
            { Kind: ObjectValueKind.Struct, Fields: { } fields } => $"{(variable.Value is { } at ? $"the struct at {at}" : "struct")} {{ {string.Join(", ", fields.Select(f => $"{Escape(f.Name)} = {FieldText(f)}"))} }}",
            { Kind: ObjectValueKind.Struct } => variable.InRegister ? "a struct in registers, fields not read" : "a struct, fields not read",
            { Value: { } text, EnumMember: { } member } => $"{Escape(text)} ({Escape(member)})",
            { Value: { } text } => Escape(text),
            _ => "not read",
        };
        string where = variable switch
        {
            { Home: { } home } => $", at {home}",
            { InRegister: true } => ", in a register",
            _ => string.Empty,
        };
        return $"{name}{type} = {value}{where}";
    }

    private static string FieldText(ObjectField field) => field.Kind switch
    {
        ObjectValueKind.Reference => field.Address ?? "null",
        ObjectValueKind.Value => field.Value is { } value ? Escape(field.EnumMember is { } member ? $"{value} ({member})" : value) : "not read",
        _ => MarkdownObjectWriter.StructText(field.StructNote),
    };

    private static void WriteFooter(StackReport report, TextWriter writer)
    {
        writer.WriteLine();
        writer.WriteLine($"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}.");
    }

    // "IL_002a", "prolog", "no IL map", "IL map not read", "other code version", "runtime's async wrapper".
    private static string IlText(ThreadFrame frame) => frame switch
    {
        { IlOffset: { } offset } => string.Create(Invariant, $"IL_{offset:x4}"),
        { IlOffsetNote: IlOffsetNote.NoMap } => "no IL map",
        { IlOffsetNote: IlOffsetNote.MapNotRead } => "IL map not read",
        { IlOffsetNote: IlOffsetNote.OtherCode } => "other code version",
        { IlOffsetNote: IlOffsetNote.AsyncWrapper } => "runtime's async wrapper",
        { IlOffsetNote: { } note } => Words(note),
        _ => string.Empty,
    };

    private static string SourceText(ThreadFrame frame) => frame switch
    {
        { Source: { } source } => string.Create(Invariant, $"{Escape(source.File)}:{source.Line}"),
        { SourceNote: SourceNote.NoPdb } => "no PDB",
        { SourceNote: SourceNote.PdbNotFound } => "PDB not found",
        { SourceNote: SourceNote.WindowsPdb } => "Windows PDB, not read",
        { SourceNote: SourceNote.NoSequencePoint } => "no source line",
        { SourceNote: SourceNote.NoIlOffset } => "IL offset unknown",
        { SourceNote: { } note } => Words(note),
        _ => string.Empty,
    };

    // "0x7f12 (Shop.Order) in slot 0x7ffe10 (rbp-0x90), pinned".
    internal static string RootText(StackRoot root)
    {
        string target = root.Target is { } obj ? $"{obj.Address} ({Escape(obj.Type)})" : "not a valid object";
        string where = (root.Slot, root.Register) switch
        {
            ({ } slot, { } register) => $" in slot {slot} ({register})",
            ({ } slot, null) => $" in slot {slot}",
            (null, { } register) => $" in register {register}",
            _ => string.Empty,
        };
        string kind = (root.Interior, root.Pinned) switch
        {
            (true, true) => ", inside the object, pinned",
            (true, false) => ", inside the object",
            (false, true) => ", pinned",
            _ => string.Empty,
        };
        return target + where + kind;
    }
}
