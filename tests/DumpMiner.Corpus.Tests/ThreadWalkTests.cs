// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Native;
using Iced.Intel;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

public sealed class ThreadWalkTests
{
    private const int LongestInstruction = 15;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    public static TheoryData<string> Crashes => CorpusCase.CrashIds("crash-programs-");

    public static TheoryData<string> AllCrashes => CorpusCase.CrashIds();

    public static TheoryData<string> NativeCalls => [.. CorpusCase.IdsOf("finalizer-short-call")];

    // For a thread on whose stack the runtime's walk finds no frame, ClrMD gives what was last in a shared buffer. Here that
    // is always a method of another thread, as after a walk of the main thread, whose outermost frame is Main's. The
    // runtime's library, asked for the same walk, tells which method a thread is in, if any. It gives no walk of a thread whose
    // registers the dump lacks, as one that started while Windows wrote the dump.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_thread_shows_no_method_of_the_thread_walked_before_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        ClrStackFrame? other = runtime.Threads.SelectMany(static t => ThreadWalk.Frames(t, includeContext: true)).FirstOrDefault(IsMethod);
        Assert.SkipWhen(other is null || session.Dac?.Frames(other.Thread!.OSThreadId, Position(other)) is null, $"{id}: no thread runs managed code, or the runtime's library is not asked for its walk.");

        using OpenDump dump = corpusCase.Open();
        foreach (ClrThread thread in dump.Runtime.Threads.Where(static t => t.IsAlive))
        {
            byte[] shared = ArrayPool<byte>.Shared.Rent(other.Context.Length);
            other.Context.CopyTo(shared);
            ArrayPool<byte>.Shared.Return(shared);

            (ulong, ulong)? found = ThreadWalk.Frames(thread).FirstOrDefault(IsMethod) is { } first ? Position(first) : null;

            (ulong, ulong)? expected = (session.Dac.Frames(thread.OSThreadId, found) ?? [])
                .Where(f => runtime.GetMethodByInstructionPointer(f.InstructionPointer) is not null)
                .Select(static f => ((ulong, ulong)?)(f.StackPointer, f.InstructionPointer)).FirstOrDefault()
                ?? NamedCaller(thread);
            Assert.True(expected == found, $"Thread {thread.ManagedThreadId}: {found}, and the runtime's library says {expected}.");
        }

        // Where the library cannot walk from the managed code that called native code, as the test below has it.
        static (ulong, ulong)? NamedCaller(ClrThread thread) =>
            (thread.Runtime.DataTarget.DataReader as WalkContextReader)?.ManagedCaller(thread.OSThreadId) is { } caller && thread.Runtime.GetMethodByInstructionPointer(caller.Rip) is not null
                ? (caller.StackPointer, caller.Rip)
                : null;

        static bool IsMethod(ClrStackFrame frame) => frame is { Kind: ClrStackFrameKind.ManagedMethod, Method: not null };

        static (ulong, ulong) Position(ClrStackFrame frame) => (frame.StackPointer, frame.InstructionPointer);
    }

    // On Windows the thread's own registers are often what was last in that buffer. ClrMD keeps the frames that it found.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_thread_that_stands_in_native_code_shows_no_frame_there(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.Equal(Frames(static (_, registers) => registers.Clear()), Frames(static (thread, registers) =>
            ThreadRegisters.WalkStart(thread.Runtime.DataTarget.DataReader, thread.OSThreadId, registers)));

        (uint, ulong, ulong)[] Frames(Action<ClrThread, Span<byte>> fill)
        {
            using OpenDump dump = corpusCase.Open();
            return [.. dump.Runtime.Threads.Where(static t => t.IsAlive).SelectMany(thread =>
            {
                byte[] shared = ArrayPool<byte>.Shared.Rent(ThreadRegisters.ContextSize);
                fill(thread, shared);
                ArrayPool<byte>.Shared.Return(shared);
                return ThreadWalk.Frames(thread).Select(static f => (f.Thread!.OSThreadId, f.InstructionPointer, f.StackPointer));
            })];
        }
    }

    // A heap dump that .NET 8 writes on Windows can lack the unwind information of the method that called native code, which is
    // right behind the method's code. The library then walks nothing, and the thread would look as if it ran no .NET code.
    [Theory]
    [MemberData(nameof(NativeCalls))]
    public void The_caller_of_native_code_is_shown_where_the_library_cannot_walk_from_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(OperatingSystem.IsLinux() && corpusCase.Architecture == "x64", "Memory is taken out of an x64 Linux core only.");
        Assert.SkipWhen(corpusCase.IsBetweenFinalizers(), $"{id} was written between two finalizers.");
        (string? caller, string? message, ulong end) = Finalizer(corpusCase.DumpPath);
        Assert.NotNull(caller);

        string copy = Path.GetTempFileName();
        try
        {
            File.Copy(corpusCase.DumpPath, copy, overwrite: true);
            DumpMemory.Hide(copy, [(end, end + 8)]);

            (string? callerLeft, string? messageLeft, ulong endLeft) = Finalizer(copy, walks: false);
            Assert.Equal((caller, end), (callerLeft, endLeft));
            Assert.Equal($"{message} This does not rule the problem out, because the dump is damaged: some or all of the methods that 1 thread runs cannot be found.", messageLeft);
            Assert.Equal(UnwindNote.CallerMemoryMissing, NoteOfNativeCall(corpusCase, copy));
        }
        finally
        {
            File.Delete(copy);
        }

        (string? Caller, string? Message, ulong End) Finalizer(string path, bool walks = true)
        {
            using OpenDump dump = corpusCase.Open(path);
            ClrThread finalizer = dump.Runtime.Threads.Single(static t => t.IsFinalizer);
            Assert.Equal(walks, finalizer.EnumerateStackTrace().Any());
            ClrStackFrame frame = ThreadWalk.Frames(finalizer).First();
            AnalysisReport report = AnalysisRunner.CreateDefault().Analyze(path, new AnalysisOptions { Dump = corpusCase.OpenOptions }, TestContext.Current.CancellationToken);

            using var session = DumpSession.Open(path, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
            DacCodeHeader code = session.Dac!.CodeHeaderAt(frame.InstructionPointer)!;
            return (frame.Method?.Signature, report.Rules.Single(static r => r.RuleId == "DM0005").Message, (code.Start + code.Size + 3) & ~3UL);
        }
    }

    // A heap dump that .NET 8 writes on Windows lacks what the runtime keeps of the finalizer that called the method, such as the
    // pointer right before its code. The library then ends the walk without an error, as where native code called the method.
    [Theory]
    [MemberData(nameof(NativeCalls))]
    public void A_walk_that_ends_at_a_method_which_managed_code_called_says_so(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(OperatingSystem.IsLinux() && corpusCase.Architecture == "x64", "Memory is taken out of an x64 Linux core only.");
        Assert.SkipWhen(corpusCase.IsBetweenFinalizers(), $"{id} was written between two finalizers.");
        ulong caller;
        using (var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            caller = session.Dac!.CodeHeaderAt(Methods(session)[1].InstructionPointer)!.Start;
        }

        string copy = Path.GetTempFileName();
        try
        {
            File.Copy(corpusCase.DumpPath, copy, overwrite: true);
            DumpMemory.Hide(copy, [(caller - sizeof(ulong), caller)]);
            using (var session = DumpSession.Open(copy, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
            {
                Assert.Single(Methods(session));

                // The library says here that it lacks memory. On Windows it can end the walk without a word, and then only where the
                // compiler keeps its code tells of the caller.
                Assert.True(ThreadWalk.IsCalledByManaged([.. ThreadWalk.Frames(session.Runtime!.Threads.Single(static t => t.IsFinalizer), includeContext: true)], session.Dac!));
            }

            Assert.Equal(UnwindNote.CallerMemoryMissing, NoteOfNativeCall(corpusCase, copy));
        }
        finally
        {
            File.Delete(copy);
        }

        static ClrStackFrame[] Methods(DumpSession session) =>
            [.. ThreadWalk.Frames(session.Runtime!.Threads.Single(static t => t.IsFinalizer)).Where(static f => f.Kind == ClrStackFrameKind.ManagedMethod)];
    }

    // A finalizer called it. A heap dump of Windows can lack what leads there, and then nothing tells who the caller was.
    [Theory]
    [MemberData(nameof(NativeCalls))]
    public void The_caller_of_native_code_is_not_said_to_have_been_called_by_native_code(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Only the native stacks of x64 are read, which lead to the caller.");
        Assert.SkipWhen(corpusCase.IsBetweenFinalizers(), $"{id} was written between two finalizers.");
        Assert.NotEqual(UnwindNote.NoCallerRegisters, NoteOfNativeCall(corpusCase, corpusCase.DumpPath));
    }

    private static UnwindNote? NoteOfNativeCall(CorpusCase corpusCase, string path)
    {
        using var session = DumpSession.Open(path, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        int finalizer = session.Runtime!.Threads.Single(static t => t.IsFinalizer).ManagedThreadId;
        StackReport report = StackReport.Read(session, finalizer, new StackOptions { Top = 0 }, TestContext.Current.CancellationToken);
        return report.Frames!.Items.First(static f => f.Method is not null).UnwindNote;
    }

    // The library of .NET 10 crashes the test, too, when it reads the registers of code that threw from its own memory.
    // Which objects they refer to is checked against the registers that its walk gives for the same frame.
    [Theory]
    [MemberData(nameof(Crashes))]
    public void A_thread_that_throws_refers_to_what_its_registers_hold(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        int throwing = 0, inRegisters = 0;
        foreach (ClrThread thread in session.Runtime!.Threads.Where(static t => t.IsAlive))
        {
            ClrStackFrame[] frames = [.. ThreadWalk.Frames(thread, includeContext: true)];
            int thrown = Array.FindIndex(frames, static f => f is { Kind: ClrStackFrameKind.Runtime, FrameName: ThrowRegisters.FrameName });
            if (thrown < 0)
            {
                continue;
            }

            throwing++;
            Dictionary<ulong, ClrStackFrame> callers = frames[thrown..].Where(static f => f.Kind == ClrStackFrameKind.ManagedMethod).DistinctBy(static f => f.StackPointer).ToDictionary(static f => f.StackPointer);
            foreach (ClrStackRoot root in thread.EnumerateStackRoots())
            {
                Assert.True(root.IsInterior || root.Object.IsNull || root.Object.IsValid, $"Thread {thread.ManagedThreadId} refers to {root.Object.Address:x}, which is no object.");
                // Of a reference to a struct on the stack or to a field, the library names the object there.
                if (root is { Address: 0, IsInterior: false, RegisterName: { } register, StackFrame: { } holder } && callers.TryGetValue(holder.StackPointer, out ClrStackFrame? frame) && Register(corpusCase.Architecture, frame.Context, register) is { } value)
                {
                    Assert.True(value == root.Object.Address, $"Thread {thread.ManagedThreadId}, {holder.Method}: {register} is {value:x}, and the frame refers to {root.Object.Address:x}.");
                    inRegisters++;
                }
            }
        }

        Assert.SkipWhen(throwing == 0 && corpusCase.RuntimeMajorVersion < 10, "The runtime keeps the registers in another kind of frame.");
        Assert.NotEqual(0, throwing);
        // Code that the JIT did not optimize keeps its variables on the stack.
        Assert.True(inRegisters > 0 || corpusCase is not { Architecture: "x64", Scenario: "crash-programs-hot" }, "No frame refers to an object through a register.");
    }

    // The runtime links its frame below the code that throws before it notes the exception for the thread.
    [Theory]
    [MemberData(nameof(Crashes))]
    public void A_thread_that_throws_has_its_registers_before_its_exception_is_noted(string id) => AssertThrowIsReadWithout(
        CorpusCase.Load(id),
        static (runtime, _) =>
        {
            Dictionary<ulong, ulong> handles = runtime.EnumerateHandles().ToDictionary(static h => h.Address, static h => h.Object.Address);
            return Zeroed([.. runtime.Threads.Where(static t => t.LastThrown is not null).SelectMany(t => WordsOf(runtime, t.Address, t.LastThrown!.Address, handles))]);
        },
        static runtime => Assert.All(runtime.Threads, static t => Assert.Null(t.LastThrown)));

    [Theory]
    [MemberData(nameof(Crashes))]
    public void A_register_whose_place_the_dump_does_not_tell_is_read_from_the_frame(string id) => AssertThrowIsReadWithout(
        CorpusCase.Load(id),
        static (_, frames) => Zeroed([.. frames.SelectMany(static f => Enumerable.Range(0, 32).Select(i => f + (ulong)(3 + i) * sizeof(ulong)))]),
        static _ => { });

    // The process that the dump was written of can have had its memory where this one has it, and a large heap everywhere near it.
    [Theory]
    [MemberData(nameof(Crashes))]
    public void The_registers_of_a_throw_are_read_where_the_dump_holds_something_too(string id) => AssertThrowIsReadWithout(
        CorpusCase.Load(id),
        static (_, _) => static copy =>
        {
            const ulong Region = 1UL << 40;
            ulong here = (ulong)Marshal.UnsafeAddrOfPinnedArrayElement(GC.AllocateUninitializedArray<ulong>(1, pinned: true), 0);
            DumpMemory.AddZeros(copy, here & ~(Region - 1), (here | (Region - 1)) + 1);
        },
        static _ => { });

    private static Action<string> Zeroed(ulong[] words)
    {
        Assert.NotEmpty(words);
        return copy => Array.ForEach(words, at => DumpMemory.Write(copy, at, 0));
    }

    private static IEnumerable<ulong> WordsOf(ClrRuntime runtime, ulong thread, ulong thrown, Dictionary<ulong, ulong> handles) =>
        Enumerable.Range(0, 512).Select(i => thread + (ulong)i * sizeof(ulong))
            .Where(at => runtime.DataTarget.DataReader.ReadPointer(at, out ulong handle) && handles.GetValueOrDefault(handle) == thrown);

    private static void AssertThrowIsReadWithout(CorpusCase corpusCase, Func<ClrRuntime, IReadOnlyList<ulong>, Action<string>> change, Action<ClrRuntime> assertIsChanged)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && corpusCase.Architecture == "x64", "Memory is changed in an x64 Linux core only.");
        Assert.SkipUnless(corpusCase.RuntimeMajorVersion == 10, "Only the library of .NET 10 reads the registers from its own memory.");
        Action<string> changed;
        List<(ulong, ulong, string?)> references;
        using (var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            ulong[] frames = [.. session.Runtime!.Threads.Where(static t => t.IsAlive).SelectMany(static t => ThreadWalk.Frames(t)).Where(static f => f.FrameName == ThrowRegisters.FrameName).Select(static f => f.StackPointer)];
            Assert.NotEmpty(frames);
            changed = change(session.Runtime, frames);
            references = References(session.Runtime);
        }

        string copy = Path.GetTempFileName();
        try
        {
            File.Copy(corpusCase.DumpPath, copy, overwrite: true);
            changed(copy);
            using var session = DumpSession.Open(copy, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
            assertIsChanged(session.Runtime!);
            // Without them, the library can crash the test.
            Assert.NotNull(ThrowRegisters.Find(session.Runtime!, new HashSet<uint>(), TestContext.Current.CancellationToken));
            Assert.Equal(references, References(session.Runtime!));
        }
        finally
        {
            File.Delete(copy);
        }

        static List<(ulong, ulong, string?)> References(ClrRuntime runtime) =>
            [.. runtime.Threads.Where(static t => t.IsAlive).SelectMany(static t => t.EnumerateStackRoots()).Select(static r => (r.Address, r.Object.Address, r.RegisterName))];
    }

    // Before .NET 9, the runtime on Windows does not keep whether a method's own instruction was refused or a helper's. All
    // others do, and there the code and the registers must tell the same.
    [Theory]
    [MemberData(nameof(AllCrashes))]
    public void The_code_and_the_registers_tell_whose_instruction_was_refused(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Only the code of x64 is read.");
        Assert.SkipWhen(OperatingSystem.IsWindows() && corpusCase.RuntimeMajorVersion < 9, "The runtime does not keep it.");

        AssertTold(corpusCase, corpusCase.DumpPath);
    }

    // A heap dump of .NET 8 on Windows has 15 bytes of code before where a method stopped, and in every other process other
    // addresses among them: these can hide where the instructions start.
    [Theory]
    [MemberData(nameof(AllCrashes))]
    public void The_code_next_to_where_it_stopped_tells_it_too(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(OperatingSystem.IsLinux() && corpusCase.Architecture == "x64", "Memory is taken out of an x64 Linux core only.");
        List<(ulong, ulong)> away;
        using (var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            away = CorpusCase.CodeAwayFromFrames(session);
        }

        string copy = Path.GetTempFileName();
        try
        {
            File.Copy(corpusCase.DumpPath, copy, overwrite: true);
            DumpMemory.Hide(copy, away);

            AssertTold(corpusCase, copy);
        }
        finally
        {
            File.Delete(copy);
        }
    }

    private static void AssertTold(CorpusCase corpusCase, string path)
    {
        using var session = DumpSession.Open(path, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        int own = 0;
        List<string> unknown = [], wrong = [];
        foreach (ClrThread thread in session.Runtime!.Threads.Where(static t => t.IsAlive))
        {
            ClrStackFrame[] frames = [.. ThreadWalk.Frames(thread, includeContext: true)];
            for (int i = 1; i < frames.Length; i++)
            {
                if (frames[i - 1].FrameName == ThreadWalk.FaultFrameName && frames[i].Kind == ClrStackFrameKind.ManagedMethod)
                {
                    bool? told = RefusedInstruction.IsOwn(frames[i], X64Registers.From(MemoryMarshal.Read<AMD64Context>(frames[i].Context)), session.Dac);
                    own += told == true ? 1 : 0;
                    string where = $"{frames[i].Method?.Signature} at {frames[i].InstructionPointer:x} on thread {thread.ManagedThreadId}";
                    if (told is null)
                    {
                        unknown.Add(where);
                    }
                    else if (ThreadWalk.Faulted(frames[i], session.Dac) is not { } kept)
                    {
                        unknown.Add(where);
                    }
                    else if (told != kept)
                    {
                        wrong.Add($"{where} is told as {told}");
                    }
                }
            }
        }

        Assert.True(wrong is [], string.Join(", ", wrong));
        Assert.True(unknown.Count <= own / 20, $"It cannot be told of {string.Join(", ", unknown)}, and can of {own}.");
    }

    // The exception keeps where each method was: the instruction that was refused, or a place inside the call that did not
    // return. The walk gives where that call returns to instead, so the two are the same only for the former, and the code
    // before that can belong to another statement. Before .NET 9 the exception keeps the byte before the former too. Outside of
    // Windows it keeps where the call returns to also when the stub that finds the method of an interface was refused, and the
    // instruction there reads nothing through null then, but for one method that was given two nulls. A place inside a call is one
    // byte before where the call returns to, and on Arm64 the whole call, of four bytes.
    [Theory]
    [MemberData(nameof(AllCrashes))]
    public void The_line_of_a_crash_is_the_one_that_the_exception_kept(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ulong before = corpusCase.Architecture == "x64" ? 1UL : 4;
        int crashes = 0, refused = 0, inHelper = 0;
        foreach (ClrThread thread in session.Runtime!.Threads.Where(static t => t.IsAlive))
        {
            if (thread.CurrentException is not { StackTrace: [{ Method: { } method } kept, ..] })
            {
                continue;
            }

            ClrStackFrame[] frames = [.. ThreadWalk.Frames(thread, includeContext: true)];
            if (Array.FindIndex(frames, f => f.Kind == ClrStackFrameKind.ManagedMethod && f.StackPointer == kept.StackPointer && f.InstructionPointer - kept.InstructionPointer <= before) is not (> 0 and var at))
            {
                continue;
            }

            crashes++;
            bool ofFault = frames[at - 1].FrameName == ThreadWalk.FaultFrameName;
            ulong read = ThreadWalk.CodeAddress(frames[at], frames[at - 1], session.Dac);
            bool ofInstruction = ofFault && read == frames[at].InstructionPointer;
            refused += ofInstruction ? 1 : 0;
            inHelper += ofFault && !ofInstruction ? 1 : 0;
            Assert.True(read / before == kept.InstructionPointer / before || (ofInstruction && corpusCase.RuntimeMajorVersion < 9 && read == kept.InstructionPointer + 1)
                || (!OperatingSystem.IsWindows() && ofFault && !ofInstruction && read == kept.InstructionPointer - 1 && (method.Name == "Told" || !ReadsThroughNull(frames[at]))),
                $"Thread {thread.ManagedThreadId}, {method.Signature}: read at {read:x}, and the exception kept {kept.InstructionPointer:x}.");

            // The whole report takes long to read: only where the byte before belongs to other IL.
            int? offset = StackReport.IlOffset(method, read, session).Offset;
            if (offset != StackReport.IlOffset(method, read - before, session).Offset)
            {
                StackReport report = StackReport.Read(session, thread.ManagedThreadId, new StackOptions { Top = 0 }, TestContext.Current.CancellationToken);
                ThreadFrame frame = Assert.Single(report.Frames!.Items, f => f.Kind == FrameKind.Managed && f.StackPointer == Hex.Address(kept.StackPointer));
                Assert.Equal((method.Signature, offset), (method.Signature, frame.IlOffset));
            }
        }

        Assert.NotEqual(0, crashes);
        if (corpusCase.Scenario.StartsWith("crash-shapes-", StringComparison.Ordinal))
        {
            Assert.NotEqual(0, refused);
            Assert.NotEqual(0, inHelper);
        }
    }

    private static bool ReadsThroughNull(ClrStackFrame frame)
    {
        byte[] code = new byte[LongestInstruction];
        frame.Thread!.Runtime.DataTarget.DataReader.Read(frame.InstructionPointer, code);
        X64Registers registers = X64Registers.From(MemoryMarshal.Read<AMD64Context>(frame.Context));
        return new InstructionInfoFactory().GetInfo(Decoder.Create(64, code, frame.InstructionPointer).Decode()).GetUsedMemory()
            .Any(used => used.Access is not (OpAccess.None or OpAccess.NoMemAccess) && used.TryGetVirtualAddress(0, out ulong at, registers.TryGetOperand) && at < NativeFaults.NullPage);
    }

    private static ulong? Register(string architecture, ReadOnlySpan<byte> context, string name) =>
        architecture != "x64" ? null : name.ToUpperInvariant() switch
        {
            "RBX" => MemoryMarshal.Read<AMD64Context>(context).Rbx,
            "RBP" => MemoryMarshal.Read<AMD64Context>(context).Rbp,
            "RSI" => MemoryMarshal.Read<AMD64Context>(context).Rsi,
            "RDI" => MemoryMarshal.Read<AMD64Context>(context).Rdi,
            "R12" => MemoryMarshal.Read<AMD64Context>(context).R12,
            "R13" => MemoryMarshal.Read<AMD64Context>(context).R13,
            "R14" => MemoryMarshal.Read<AMD64Context>(context).R14,
            "R15" => MemoryMarshal.Read<AMD64Context>(context).R15,
            _ => null,
        };
}
