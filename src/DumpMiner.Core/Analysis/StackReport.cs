// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Native;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Analysis;

/// <summary>
/// One thread's stack, frame by frame, as <c>dumpminer stack --json</c> writes it: where each frame stands in its
/// method's IL and source, and the objects each frame keeps alive.
/// </summary>
public sealed record StackReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the stack was read and every runtime in the dump was opened; partial when another runtime could not
    /// be opened; failed when no runtime could be opened, with <see cref="ReasonCode"/> <c>no-runtime</c>.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the stack was not read; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The thread; null when the stack was not read, and for a thread the runtime has no record of (<see cref="ThreadNote"/>).</summary>
    public required StackThread? Thread { get; init; }

    /// <summary>
    /// The thread's frames, innermost first, from the requested position; null when the stack was not read. A thread the
    /// runtime has no record of (<see cref="ThreadNote"/>) has native frames only, none where they are not read
    /// (<see cref="NativeFramesNote"/>).
    /// </summary>
    public required StackFrames? Frames { get; init; }

    /// <summary>Why the frames' roots were not read, and each frame's <see cref="ThreadFrame.Roots"/> is null; null when they were read.</summary>
    public required StackRootsNote? RootsNote { get; init; }

    /// <summary>
    /// Why no frame's arguments and local variables were read, and each frame's <c>arguments</c> and <c>locals</c> are
    /// null; null when they were read, and when the stack was not read.
    /// </summary>
    public required string? VariablesNote { get; init; }

    /// <summary>
    /// Why the report lists no native frames; null when it lists them, and when the stack was not read. Native frames
    /// are unwound on x64 Windows and x64 Linux dumps.
    /// </summary>
    public required NativeFramesNote? NativeFramesNote { get; init; }

    /// <summary>
    /// The thread's row of the thread table: its name, roles, state and the rest SOS's <c>clrthreads</c> shows; null when
    /// the stack was not read.
    /// </summary>
    public required ThreadDetails? ThreadDetails { get; init; }

    /// <summary>
    /// Why <see cref="Thread"/> is null though a thread was found: an operating system thread the runtime has no record of,
    /// whose frames are all native; null otherwise.
    /// </summary>
    public required StackThreadNote? ThreadNote { get; init; }

    /// <summary>Reads the stack of the thread with managed ID <paramref name="managedThreadId"/> of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="managedThreadId">The thread's managed ID, as thread reports and findings give it.</param>
    /// <param name="options">Which frames to list.</param>
    /// <param name="cancellationToken">Cancels reading the stack.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="UnknownThreadException">The dump's runtime has no thread with that managed ID.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static StackReport Read(DumpSession session, int managedThreadId, StackOptions options, CancellationToken cancellationToken = default) =>
        Read(session, managedThreadId, osThreadId: null, options, cancellationToken);

    /// <summary>
    /// Reads the stack of the thread with operating system ID <paramref name="osThreadId"/> of an open dump, as native
    /// debuggers and crash reports give it. A thread the dump records that the runtime has no record of has no managed
    /// frames: its report gives the thread's row and its native frames, and <see cref="ThreadNote"/> says why.
    /// </summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="osThreadId">The thread's operating system ID.</param>
    /// <param name="options">Which frames to list.</param>
    /// <param name="cancellationToken">Cancels reading the stack.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="UnknownThreadException">Neither the dump nor its runtime has a thread with that ID.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static StackReport ReadOSThread(DumpSession session, uint osThreadId, StackOptions options, CancellationToken cancellationToken = default) =>
        Read(session, managedThreadId: null, osThreadId, options, cancellationToken);

    /// <summary>How an operating system thread ID is written, for messages.</summary>
    public const string OSThreadIdFormat = "0x followed by hexadecimal digits, as native debuggers print it, or decimal digits";

    /// <summary>Parses an operating system thread ID written as <see cref="OSThreadIdFormat"/> says.</summary>
    public static bool TryParseOSThreadId(string? text, out uint osThreadId)
    {
        ReadOnlySpan<char> value = text.AsSpan().Trim();
        return value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? uint.TryParse(value[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out osThreadId)
            : uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out osThreadId);
    }

    private static StackReport Read(DumpSession session, int? managedThreadId, uint? osThreadId, StackOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        StackOptions.Validate(options);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (session.Runtime is not { } runtime)
        {
            return new StackReport
            {
                SchemaVersion = AnalysisReport.CurrentSchemaVersion,
                Tool = ToolInfo.Current,
                Dump = dump,
                Status = AnalysisStatus.Failed,
                ReasonCode = OutcomeReason.NoRuntime,
                Thread = null,
                Frames = null,
                RootsNote = null,
                VariablesNote = null,
                NativeFramesNote = null,
                ThreadDetails = null,
                ThreadNote = null,
            };
        }

        // A thread that has ended can keep its ID in the runtime's list until its object is collected.
        ClrThread? thread = runtime.Threads
            .Where(t => managedThreadId is { } managed ? t.ManagedThreadId == managed : osThreadId is { } os and not 0 && t.OSThreadId == os)
            .OrderByDescending(t => t.IsAlive)
            .FirstOrDefault();
        var table = new ThreadTable(runtime, cancellationToken);
        IDataReader memory = runtime.DataTarget.DataReader;
        NativeFramesNote? nativeFramesNote = NativeStack.Supports(memory) ? null : Analysis.NativeFramesNote.UnsupportedPlatform;
        if (thread is null)
        {
            if (osThreadId is not { } os || !table.HasOSThread(os))
            {
                throw managedThreadId is { } managed ? new UnknownThreadException(managed) : new UnknownThreadException(osThreadId!.Value);
            }

            // The runtime walks no frame of a thread it has no record of; native unwinding finds them all, from the
            // registers the dump saved for the thread.
            bool hasRegisters = ThreadRegisters.Read(memory, os, new byte[ThreadRegisters.ContextSize]) is not null;
            NativeEntry[] native = nativeFramesNote is null && hasRegisters
                ? [.. NativeStack.Read(session.NativeModules, memory, runtime, os, [], cut: false, cancellationToken).Cast<NativeEntry>()]
                : [];
            ListPage nativePage = ListPage.Of(native.Length, options.Skip, options.Top);
            ThreadFrame[] nativeItems = [.. native.Index().Skip(nativePage.Skip).Take(nativePage.Count).Select(e => Describe(e.Index, e.Item, rootsRead: true))];
            return new StackReport
            {
                SchemaVersion = AnalysisReport.CurrentSchemaVersion,
                Tool = ToolInfo.Current,
                // Looking for module files can add notes.
                Dump = dump with { SymbolNotes = session.SymbolNotes },
                Status = RetainedAnalysis.StatusOf(dump, measured: true),
                ReasonCode = null,
                Thread = null,
                Frames = new StackFrames(nativePage.Total, TotalIsLowerBound: false, nativePage.Skip, nativePage.Truncated, nativeItems),
                RootsNote = hasRegisters ? null : StackRootsNote.NoThreadContext,
                VariablesNote = null,
                NativeFramesNote = nativeFramesNote,
                ThreadDetails = table.OSThreadRow(os),
                ThreadNote = StackThreadNote.NoRuntimeThread,
            };
        }

        StackWalk walk = StackWalk.Read(session, runtime, thread, withNative: nativeFramesNote is null);
        ClrStackFrame[] frames = walk.Frames;
        IReadOnlyList<StackEntry> entries = walk.Entries(session, cancellationToken);
        using var sources = new SourceLines(session);
        IReadOnlyList<DacFrame>? dacWalk = null;
        // The library's walk, which reads the variables, need not go past the outermost frame read.
        ClrStackFrame? outermost = walk.Cut ? frames.LastOrDefault(f => f.Kind == ClrStackFrameKind.ManagedMethod) : null;
        string? variablesNote = frames.Length == 0 ? null : FrameVariables.WhyNotRead(session, thread, outermost, out dacWalk);
        using var variables = variablesNote is null ? new FrameVariables(session, runtime, sources, cancellationToken) : null;
        bool lacksCaller = (dacWalk is [.., { LacksCaller: true } last] && frames[^1] is { Kind: ClrStackFrameKind.ManagedMethod } end
            && (last.StackPointer, last.InstructionPointer) == (end.StackPointer, end.InstructionPointer)) || ThreadWalk.IsManagedCallerOnly(thread)
            || (!walk.Cut && session.Dac is { } dac && ThreadWalk.IsCalledByManaged(frames, dac));
        ListPage page = ListPage.Of(entries.Count, options.Skip, options.Top);
        var items = new List<ThreadFrame>(page.Count);
        for (int i = page.Skip; i < page.Skip + page.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entries[i] is NativeEntry nativeFrame)
            {
                items.Add(Describe(i, nativeFrame, rootsRead: walk.RootsNote is null));
                continue;
            }

            (int index, UnwindNote? unwindNote) = (RuntimeEntry)entries[i];
            ClrStackFrame frame = frames[index];
            if (lacksCaller && index == frames.Length - 1)
            {
                unwindNote = UnwindNote.CallerMemoryMissing;
            }

            ThreadFrame described = Describe(i, index == 0 ? null : frames[index - 1], frame, walk.RootsOf(frame), sources, session) with { RootsNote = walk.RootsNoteOf(frame), UnwindNote = unwindNote };
            if (variables is not null && frame is { Kind: ClrStackFrameKind.ManagedMethod, Method: var method })
            {
                // The library walks a runtime frame that stands in a method, such as an InlinedCallFrame, at the method's own
                // stack pointer and instruction; only the method's frame has arguments.
                DacFrame[] walked = [.. dacWalk!.Where(f => f.StackPointer == frame.StackPointer && f.InstructionPointer == frame.InstructionPointer)];
                (IReadOnlyList<FrameVariable>? arguments, IReadOnlyList<FrameVariable>? locals, FrameVariablesNote? note) = variables.Read(method, described.IlOffset, walked);
                described = described with { Arguments = arguments, Locals = locals, VariablesNote = note };
            }

            items.Add(described);
        }

        return new StackReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            // Looking for PDBs and module files can add notes.
            Dump = dump with { SymbolNotes = session.SymbolNotes },
            Status = RetainedAnalysis.StatusOf(dump, measured: true),
            ReasonCode = null,
            Thread = new StackThread
            {
                ManagedThreadId = thread.ManagedThreadId,
                OSThreadId = thread.OSThreadId,
                Address = Hex.Address(thread.Address),
                IsAlive = thread.IsAlive,
                IsFinalizer = thread.IsFinalizer,
                IsGc = thread.IsGc,
                StackBase = thread.StackBase == 0 ? null : Hex.Address(thread.StackBase),
                StackLimit = thread.StackLimit == 0 ? null : Hex.Address(thread.StackLimit),
                CurrentException = thread.LastThrown is { } exception ? new ObjectRef { Address = Hex.Address(exception.Address), Type = exception.Type.DisplayName ?? HeapGraph.UnknownType } : null,
            },
            Frames = new StackFrames(page.Total, walk.Cut, page.Skip, page.Truncated, items),
            RootsNote = walk.RootsNote,
            VariablesNote = variablesNote,
            NativeFramesNote = nativeFramesNote,
            ThreadDetails = table.Row(
                thread,
                [.. frames.Select(f => MappedFrame(session.Dac, f)).OfType<Frame>()],
                outermostRead: true,
                thread.IsAlive ? ThreadStacks.SignatureOf(thread, session.Dac) : null),
            ThreadNote = null,
        };
    }

    // The .NET 10 runtime's data access library reads a stack address of the dump as its own memory while it reports the
    // references of a thread that throws from managed code, and crashes the process that asked (SOS's gcroot too).
    // .NET 11 reads such threads; earlier runtimes, and a runtime of unknown version, report them as not read rather
    // than risk it. ClrMD reads a Linux runtime's file version as 0.0, so the version is the product's.
    internal static bool DispatchesException(DumpSession session, ClrRuntime runtime, ClrStackFrame[] frames)
    {
        if (!frames.Any(f => f is { Kind: ClrStackFrameKind.Runtime, FrameName: ThrowRegisters.FrameName }))
        {
            return false;
        }

        string? version = session.Summary.Runtimes.FirstOrDefault(r => r.RuntimeModulePath == runtime.ClrInfo.ModuleInfo.FileName)?.Version;
        return !(Version.TryParse(version?.Split('-', 2)[0], out Version? parsed) && parsed.Major >= FirstSafeMajorVersion);
    }

    private const int FirstSafeMajorVersion = 11;

    // A ref to a location on the stack, such as the this of a struct's method, is reported as an interior root, and the
    // runtime's data access library names the object that location references. The location is a root only when the
    // frame that owns it reports it; the ref keeps nothing alive itself, so it is left out.
    internal static bool RefersToStack(ClrStackRoot root, ClrHeap heap, IDataReader memory) =>
        root is { IsInterior: true, Address: not 0 } && memory.ReadPointer(root.Address, out ulong value) && heap.GetSegmentByAddress(value) is null;

    private static ThreadFrame Describe(int index, ClrStackFrame? above, ClrStackFrame frame, IEnumerable<ClrStackRoot>? roots, SourceLines sources, DumpSession session)
    {
        DacProcess? dac = session.Dac;
        ulong at = ThreadWalk.CodeAddress(frame, above, dac);
        if (DynamicMethodAt(dac, frame) is { } dynamic)
        {
            return DynamicMethodFrame(index, frame, at, dynamic, roots, dac!);
        }

        Frame mapped = ClrMapping.Frame(frame)!;
        // A runtime frame can name a method, such as the native method an InlinedCallFrame calls, but runs none of its IL.
        ClrMethod? running = frame.Kind == ClrStackFrameKind.ManagedMethod ? frame.Method : null;
        (int? ilOffset, IlOffsetNote? ilNote) = running is not null ? IlOffset(running, at, session) : (null, null);
        (SourceLocation? source, SourceNote? sourceNote) = (running, ilOffset) switch
        {
            (null, _) => (null, null),
            (_, null) => (null, SourceNote.NoIlOffset),
            ({ } managed, { } offset) => sources.Find(managed, offset),
        };
        return new ThreadFrame
        {
            Index = index,
            Kind = mapped.Kind,
            Name = FrameName(dac, frame),
            Module = mapped.Module,
            InstructionPointer = mapped.InstructionPointer,
            StackPointer = Hex.Address(frame.StackPointer),
            Method = frame.Method is { } called ? ClrMapping.Method(called) : null,
            IlOffset = ilOffset,
            IlOffsetNote = ilNote,
            Source = source,
            SourceNote = sourceNote,
            Roots = roots is null ? null : [.. roots.Select(Root)],
            RootsNote = null,
            Arguments = null,
            Locals = null,
            VariablesNote = null,
            ModuleOffset = null,
            Symbol = null,
            SymbolOffset = null,
            SymbolIsExact = null,
            SymbolFrom = null,
            FoundBy = null,
            UnwindNote = null,
        };
    }

    private static ThreadFrame Describe(int index, NativeEntry frame, bool rootsRead)
    {
        NativeSymbol? symbol = frame.Symbol();
        string offset = $"0x{frame.InstructionPointer - (frame.Module?.Base ?? 0):x}";
        return new ThreadFrame
        {
            Index = index,
            Kind = FrameKind.Native,
            Name = (frame.Module, symbol) switch
            {
                (null, _) => Hex.Address(frame.InstructionPointer),
                ({ } module, null) => $"{module.FileName}+{offset}",
                ({ } module, { } found) => $"{module.FileName}!{found.Name}+0x{found.Offset:x}",
            },
            Module = frame.Module?.FileName,
            InstructionPointer = Hex.Address(frame.InstructionPointer),
            StackPointer = Hex.Address(frame.StackPointer),
            Method = null,
            IlOffset = null,
            IlOffsetNote = null,
            Source = null,
            SourceNote = null,
            // Native code holds no references the garbage collector reports.
            Roots = rootsRead ? [] : null,
            RootsNote = null,
            Arguments = null,
            Locals = null,
            VariablesNote = null,
            ModuleOffset = frame.Module is null ? null : offset,
            Symbol = symbol?.Name,
            SymbolOffset = symbol is null ? null : $"0x{symbol.Offset:x}",
            SymbolIsExact = symbol?.Exact,
            SymbolFrom = symbol?.From,
            FoundBy = frame.Source,
            UnwindNote = frame.Note,
        };
    }

    // ClrMD names no dynamic method, such as the code of a compiled regular expression, whose class the runtime makes for
    // it: the runtime's library finds the method whose code holds the frame's instruction, or the call it made for a
    // caller's frame. ClrMD can report a frame of no method for a thread that runs no managed code, at instruction 0 or
    // in native code: no method's code holds it, so it is no frame. Where the dump holds the runtime's loader heaps whole,
    // ClrMD reads such a method, but not its class, which no metadata defines: the runtime calls that class
    // (dynamicClass) and the method DynamicClass.Name, as SOS prints it. A stub that no metadata defines either, such as
    // a P/Invoke's, the runtime names ILStubClass.Name: it stays the method ClrMD reads.
    internal static (ulong MethodDesc, string? Name)? DynamicMethodAt(DacProcess? dac, ClrStackFrame frame) => frame switch
    {
        _ when dac is null => null,
        { Kind: ClrStackFrameKind.ManagedMethod, Method: null, InstructionPointer: not 0 and var ip } => dac.MethodAt(ip) ?? dac.MethodAt(ip - 1),
        { Kind: ClrStackFrameKind.ManagedMethod, Method: { } method } when DynamicMethodSignature(dac, method) is { } name => (method.MethodDesc, name),
        _ => null,
    };

    // The runtime's name for a method with its parameter types, when it is a dynamic method that ClrMD reads without its
    // class: one whose token has no row, or no name; null for any other method.
    private static string? DynamicMethodSignature(DacProcess dac, ClrMethod method) =>
        (method.Type.DisplayName is null || (method.Type.MetadataToken & 0x00FFFFFF) == 0)
        && dac.MethodName(method.MethodDesc) is { } name && IsDynamicMethod(name)
            ? name
            : null;

    /// <summary>Whether the runtime's name for a method is that of a dynamic method, all of which it gives the same class.</summary>
    internal static bool IsDynamicMethod(string? signature) => signature?.StartsWith(DynamicClass, StringComparison.Ordinal) == true;

    /// <summary>What the runtime's name for a dynamic method starts with.</summary>
    internal const string DynamicClass = "DynamicClass.";

    // The runtime's library names a dynamic method as SOS's clrstack does, and maps its code to its IL; no module defines
    // it, and no PDB has its lines.
    private static ThreadFrame DynamicMethodFrame(int index, ClrStackFrame frame, ulong at, (ulong MethodDesc, string? Name) method, IEnumerable<ClrStackRoot>? roots, DacProcess dac)
    {
        (ulong methodDesc, string? signature) = method;
        string name = DynamicMethodName(signature);
        (int? ilOffset, IlOffsetNote? ilNote) = dac.IlOffset(at) is { } found ? Mapped(found) : (null, IlOffsetNote.MapNotRead);
        return new ThreadFrame
        {
            Index = index,
            Kind = FrameKind.Managed,
            Name = name,
            Module = null,
            InstructionPointer = Hex.Address(frame.InstructionPointer),
            StackPointer = Hex.Address(frame.StackPointer),
            Method = new MethodRef { Name = name, Signature = signature, MethodDesc = Hex.Address(methodDesc) },
            IlOffset = ilOffset,
            IlOffsetNote = ilNote,
            Source = null,
            SourceNote = ilOffset is null ? SourceNote.NoIlOffset : SourceNote.NoPdb,
            Roots = roots is null ? null : [.. roots.Select(Root)],
            RootsNote = null,
            Arguments = null,
            Locals = null,
            VariablesNote = null,
            ModuleOffset = null,
            Symbol = null,
            SymbolOffset = null,
            SymbolIsExact = null,
            SymbolFrom = null,
            FoundBy = null,
            UnwindNote = null,
        };
    }

    internal const string UnnamedDynamicMethod = "(dynamic method)";

    /// <summary>The name of a frame as the report gives it: that of its method or runtime frame, or of the dynamic method it runs.</summary>
    internal static string FrameName(DacProcess? dac, ClrStackFrame frame) => MappedFrame(dac, frame)?.Name ?? UnnamedDynamicMethod;

    /// <summary>
    /// A frame as reports list it: as <see cref="ClrMapping.Frame"/> maps it, or the dynamic method it runs, named as a
    /// stack's frame names it and in no module; null for what is no frame.
    /// </summary>
    internal static Frame? MappedFrame(DacProcess? dac, ClrStackFrame frame) =>
        DynamicMethodAt(dac, frame) is { } dynamic
            ? new Frame { Kind = FrameKind.Managed, Name = DynamicMethodName(dynamic.Name), InstructionPointer = Hex.Address(frame.InstructionPointer) }
            : ClrMapping.Frame(frame);

    // The runtime's name for a dynamic method up to its parameters, as frames are named. It has none for a method that a damaged
    // dump lost, dynamic or not.
    private static string DynamicMethodName(string? signature) =>
        signature is null ? ExceptionFrame.Unnamed : signature[..(signature.IndexOf('(', StringComparison.Ordinal) is >= 0 and var open ? open : signature.Length)];

    // The IL offset the runtime maps the instruction at ip to, read as debuggers read it: from the map of the native code
    // that holds the instruction. ClrMD reads the map of the method's current native code only, which a frame that still
    // runs another version, such as tier-0 code or code compiled to replace a long-running loop, lies outside; it is
    // read when the runtime's library cannot be asked. An entry's end is where the next one starts. The wrapper of an
    // async method, when precompiled, has a map too, to offsets in IL that is not the method's. A stub's own IL is in no
    // file, and what the runtime keeps of its map says nothing of the place, such as that a call is in the prolog. The
    // stub that calls a native method can carry that method's name, and a native method has no IL.
    internal static (int? Offset, IlOffsetNote? Note) IlOffset(ClrMethod method, ulong ip, DumpSession? session)
    {
        if (session?.AsyncMethods?.IsWrapper(method.MethodDesc) == true)
        {
            return (null, IlOffsetNote.AsyncWrapper);
        }

        if (FatalErrors.IsStub(method.Type.DisplayName, method.Name) || FatalErrors.IsPInvoke(method) || !ClrCode.HasInstances(method))
        {
            return (null, IlOffsetNote.NoMap);
        }

        if (session?.Dac?.IlOffset(ip) is { } found)
        {
            return Mapped(found);
        }

        ImmutableArray<ILToNativeMap> map = method.ILOffsetMap;
        if (map.IsDefaultOrEmpty)
        {
            return (null, IlOffsetNote.MapNotRead);
        }

        foreach (ILToNativeMap entry in map)
        {
            if (entry.StartAddress <= ip && ip < entry.EndAddress)
            {
                return Mapped(entry.ILOffset);
            }
        }

        return (null, InCurrentCode(method.HotColdInfo, ip) ? IlOffsetNote.NoMap : IlOffsetNote.OtherCode);
    }

    private static (int? Offset, IlOffsetNote? Note) Mapped(int ilOffset) => ilOffset switch
    {
        >= 0 => (ilOffset, null),
        DacProcess.Prolog => (null, IlOffsetNote.Prolog),
        DacProcess.Epilog => (null, IlOffsetNote.Epilog),
        _ => (null, IlOffsetNote.NoMap),
    };

    private static bool InCurrentCode(HotColdRegions code, ulong ip) => ip - code.HotStart < code.HotSize || ip - code.ColdStart < code.ColdSize;

    internal static StackRoot Root(ClrStackRoot root) => new(
        root.Address == 0 ? null : Hex.Address(root.Address),
        root.RegisterName is { Length: > 0 } register ? Register(register, root.RegisterOffset) : null,
        ClrMapping.Reference(root.Object),
        root.IsInterior,
        root.IsPinned,
        InteriorAddress(root));

    // What an interior reference in a stack slot holds: the address inside its object that a ref or a span points to.
    private static string? InteriorAddress(ClrStackRoot root) =>
        root is { IsInterior: true, Address: not 0 }
        && root.Object.Type?.Heap.Runtime.DataTarget.DataReader is { } memory
        && memory.ReadPointer(root.Address, out ulong held)
        && held != 0
            ? Hex.Address(held)
            : null;

    // "rbp-0x90", "rbx".
    private static string Register(string name, int offset) => offset switch
    {
        0 => name,
        < 0 => $"{name}-0x{-(long)offset:x}",
        _ => $"{name}+0x{offset:x}",
    };
}

/// <summary>The thread whose stack a <see cref="StackReport"/> reads.</summary>
public sealed record StackThread
{
    /// <summary>The thread's managed ID.</summary>
    public required int ManagedThreadId { get; init; }

    /// <summary>The operating system's ID of the thread; 0 when it has none, such as a thread that has not started.</summary>
    public required uint OSThreadId { get; init; }

    /// <summary>Address of the runtime's native thread object.</summary>
    public required string Address { get; init; }

    /// <summary>
    /// Whether the thread was running when the dump was written; a thread that ended can keep its ID for a while, and one
    /// that has not started has an ID as well (<c>unstarted</c> among the state flags of its row). A thread the runtime
    /// does not know is one the dump holds, so it was running.
    /// </summary>
    public required bool IsAlive { get; init; }

    /// <summary>Whether it is the thread that runs finalizers.</summary>
    public required bool IsFinalizer { get; init; }

    /// <summary>Whether it is a thread of the garbage collector.</summary>
    public required bool IsGc { get; init; }

    /// <summary>The highest address of the thread's stack; null when the dump does not record it, as dumps of Linux and macOS do not.</summary>
    public required string? StackBase { get; init; }

    /// <summary>The lowest address of the thread's stack; null when the dump does not record it.</summary>
    public required string? StackLimit { get; init; }

    /// <summary>The exception the thread is throwing or handling; null when there is none.</summary>
    public required ObjectRef? CurrentException { get; init; }
}

/// <summary>A page of a thread's frames.</summary>
/// <param name="Total">Number of frames on the stack, or of those read when <see cref="TotalIsLowerBound"/>.</param>
/// <param name="TotalIsLowerBound">
/// True when the runtime's walk of the stack stopped at 4096 frames, as in runaway recursion or a corrupt stack: the
/// thread has more frames than <see cref="Total"/>, and the outermost ones are not listed.
/// </param>
/// <param name="Skip">Number of frames left out before <see cref="Items"/>; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether frames follow <see cref="Items"/>.</param>
/// <param name="Items">The frames, innermost first.</param>
public sealed record StackFrames(int Total, bool TotalIsLowerBound, int Skip, bool Truncated, IReadOnlyList<ThreadFrame> Items);

/// <summary>One frame of a thread's stack.</summary>
public sealed record ThreadFrame
{
    /// <summary>Position on the stack, from 0 for the innermost frame.</summary>
    public required int Index { get; init; }

    /// <summary>What kind of frame it is.</summary>
    public required FrameKind Kind { get; init; }

    /// <summary>
    /// <c>Namespace.Type.Method</c> for a managed frame, as other reports name frames; the runtime's name for a runtime
    /// frame; for a native frame, <c>module!function+0x1d</c> when the function that holds the instruction is named (see
    /// <see cref="Symbol"/>), else <c>module+0x98e31</c>, else the instruction's address.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// File name of the module that contains the method, or for a native frame the instruction; null for runtime
    /// frames, for dynamic methods, which no module defines, and for a native frame in no module.
    /// </summary>
    public required string? Module { get; init; }

    /// <summary>Address of the next instruction to run in the frame: for every frame but the innermost, where the call it made returns to.</summary>
    public required string InstructionPointer { get; init; }

    /// <summary>The frame's stack pointer.</summary>
    public required string StackPointer { get; init; }

    /// <summary>
    /// The frame's method; for a runtime frame, the method it stands for, such as the native method an InlinedCallFrame
    /// calls, and null when it stands for none.
    /// </summary>
    public required MethodRef? Method { get; init; }

    /// <summary>
    /// Offset in the method's IL of the instruction the frame is at: for every frame but the innermost, of the call
    /// it made, as debuggers show it. Null when not known; <see cref="IlOffsetNote"/> says why.
    /// </summary>
    public required int? IlOffset { get; init; }

    /// <summary>Why <see cref="IlOffset"/> is not known; null when it is, and for runtime frames, which run no IL.</summary>
    public required IlOffsetNote? IlOffsetNote { get; init; }

    /// <summary>The source line of that IL instruction; null when not known, and <see cref="SourceNote"/> says why.</summary>
    public required SourceLocation? Source { get; init; }

    /// <summary>Why <see cref="Source"/> is not known; null when it is, and for runtime frames.</summary>
    public required SourceNote? SourceNote { get; init; }

    /// <summary>
    /// The references to objects this frame holds, in its stack slots and registers, as the garbage collector reports
    /// them; null when the thread's roots were not read, and the report's <c>rootsNote</c> says why.
    /// </summary>
    public required IReadOnlyList<StackRoot>? Roots { get; init; }

    /// <summary>Why <see cref="Roots"/> may not be exactly the references the frame holds; null when they are, or were not read.</summary>
    public required FrameRootsNote? RootsNote { get; init; }

    /// <summary>
    /// The frame's arguments, <c>this</c> first, with their values where the frame stands; null for a runtime frame, and
    /// when they were not read: the report's <c>variablesNote</c>, or this frame's, says why.
    /// </summary>
    public required IReadOnlyList<FrameVariable>? Arguments { get; init; }

    /// <summary>
    /// The frame's local variables, by their slots in the method's IL, with their values where the frame stands; null for a
    /// runtime frame, and when they were not read: the report's <c>variablesNote</c>, or this frame's, says why.
    /// </summary>
    public required IReadOnlyList<FrameVariable>? Locals { get; init; }

    /// <summary>Why this frame's arguments or local variables were not read when the report's were; null otherwise.</summary>
    public required FrameVariablesNote? VariablesNote { get; init; }

    /// <summary>A native frame's instruction as an offset from its module's start, such as <c>0x98e31</c>; null for other frames.</summary>
    public required string? ModuleOffset { get; init; }

    /// <summary>
    /// The name of the function of a native frame's module that holds the instruction, as native debuggers show it: a
    /// C++ name decoded, without its parameter types, as <c>WKS::gc_heap::mark_object_simple</c>, with template
    /// arguments shown as <c>&lt;…&gt;</c>. It comes from the module's own symbols where they were found, else from the
    /// functions it exports; <see cref="SymbolFrom"/> says which. Null when neither names a function there, for other
    /// frames, and when the module could not be read.
    /// </summary>
    public required string? Symbol { get; init; }

    /// <summary>The instruction's offset from the start of <see cref="Symbol"/>, such as <c>0x1d</c>; null when there is no symbol.</summary>
    public required string? SymbolOffset { get; init; }

    /// <summary>
    /// Whether the module records that <see cref="Symbol"/> holds the instruction: an ELF symbol has a size, and a
    /// Windows module's function table says where the function starts. False when the symbol is the nearest one before
    /// the instruction, which is the function's only if the function between them has no symbol; null when there is no
    /// symbol.
    /// </summary>
    public required bool? SymbolIsExact { get; init; }

    /// <summary>
    /// Where <see cref="Symbol"/> comes from: the module's exports, which name only the functions other modules call; its
    /// full symbol table; its separate debug file; or its PDB. Null when there is no symbol.
    /// </summary>
    public required NativeSymbolSource? SymbolFrom { get; init; }

    /// <summary>How a native frame was found; null for other frames.</summary>
    public required NativeFrameSource? FoundBy { get; init; }

    /// <summary>
    /// Why the frames past this one, toward the thread's start, are not all shown: unwinding stopped here, and no frame
    /// is guessed. Null when they are, and on the frame that started the thread, which has no caller.
    /// </summary>
    public required UnwindNote? UnwindNote { get; init; }
}

/// <summary>
/// An argument or a local variable of a frame, and its value where the frame stands, as the runtime reads it for
/// debuggers: from where the JIT recorded the variable lives at the frame's instruction.
/// </summary>
public sealed record FrameVariable
{
    /// <summary>Its position: an argument's, counting <c>this</c>, or a local variable's slot in the method's IL.</summary>
    public required int Index { get; init; }

    /// <summary>
    /// The parameter's name, or <c>this</c>; for a local, the name the module's PDB gives its slot where the frame
    /// stands. Null when not known: for a variable the compiler made for itself, which the PDB does not name, and for
    /// the locals of a module whose PDB is not read, as the frame's <c>sourceNote</c> says.
    /// </summary>
    public required string? Name { get; init; }

    /// <summary>
    /// Its declared type, as the runtime names types: <c>System.Int32</c>, <c>Shop.Order</c>, <c>System.Int32&amp;</c>
    /// for a <c>ref</c>, or a type parameter's name; null when the module's metadata could not be read.
    /// </summary>
    public required string? Type { get; init; }

    /// <summary>What it holds: a reference, a value, or a struct, whose fields are in <c>fields</c>.</summary>
    public required ObjectValueKind Kind { get; init; }

    /// <summary>
    /// Whether the JIT compiler recorded where the variable lives at the frame's instruction, so that its value was read.
    /// Unoptimized code keeps every variable on the stack. In optimized code a variable without a recorded location can be
    /// one the code no longer needs, or one it still has, such as a <c>decimal</c> whose parts are in several registers.
    /// </summary>
    public required bool Available { get; init; }

    /// <summary>The stack address the variable lives at; null when it lives in a register, in more than one place, or is not available.</summary>
    public required string? Home { get; init; }

    /// <summary>
    /// Whether it lives in a register, wholly or in part. A caller's frame holds the registers the methods it called
    /// saved for it.
    /// </summary>
    public required bool InRegister { get; init; }

    /// <summary>
    /// A value's value as invariant text, as an object field's: <c>true</c> or <c>false</c>, a decimal integer, a
    /// floating-point number, the character, or <c>0x</c> hexadecimal for a pointer, a <c>ref</c>, a native integer, and a
    /// value of a type parameter or of a type the runtime has not loaded. For the <c>this</c> of a struct's method,
    /// the address of the struct it refers to. Null for other kinds and when the variable is not available.
    /// </summary>
    public required string? Value { get; init; }

    /// <summary>The name of the enum member whose value <c>value</c> is; null when the variable is not an enum or no member has the value.</summary>
    public required string? EnumMember { get; init; }

    /// <summary>The address a reference holds; null for other kinds, for a null reference, and when the variable is not available.</summary>
    public required string? Address { get; init; }

    /// <summary>The type of the object at <c>address</c>; null when no object starts there.</summary>
    public required string? ObjectType { get; init; }

    /// <summary>
    /// A struct's fields, those of structs it holds flattened, with offsets from where it starts; null for other kinds,
    /// and for a struct that is not available, lives in registers, or whose type the runtime does not describe, as a
    /// generic struct.
    /// </summary>
    public required IReadOnlyList<ObjectField>? Fields { get; init; }
}

/// <summary>Why a frame's arguments or local variables were not read. New values may be added; treat an unknown one as "not read".</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<FrameVariablesNote>))]
public enum FrameVariablesNote
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The runtime's data access library walked no frame at this frame's stack pointer and instruction, so neither was read.</summary>
    NotWalked,

    /// <summary>
    /// The runtime's data access library could not read the method's signature, which says what its arguments are, from
    /// its module's metadata, so neither was read.
    /// </summary>
    SignatureNotRead,

    /// <summary>
    /// The arguments were read, the locals not: the runtime reads which locals a method has from its IL header, which
    /// the dump lacks, as a heap dump can, or which a method made while the program ran does not keep.
    /// </summary>
    LocalsNotRead,

    /// <summary>The runtime's data access library failed to read a variable of the frame from the dump, so neither was read.</summary>
    VariablesNotRead,

    /// <summary>
    /// The arguments were read, the locals not: the frame is the wrapper that .NET 11's runtime writes around an async
    /// method, and what it keeps are locals of its own, not those the method declares.
    /// </summary>
    AsyncWrapper,
}

/// <summary>A line of source.</summary>
/// <param name="File">The source file's path, as the compiler recorded it in the PDB.</param>
/// <param name="Line">The line, from 1.</param>
/// <param name="Column">The column, from 1.</param>
public sealed record SourceLocation(string File, int Line, int Column);

/// <summary>A reference to an object that a frame holds.</summary>
/// <param name="Slot">Address of the stack slot that holds it; null when it is in a register.</param>
/// <param name="Register">
/// The register that holds it, or the one the slot is addressed from with the offset, such as <c>rbp-0x90</c>; null
/// when the runtime names none.
/// </param>
/// <param name="Target">The object; null when the reference is not to a valid object.</param>
/// <param name="Interior">Whether it points inside the object rather than at its start, as a <c>ref</c> or a span does.</param>
/// <param name="Pinned">Whether it pins the object, as <c>fixed</c> does.</param>
/// <param name="InteriorAddress">
/// For an interior reference in a stack slot, the address it holds, inside <paramref name="Target"/>; null for a
/// reference to an object's start, and for one in a register.
/// </param>
public sealed record StackRoot(string? Slot, string? Register, ObjectRef? Target, bool Interior, bool Pinned, string? InteriorAddress);

/// <summary>Why a frame's IL offset is not known. New values may be added; treat an unknown one as "not known".</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<IlOffsetNote>))]
public enum IlOffsetNote
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The instruction is in the method's prolog, before its first IL instruction.</summary>
    Prolog,

    /// <summary>The instruction is in the method's epilog, after its last IL instruction.</summary>
    Epilog,

    /// <summary>The runtime maps no IL to the instruction, as for a stub or code the JIT added.</summary>
    NoMap,

    /// <summary>The runtime's map from the frame's native code to its IL could not be read.</summary>
    MapNotRead,

    /// <summary>
    /// The frame runs a version of the method's native code other than its current one, such as tier-0 code or code
    /// compiled to replace a long-running loop on the stack, and the runtime's map of that version could not be read.
    /// </summary>
    OtherCode,

    /// <summary>
    /// The frame runs none of the method's IL: it is the wrapper that .NET 11's runtime writes around an async method, for
    /// callers that want its task. The method's own code runs in the frame it called, or ran before.
    /// </summary>
    AsyncWrapper,
}

/// <summary>Why a frame's source line is not known. New values may be added; treat an unknown one as "not known".</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<SourceNote>))]
public enum SourceNote
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The module records no PDB and embeds none, as a module built without debug information or emitted at run time.</summary>
    NoPdb,

    /// <summary>The module's PDB is neither where it was written, next to the module, in the symbol cache, nor on a symbol server asked; the dump's symbol notes say where to put it.</summary>
    PdbNotFound,

    /// <summary>The module's PDB is a Windows PDB, which DumpMiner does not read; build with portable PDBs.</summary>
    WindowsPdb,

    /// <summary>The PDB has no source line for the instruction, as for code the compiler generated.</summary>
    NoSequencePoint,

    /// <summary>The frame's IL offset is not known.</summary>
    NoIlOffset,
}

/// <summary>Why a stack report does not list the frames' roots. New values may be added; treat an unknown one as "not read".</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<StackRootsNote>))]
public enum StackRootsNote
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>
    /// The thread is throwing an exception from managed code on .NET 10 or earlier, whose runtime crashes the reading
    /// process while it reports such a thread's references, as SOS's <c>gcroot</c> does on such a dump.
    /// </summary>
    ExceptionDispatch,

    /// <summary>
    /// The dump holds no registers for the thread, so its stack cannot be walked: the report lists neither frames nor
    /// roots.
    /// </summary>
    NoThreadContext,

    /// <summary>
    /// The dump is damaged and lost the thread's stack: its memory is not in the dump, or reads as zeros, as in a file that
    /// was copied in part. The report lists neither .NET frames nor roots, though the thread may have both.
    /// </summary>
    StackNotInDump,

    /// <summary>
    /// The runtime's walk from the registers the dump saved for the thread found no .NET frame, so the report lists no
    /// .NET frame and no roots: the thread runs no managed code, or it stopped in native code that the walk cannot get
    /// past, as a thread that overflowed its stack can on Windows. For a stack overflow, the analysis reads the methods
    /// that recursed from return addresses on the stack (DM0013). A thread that throws, whose walk shows frames of the
    /// runtime but no .NET method, gets this note too.
    /// </summary>
    NoFrames,

    /// <summary>
    /// The thread runs no managed code: it is in preemptive mode, its stack has no managed frame and no runtime frame that
    /// reports references, and, where the runtime publishes them (.NET 11), its native code protects no object for the
    /// thread, as for the garbage collector's background thread or an idle finalizer thread. The garbage collector finds
    /// no references on such a stack, so a word there that holds an object's address is left from earlier work, and
    /// DumpMiner does not count it as a reference to the object.
    /// </summary>
    NoManagedCode,
}

/// <summary>Why the references a stack frame lists may not be exactly those it holds. New values may be added; treat an unknown one as "may not be exact".</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<FrameRootsNote>))]
public enum FrameRootsNote
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>
    /// The thread runs the frame's code at an instruction where the runtime never stops it for a garbage collection:
    /// neither in a range compiled to be interruptible nor at a safe point, as in the method's prolog or an epilog, or
    /// between the calls of code that is stopped only at calls. The runtime's report of the frame is not exact there: a
    /// reference held only for some instructions, as in a register, can be missing, or listed after it is gone; and in
    /// the prolog or an epilog, where the frame is not yet or no longer set up, a slot listed can be part of the frame
    /// that called it.
    /// </summary>
    StoppedOutsideSafePoint,

    /// <summary>
    /// Neither the dump nor the module's file holds the GC information of the frame's code, as a Windows heap dump holds
    /// little of that of code compiled while the process ran. The runtime reads it to find what a frame holds, so it
    /// reports nothing this frame holds, though the frame may hold references.
    /// </summary>
    GCInformationMissing,
}

/// <summary>Why a stack report found a thread but lists no frames of it. New values may be added; treat an unknown one as "no frames".</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<StackThreadNote>))]
public enum StackThreadNote
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>
    /// The operating system thread has no record in the runtime, so it never ran managed code: a thread the runtime
    /// started for itself, as its signal handler or event pipe, or one of native code. Its frames are all native.
    /// </summary>
    NoRuntimeThread,
}

/// <summary>
/// A thread's frames and the references to objects each holds, as the garbage collector reports them, read once for a
/// stack report or for the stack roots of an object.
/// </summary>
/// <param name="Thread">The thread.</param>
/// <param name="Frames">The frames the runtime walks, innermost first.</param>
/// <param name="WithNative">Whether the native frames between them were asked for, which unwinding from each frame's registers finds.</param>
/// <param name="Cut">
/// Whether the walk stopped at <see cref="ClrMapping.MaxStackDepth"/> frames, as in runaway recursion: the thread has
/// frames past <see cref="Frames"/>.
/// </param>
/// <param name="RootsNote">Why the references were not read; null when they were.</param>
/// <param name="Roots">The references by the stack pointer and instruction of the frame that holds them; null when not read.</param>
/// <param name="FrameNotes">
/// Why the references of a frame, by its stack pointer and instruction, may not be those it holds; null when the
/// references were not read.
/// </param>
internal sealed record StackWalk(
    ClrThread Thread,
    ClrStackFrame[] Frames,
    bool WithNative,
    bool Cut,
    StackRootsNote? RootsNote,
    ILookup<(ulong StackPointer, ulong InstructionPointer), ClrStackRoot>? Roots,
    IReadOnlyDictionary<(ulong StackPointer, ulong InstructionPointer), FrameRootsNote>? FrameNotes)
{
    private IReadOnlyList<StackEntry>? _entries;

    /// <summary>Reads the thread's frames and references.</summary>
    /// <param name="session">The open dump.</param>
    /// <param name="runtime">Its runtime.</param>
    /// <param name="thread">The thread.</param>
    /// <param name="withNative">Whether the native frames between them will be asked for, which unwinding from each frame's registers finds.</param>
    public static StackWalk Read(DumpSession session, ClrRuntime runtime, ClrThread thread, bool withNative = false)
    {
        IDataReader memory = runtime.DataTarget.DataReader;
        // A stack is walked from the registers the dump saved for the thread. Without them the runtime's library walks no
        // frame, though it reports what the thread holds from its last call to native code outwards.
        bool hasRegisters = ThreadRegisters.Read(memory, thread.OSThreadId, new byte[ThreadRegisters.ContextSize]) is not null;
        // A stack that overflowed holds hundreds of thousands of frames; the innermost show the recursion.
        ClrStackFrame[] walked = hasRegisters ? [.. ThreadWalk.Frames(thread, includeContext: true, maxFrames: ClrMapping.MaxStackDepth + 1)] : [];
        bool cut = walked.Length > ClrMapping.MaxStackDepth;
        // ClrMD names no dynamic method, such as the code of a compiled regular expression; the runtime's library does.
        ClrStackFrame[] frames = [.. walked.Take(ClrMapping.MaxStackDepth).Where(f => ClrMapping.Frame(f) is not null || StackReport.DynamicMethodAt(session.Dac, f) is not null)];
        StackRootsNote? rootsNote = !hasRegisters ? StackRootsNote.NoThreadContext
            : ThreadWalk.IsLost(thread) ? StackRootsNote.StackNotInDump
            : frames.Length == 0 ? StackRootsNote.NoFrames
            : StackReport.DispatchesException(session, runtime, frames) ? StackRootsNote.ExceptionDispatch
            : HeapGraph.HoldsNoReferences(thread, frames, HeapGraph.ProtectedObjectsOffset(runtime)) ? StackRootsNote.NoManagedCode
            : thread.LastThrown is not null && !frames.Any(static f => f.Kind == ClrStackFrameKind.ManagedMethod) ? StackRootsNote.NoFrames
            : null;
        ILookup<(ulong, ulong), ClrStackRoot>? roots = rootsNote is null
            ? ThreadWalk.Roots(thread)
                .Where(r => r.StackFrame is not null && !StackReport.RefersToStack(r, runtime.Heap, memory))
                .ToLookup(r => (r.StackFrame!.StackPointer, r.StackFrame.InstructionPointer))
            : null;
        return new StackWalk(thread, frames, withNative, cut, rootsNote, roots, roots is null ? null : NotesOf(session, runtime, thread, frames));
    }

    /// <summary>Why the references of <paramref name="frame"/> may not be exactly those it holds; null when they are, or were not read.</summary>
    public FrameRootsNote? RootsNoteOf(ClrStackFrame frame) =>
        FrameNotes?.TryGetValue((frame.StackPointer, frame.InstructionPointer), out FrameRootsNote note) == true ? note : null;

    // The frames whose GC information neither the dump nor the module's file holds, of which the runtime reports
    // nothing; and the frame the thread runs, at the instruction its registers hold rather than waiting for a call to
    // return, where that instruction is one the runtime never stops it at for a garbage collection.
    private static Dictionary<(ulong, ulong), FrameRootsNote> NotesOf(DumpSession session, ClrRuntime runtime, ClrThread thread, ClrStackFrame[] frames)
    {
        Dictionary<(ulong, ulong), FrameRootsNote> notes = [];
        // A recursion repeats one return address thousands of times.
        Dictionary<ulong, (GcInfoReading, uint)?> read = [];
        (ulong, ulong)? registers = ThreadRegisters.WalkStart(runtime.DataTarget.DataReader, thread.OSThreadId, new byte[ThreadRegisters.ContextSize]);
        // The frame that the thread runs need not be the first: a method that calls native code stands below the frame that it
        // made for the runtime, also before the call and after it.
        foreach (ClrStackFrame frame in frames)
        {
            if (frame.Kind != ClrStackFrameKind.ManagedMethod)
            {
                continue;
            }

            if (!read.TryGetValue(frame.InstructionPointer, out (GcInfoReading, uint)? found))
            {
                read[frame.InstructionPointer] = found = GcInfoHeader.Of(session, runtime, frame.InstructionPointer);
            }

            if (found is not var (reading, offset))
            {
                continue;
            }

            if (reading.Missing)
            {
                notes[(frame.StackPointer, frame.InstructionPointer)] = FrameRootsNote.GCInformationMissing;
            }
            else if (registers == (frame.InstructionPointer, frame.StackPointer) && reading.Header is { } gc && !gc.ReportsRunningCodeAt(offset))
            {
                notes[(frame.StackPointer, frame.InstructionPointer)] = FrameRootsNote.StoppedOutsideSafePoint;
            }
        }

        return notes;
    }

    /// <summary>The references a frame holds; null when they were not read.</summary>
    public IEnumerable<ClrStackRoot>? RootsOf(ClrStackFrame frame) => Roots?[(frame.StackPointer, frame.InstructionPointer)];

    /// <summary>
    /// The thread's whole stack as a stack report numbers it: <see cref="Frames"/> with the native frames between and
    /// around them where native frames are read, read on first use.
    /// </summary>
    public IReadOnlyList<StackEntry> Entries(DumpSession session, CancellationToken cancellationToken)
    {
        if (_entries is null)
        {
            IDataReader memory = session.Runtime!.DataTarget.DataReader;
            // Native unwinding starts from the thread's registers and those of the frames, so it needs both.
            _entries = WithNative && RootsNote != StackRootsNote.NoThreadContext && NativeStack.Supports(memory)
                ? NativeStack.Read(session.NativeModules, memory, session.Runtime, Thread.OSThreadId, Frames, Cut, cancellationToken)
                : [.. Frames.Select((_, i) => new RuntimeEntry(i, null))];
        }

        return _entries;
    }

    /// <summary>Where the frame at <paramref name="index"/> of <see cref="Frames"/> stands in <see cref="Entries"/>.</summary>
    public int PositionOf(int index, DumpSession session, CancellationToken cancellationToken) =>
        Entries(session, cancellationToken).Index().First(e => e.Item is RuntimeEntry { Index: var walked } && walked == index).Index;
}

/// <summary>Which frames a <see cref="StackReport"/> lists.</summary>
public sealed record StackOptions
{
    /// <summary>Default <see cref="Top"/>.</summary>
    public const int DefaultTop = 100;

    /// <summary>Number of frames to leave out first, from the innermost.</summary>
    public int Skip { get; init; }

    /// <summary>Most frames listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    internal static void Validate(StackOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
    }
}

/// <summary>The dump has no thread with the managed or operating system ID asked for.</summary>
public sealed class UnknownThreadException : Exception
{
    /// <summary>Creates the exception for <paramref name="managedThreadId"/>.</summary>
    public UnknownThreadException(int managedThreadId)
        : base($"The dump has no managed thread {managedThreadId}.") => ManagedThreadId = managedThreadId;

    /// <summary>Creates the exception for <paramref name="osThreadId"/>.</summary>
    public UnknownThreadException(uint osThreadId)
        : base($"The dump has no thread with OS thread ID 0x{osThreadId:x}.") => OSThreadId = osThreadId;

    /// <inheritdoc/>
    public UnknownThreadException()
    {
    }

    /// <inheritdoc/>
    public UnknownThreadException(string message)
        : base(message)
    {
    }

    /// <inheritdoc/>
    public UnknownThreadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The managed ID asked for; 0 when an operating system thread ID was asked for.</summary>
    public int ManagedThreadId { get; }

    /// <summary>The operating system thread ID asked for; null when a managed ID was asked for.</summary>
    public uint? OSThreadId { get; }
}
