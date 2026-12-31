// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using DumpMiner.Native;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// Native unwinding reads the tables a dump holds, which a damaged or hostile dump can fill with anything: each walk
/// still ends, with a note where it stopped early, and never throws.
/// </summary>
public sealed class NativeUnwindingTests
{
    // CONTEXT_AMD64 | CONTEXT_CONTROL | CONTEXT_INTEGER
    private const uint ControlAndInteger = 0x100003;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Walks_over_damaged_memory_end_with_a_note_and_never_throw(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        IDataReader memory = dump.Runtime.DataTarget.DataReader;
        Assert.SkipUnless(NativeStack.Supports(memory), $"{id}: native frames are not unwound on {memory.TargetPlatform} {memory.Architecture}.");

        ModuleInfo[] modules = [.. dump.Runtime.DataTarget.EnumerateModules()];
        Dictionary<uint, ClrThread> managed = dump.Runtime.Threads.Where(t => t.OSThreadId != 0).DistinctBy(t => t.OSThreadId).ToDictionary(t => t.OSThreadId);
        uint[] threads = [.. (memory is IThreadReader reader ? reader.EnumerateOSThreadIds() : managed.Keys).Distinct()];
        Assert.NotEmpty(threads);

        byte[] buffer = new byte[Marshal.SizeOf<AMD64Context>()];
        Assert.True(threads.Any(t => memory.GetThreadContext(t, ControlAndInteger, buffer)), $"{id}: no thread has registers.");
        var context = X64Registers.From(MemoryMarshal.Read<AMD64Context>(buffer));

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        int stopped = 0;
        // More seeds damage other bytes: DUMPMINER_DAMAGE_SEEDS=200 runs a longer search.
        int seeds = int.TryParse(Environment.GetEnvironmentVariable("DUMPMINER_DAMAGE_SEEDS"), out int n) ? n : 1;
        foreach ((ulong seed, int density) in Enumerable.Range(1, seeds).SelectMany(s => ((int[])[2, 6, 10, 14]).Select(d => ((ulong)s, d))))
        {
            var damaged = new DamagedMemory(memory, seed, density);
            using var set = new NativeModuleSet(modules, damaged, _ => null);
            foreach (uint thread in threads)
            {
                ClrStackFrame[] frames = managed.TryGetValue(thread, out ClrThread? clrThread) ? [.. ThreadWalk.Frames(clrThread, includeContext: true)] : [];
                NativeEntry[] native = [.. NativeStack.Read(set, damaged, dump.Runtime, thread, frames, cut: false, cancellationToken).OfType<NativeEntry>()];
                Assert.InRange(native.Length, 0, (frames.Length + 1) * NativeStack.MaxNativeFrames);
                foreach (NativeEntry frame in native)
                {
                    _ = frame.Symbol();
                }

                stopped += native.Count(f => f.Note is not null);
            }

            // Every module's tables, also those no walk reaches, asked about instructions all over the module.
            var stack = new StackMemory(damaged);
            foreach (ModuleInfo info in modules.Where(m => m.ImageSize > 0))
            {
                NativeModule module = set.Find(info.ImageBase)!;
                UnwindTable? unwind = module.Unwind;
                for (ulong k = 1; k <= 32; k++)
                {
                    X64Registers registers = context.Clone();
                    registers.Rip = module.Base + (k * 0x9E3779B97F4A7C15 % (ulong)info.ImageSize);
                    _ = unwind?.Unwind(registers, stack);
                    _ = unwind?.FunctionStart(registers.Rip);
                    _ = module.FindSymbol(registers.Rip);
                }
            }
        }

        // The damage reached the tables: some walk stopped early and said why.
        Assert.True(stopped > 0, $"{id}: no walk over damaged memory stopped early.");
    }

    // A thread can stop in a precode, the runtime's stub that a call to a method goes through, as when it called a
    // method that was not compiled yet: the runtime names the method at the precode's address, as if it were the
    // method's code, yet its walk lists no frame there. The precode keeps nothing on the stack, so its caller is the
    // return address on top of it. Here a thread is stopped in a precode called from its innermost managed frame.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_thread_stopped_in_a_precode_is_unwound_to_the_code_that_called_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        ClrRuntime runtime = dump.Runtime;
        IDataReader memory = runtime.DataTarget.DataReader;
        Assert.SkipUnless(NativeStack.Supports(memory), $"{id}: native frames are not unwound on {memory.TargetPlatform} {memory.Architecture}.");
        ulong precode = FixupPrecode(runtime);
        Assert.SkipWhen(precode == 0, $"{id}: the dump keeps the code of no fixup precode.");

        byte[] registers = new byte[Marshal.SizeOf<AMD64Context>()];
        var (thread, frames, found) = runtime.Threads
            .Where(t => t.IsAlive && memory.GetThreadContext(t.OSThreadId, ControlAndInteger, registers))
            .Select(t => (Thread: t, Frames: (ClrStackFrame[])[.. ThreadWalk.Frames(t, includeContext: true)]))
            .Select(t => (t.Thread, t.Frames, Caller: t.Frames.FirstOrDefault(static f => f is { Kind: ClrStackFrameKind.ManagedMethod, Method: not null, StackPointer: > 8 })))
            .FirstOrDefault(t => t.Caller is not null);
        Assert.SkipWhen(found is null, $"{id}: no thread runs managed code.");
        ClrStackFrame caller = found;

        var stopped = new ThreadStoppedAt(memory, thread.OSThreadId, precode, caller.StackPointer - 8, caller.InstructionPointer);
        using var modules = new NativeModuleSet([.. runtime.DataTarget.EnumerateModules()], stopped, _ => null);
        IReadOnlyList<StackEntry> entries = NativeStack.Read(modules, stopped, runtime, thread.OSThreadId, frames, cut: false, TestContext.Current.CancellationToken);

        NativeEntry stub = Assert.Single(entries.OfType<NativeEntry>(), e => e.InstructionPointer == precode);
        Assert.Equal((caller.StackPointer - 8, null, NativeFrameSource.ThreadContext, (UnwindNote?)null), (stub.StackPointer, stub.Module, stub.Source, stub.Note));
        // The precode stands inside the frame that called it.
        int called = Assert.Single(entries.Select((e, i) => (Entry: e, At: i)), e => e.Entry is RuntimeEntry r && frames[r.Index] == caller).At;
        Assert.InRange(entries.ToList().IndexOf(stub), 0, called - 1);
    }

    // Before .NET 10, the runtime also names a method at the first instruction of the native function in its own library that
    // implements it. A thread can stop right there, and then runs native code. The function has saved nothing yet, so its caller is
    // the return address on top of the stack. Here a thread is stopped there, called from its innermost managed frame.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_thread_stopped_where_a_function_of_the_runtime_starts_is_unwound_to_the_code_that_called_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipWhen(corpusCase.RuntimeMajorVersion >= 10, $"{id}: the runtime names no method at its own functions.");
        using OpenDump dump = corpusCase.Open();
        ClrRuntime runtime = dump.Runtime;
        IDataReader memory = runtime.DataTarget.DataReader;
        Assert.SkipUnless(NativeStack.Supports(memory), $"{id}: native frames are not unwound on {memory.TargetPlatform} {memory.Architecture}.");
        ulong function = FunctionOfMethod(runtime);
        Assert.SkipWhen(function == 0, $"{id}: the dump does not keep which functions implement methods.");
        var called = runtime.Threads.Where(static t => t.IsAlive)
            .Select(static t => (Thread: t.OSThreadId, Caller: ThreadWalk.Frames(t).FirstOrDefault(static f => f is { Kind: ClrStackFrameKind.ManagedMethod, Method: not null, StackPointer: > 8 })))
            .FirstOrDefault(static t => t.Caller is not null);
        Assert.SkipWhen(called.Caller is null, $"{id}: no thread runs managed code.");
        (ulong ip, ulong sp) = (called.Caller.InstructionPointer, called.Caller.StackPointer);

        var stopped = new ThreadStoppedAt(memory, called.Thread, function, sp - 8, ip);
        using var modules = new NativeModuleSet([.. runtime.DataTarget.EnumerateModules()], stopped, _ => null);
        X64Registers? caller = NativeStack.ManagedCaller(modules, stopped, runtime, called.Thread, TestContext.Current.CancellationToken);
        NativeEntry frame = Assert.Single(NativeStack.Read(modules, stopped, runtime, called.Thread, [], cut: false, TestContext.Current.CancellationToken).OfType<NativeEntry>());

        Assert.False(ClrCode.IsCompiledCode(runtime, function));
        Assert.Equal((ip, sp), (caller?.Rip, caller?.StackPointer));
        Assert.Equal((function, sp - 8, runtime.ClrInfo.ModuleInfo.ImageBase, UnwindNote.ManagedCodeNotListed), (frame.InstructionPointer, frame.StackPointer, frame.Module?.Base, frame.Note));
    }

    // The runtime compiles a method outside every module. ClrMD names no method for the code of a dynamic one, such as a
    // compiled regular expression's, and it also lists a thread's native instruction as a frame without a method.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_managed_frame_outside_modules_stands_in_compiled_code(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        ClrRuntime runtime = dump.Runtime;
        (ulong Base, ulong Size)[] images = [.. runtime.DataTarget.EnumerateModules().Select(m => (m.ImageBase, ModuleImage.Size(m, runtime.DataTarget.DataReader, map: null)))];
        ClrStackFrame[] frames = [.. runtime.Threads.SelectMany(t => ThreadWalk.Frames(t))
            .Where(f => f.Kind == ClrStackFrameKind.ManagedMethod && !images.Any(i => f.InstructionPointer - i.Base < i.Size))];

        Assert.All(frames, f => Assert.True(ClrCode.IsCompiledCode(runtime, f.InstructionPointer), $"0x{f.InstructionPointer:x}: {f}"));
    }

    // The runtime runs a copy of its write barrier, which stores a reference in an object, in memory of no module that no
    // list names. A thread stopped there shows no managed frame in the runtime's walk. The barrier keeps nothing on the
    // stack, so its caller is the return address on top of it. Here a thread is stopped in the barrier, called from its
    // second managed frame.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_thread_stopped_in_the_write_barrier_is_unwound_to_the_code_that_called_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        ClrRuntime runtime = dump.Runtime;
        IDataReader memory = runtime.DataTarget.DataReader;
        Assert.SkipUnless(NativeStack.Supports(memory), $"{id}: native frames are not unwound on {memory.TargetPlatform} {memory.Architecture}.");
        Assert.SkipWhen(runtime.ClrInfo.Flavor == ClrFlavor.Desktop, $"{id}: .NET Framework runs the write barrier in its own module.");
        using var modules = new NativeModuleSet([.. runtime.DataTarget.EnumerateModules()], memory, _ => null);
        ulong barrier = WriteBarrier(runtime, modules, corpusCase);
        var called = runtime.Threads.Where(t => t.IsAlive)
            .Select(t => (Thread: t.OSThreadId, Frames: (ClrStackFrame[])[.. ThreadWalk.Frames(t, includeContext: true)]))
            .Select(t => (t.Thread, t.Frames, Caller: t.Frames.Where(f => f.Kind == ClrStackFrameKind.ManagedMethod).ElementAtOrDefault(1)))
            .FirstOrDefault(t => t.Caller is not null);
        Assert.SkipWhen(called.Caller is null, $"{id}: no thread runs two managed methods.");
        (ulong ip, ulong sp) = (called.Caller.InstructionPointer, called.Caller.StackPointer - 8);

        // The call may be anywhere in the barrier, which stores first and then marks the memory that holds the object.
        NativeEntry first = Assert.Single(Walk(barrier, []));
        NativeEntry later = Assert.Single(Walk(barrier + 0x18, []));
        NativeEntry listed = Assert.Single(Walk(barrier, called.Frames), f => f.InstructionPointer == barrier);

        Assert.Equal((barrier, sp, null, UnwindNote.ManagedCodeNotListed), (first.InstructionPointer, first.StackPointer, first.Module, first.Note));
        Assert.Equal((barrier + 0x18, sp, null, UnwindNote.ManagedCodeNotListed), (later.InstructionPointer, later.StackPointer, later.Module, later.Note));
        Assert.Null(listed.Note);

        NativeEntry[] Walk(ulong instruction, ClrStackFrame[] frames) =>
            [.. NativeStack.Read(modules, new ThreadStoppedAt(memory, called.Thread, instruction, sp, ip), runtime, called.Thread, frames, cut: false, TestContext.Current.CancellationToken).OfType<NativeEntry>()];
    }

    // A call can go through a stub that the runtime generated, such as the one that finds the method that implements an
    // interface's. No list of the runtime's heaps names every stub, and a stub can save up to two registers on the stack
    // before it jumps on. Here a thread stops in memory of no module, called from its second managed frame. In cooperative
    // mode, that can only be such a stub.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_thread_stopped_in_a_stub_is_unwound_to_the_code_that_called_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        ClrRuntime runtime = dump.Runtime;
        IDataReader memory = runtime.DataTarget.DataReader;
        Assert.SkipUnless(NativeStack.Supports(memory), $"{id}: native frames are not unwound on {memory.TargetPlatform} {memory.Architecture}.");
        using var modules = new NativeModuleSet([.. runtime.DataTarget.EnumerateModules()], memory, _ => null);
        ulong stub = runtime.Heap.Segments.Select(static s => s.ObjectRange.Start).First(a => modules.Find(a) is null);
        ulong native = runtime.ClrInfo.ModuleInfo.ImageBase + 0x1000;
        (ClrThread Thread, ClrStackFrame Caller)[] called =
        [
            .. runtime.Threads.Where(static t => t.IsAlive)
                .Select(static t => (Thread: t, Frames: (ClrStackFrame[])[.. ThreadWalk.Frames(t).Take(2)]))
                .Where(t => t.Frames is [{ Kind: ClrStackFrameKind.ManagedMethod }, { Kind: ClrStackFrameKind.ManagedMethod } caller] && memory.ReadPointer(caller.StackPointer - 8) == caller.InstructionPointer)
                .Select(static t => (t.Thread, t.Frames[1])),
        ];
        Assert.SkipUnless(called.Any(static t => t.Thread.GCMode == GCMode.Cooperative), $"{id}: no thread runs managed code called by managed code.");

        foreach ((ClrThread thread, ClrStackFrame caller) in called)
        {
            for (ulong saved = 0; saved <= 2; saved++)
            {
                ulong sp = caller.StackPointer - ((saved + 1) * 8);
                var stopped = new ThreadStoppedAt(memory, thread.OSThreadId, stub, sp, saved == 0 ? caller.InstructionPointer : 0x1234);
                X64Registers? found = NativeStack.ManagedCaller(modules, stopped, runtime, thread.OSThreadId, TestContext.Current.CancellationToken);
                NativeEntry frame = Assert.Single(Walk(thread, stopped));
                if (thread.GCMode == GCMode.Cooperative)
                {
                    Assert.NotNull(found);
                    Assert.Equal((caller.InstructionPointer, caller.StackPointer), (found.Rip, found.StackPointer));
                    Assert.Equal((stub, sp, UnwindNote.ManagedCodeNotListed), (frame.InstructionPointer, frame.StackPointer, frame.Note));
                }
                else
                {
                    Assert.Null(found);
                    Assert.Equal(UnwindNote.NotInModule, frame.Note);
                }
            }

            if (thread.GCMode == GCMode.Cooperative)
            {
                NativeEntry[] entries = Walk(thread, new ThreadStoppedAt(memory, thread.OSThreadId, stub, caller.StackPointer - 8, native));
                Assert.Equal(((UnwindNote?)null, native), (entries[0].Note, entries[1].InstructionPointer));
            }
        }

        NativeEntry[] Walk(ClrThread thread, IDataReader stopped) =>
            [.. NativeStack.Read(modules, stopped, runtime, thread.OSThreadId, [], cut: false, TestContext.Current.CancellationToken).OfType<NativeEntry>()];
    }

    // The runtime names a method by a header in front of its code. The heap dumps that .NET 10 writes on Windows lack it for
    // a method that the runtime's walk does not list, such as one that crashed in a helper of the runtime. Here a dump
    // lacks the JIT compiler's code but for the start of its memory, where .NET 11 records its size, and a thread stops in
    // the precode of a method, called from there.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Native_frames_end_at_compiled_code_that_the_runtime_cannot_name(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        IDataReader memory = dump.Runtime.DataTarget.DataReader;
        Assert.SkipUnless(NativeStack.Supports(memory), $"{id}: native frames are not unwound on {memory.TargetPlatform} {memory.Architecture}.");
        MemoryRange[] code = [.. dump.Runtime.EnumerateClrNativeHeaps().Where(h => h.Kind == NativeHeapKind.LoaderCodeHeap).Select(h => h.MemoryRange)];
        var (thread, caller) = dump.Runtime.Threads.Where(t => t.IsAlive)
            .SelectMany(t => ThreadWalk.Frames(t, includeContext: true), (t, f) => (t.OSThreadId, Frame: f))
            .FirstOrDefault(t => t.Frame is { Kind: ClrStackFrameKind.ManagedMethod, Method: not null } f && code.Any(c => c.Contains(f.InstructionPointer)));
        Assert.SkipWhen(caller is null, $"{id}: no thread runs a method compiled by the JIT compiler.");
        ulong precode = FixupPrecode(dump.Runtime);
        Assert.SkipWhen(precode == 0, $"{id}: the dump keeps the code of no fixup precode.");

        using OpenDump without = corpusCase.Open(new MemoryWithout(memory, [.. code.Select(static c => new MemoryRange(c.Start + 0x100, c.End))]));
        Assert.Null(without.Runtime.GetMethodByInstructionPointer(caller.InstructionPointer));
        var stopped = new ThreadStoppedAt(memory, thread, precode, caller.StackPointer - 8, caller.InstructionPointer);
        using var modules = new NativeModuleSet([.. dump.Runtime.DataTarget.EnumerateModules()], stopped, _ => null);

        NativeEntry frame = Assert.Single(NativeStack.Read(modules, stopped, without.Runtime, thread, [], cut: false, TestContext.Current.CancellationToken).Cast<NativeEntry>());

        Assert.Equal((precode, UnwindNote.ManagedCodeNotListed), (frame.InstructionPointer, frame.Note));
    }

    // Reading the clock, as Stopwatch and DateTime.UtcNow do, runs in the shared object the Linux kernel maps into every
    // process, which no file table lists. Here a thread of the dump calls it from the instruction it is stopped at.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_thread_stopped_in_the_kernels_shared_object_is_unwound_to_the_code_that_called_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        IDataReader memory = session.Target.DataReader;
        Assert.SkipUnless(memory.TargetPlatform == OSPlatform.Linux && NativeStack.Supports(memory), $"{id} is a dump of {memory.TargetPlatform} {memory.Architecture}.");

        NativeModule kernel = session.NativeModules.Find(Assert.NotNull(session.MemoryMap?.KernelImage))!;
        Assert.Equal("linux-vdso.so.1", kernel.FileName);
        ulong clock = Enumerable.Range(0, (int)(kernel.End - kernel.Base)).Select(i => kernel.Base + (ulong)i)
            .First(a => kernel.FindSymbol(a) is { Offset: 0, Name: "clock_gettime" });

        CalledByANativeThread(session, clock, kernel);
    }

    // Since Windows 11 24H2 and Windows Server 2025, a guarded indirect call goes through a function in a page that
    // Windows maps right after ntdll's image and lists in no module.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_thread_stopped_in_the_page_after_ntdll_is_unwound_to_the_code_that_called_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        IDataReader memory = session.Target.DataReader;
        Assert.SkipUnless(memory.TargetPlatform == OSPlatform.Windows && NativeStack.Supports(memory), $"{id} is a dump of {memory.TargetPlatform} {memory.Architecture}.");

        ulong image = session.Target.EnumerateModules().Single(m => Path.GetFileName(m.FileName).Equals("ntdll.dll", StringComparison.OrdinalIgnoreCase)).ImageBase;
        ulong page = session.NativeModules.Find(image)!.End;
        MapRegion? region = session.MemoryMap?.AnyRegionAt(page);
        Assert.SkipUnless(region?.AllocationBase == image, $"{id}: Windows mapped no page of ntdll's after its image: {region}.");

        CalledByANativeThread(session, page + 0x40, module: null);
    }

    // A thread without managed code whose innermost frame calls the instruction, which keeps nothing on the stack: its
    // frames are those it had, after the new one.
    private static void CalledByANativeThread(DumpSession session, ulong instruction, NativeModule? module)
    {
        IDataReader memory = session.Target.DataReader;
        uint thread = ((IThreadReader)memory).EnumerateOSThreadIds().First(t => session.Runtime!.Threads.All(m => m.OSThreadId != t));
        NativeEntry[] before = Walk(memory);
        Assert.True(before.Length > 1, $"OS thread {thread} has {before.Length} native frames.");

        NativeEntry[] after = Walk(new ThreadStoppedAt(memory, thread, instruction, before[0].StackPointer - 8, before[0].InstructionPointer));

        Assert.Equal((instruction, before[0].StackPointer - 8, module, (UnwindNote?)null), (after[0].InstructionPointer, after[0].StackPointer, after[0].Module, after[0].Note));
        Assert.Equal(before.Select(f => (f.InstructionPointer, f.StackPointer, f.Module)), after[1..].Select(f => (f.InstructionPointer, f.StackPointer, f.Module)));

        NativeEntry[] Walk(IDataReader reader) =>
            [.. NativeStack.Read(session.NativeModules, reader, session.Runtime, thread, [], cut: false, TestContext.Current.CancellationToken).Cast<NativeEntry>()];
    }

    // Where the runtime runs its write barrier, found in two ways that have to agree where a dump has what both need. The
    // heap dumps that .NET 10 writes on Windows hold little compiled code but that around the threads' stops, and a dump
    // of Linux does not list the barrier's memory.
    private static ulong WriteBarrier(ClrRuntime runtime, NativeModuleSet modules, CorpusCase corpusCase)
    {
        MemoryRange[] heaps = [.. runtime.EnumerateClrNativeHeaps().Select(h => h.MemoryRange)];
        if (runtime.DataTarget.DataReader.TargetPlatform != OSPlatform.Windows)
        {
            return MostCalled(runtime, modules, heaps);
        }

        ulong[] copy = RuntimeCode(runtime, modules, heaps, DumpMemoryMap.Read(corpusCase.DumpPath)!.Regions);
        if (corpusCase.RuntimeMajorVersion > 10)
        {
            Assert.Equal(MostCalled(runtime, modules, heaps) & ~0xFFFUL, copy[0] & ~0xFFFUL);
        }

        return copy[0];
    }

    // The addresses the runtime's data holds in one region of code that is in no module and no heap: the region with the
    // most of them. A dump of Windows records every region of the process's memory.
    private static ulong[] RuntimeCode(ClrRuntime runtime, NativeModuleSet modules, MemoryRange[] heaps, IEnumerable<MapRegion> regions)
    {
        MapRegion[] code = [.. regions.Where(r => r is { Backing: not RegionBacking.Image, Protection: { } p } && p.HasFlag(RegionProtection.Execute)
            && modules.Find(r.Range.Start) is null && !heaps.Any(h => h.Contains(r.Range.Start)))];
        HashSet<ulong> words = WordsOfRuntime(runtime);
        ulong[][] pointed = [.. code.Select(r => (ulong[])[.. words.Where(w => r.Range.Start <= w && w < r.Range.End).Order()]).OrderByDescending(p => p.Length)];
        Assert.True(pointed is [[_, ..], ..], $"The runtime's data points to none of {code.Length} regions of code in no module and no heap.");
        return pointed[0];
    }

    // The code in no module that compiled code calls the most by its address: every other call of the kind goes to a
    // precode, to a method's code, or to a module.
    private static ulong MostCalled(ClrRuntime runtime, NativeModuleSet modules, MemoryRange[] heaps)
    {
        IDataReader memory = runtime.DataTarget.DataReader;
        Dictionary<ulong, int> calls = [];
        byte[] page = new byte[0x1000];
        foreach (MemoryRange code in runtime.EnumerateClrNativeHeaps().Where(h => h.Kind == NativeHeapKind.LoaderCodeHeap).Select(h => h.MemoryRange).Distinct())
        {
            for (ulong start = code.Start; start < code.End; start += (ulong)page.Length)
            {
                int read = memory.Read(start, page);
                for (int at = 0; at + 5 <= read; at++)
                {
                    if (page[at] == 0xE8 && start + (ulong)at + 5 + (ulong)(long)BitConverter.ToInt32(page, at + 1) is var target
                        && modules.Find(target) is null && !heaps.Any(h => h.Contains(target)))
                    {
                        calls[target] = calls.GetValueOrDefault(target) + 1;
                    }
                }
            }
        }

        KeyValuePair<ulong, int> most = calls.OrderByDescending(c => c.Value).FirstOrDefault();
        Assert.True(most.Value >= 10, $"Compiled code calls no code outside every module more than {most.Value} times.");
        return most.Key;
    }

    // A fixup precode the runtime names a method for, from the heaps of them that the dump keeps. A fixup precode
    // starts with a jump through the slot one stub page further, the page the runtime keeps its data on.
    private static ulong FixupPrecode(ClrRuntime runtime)
    {
        IDataReader memory = runtime.DataTarget.DataReader;
        byte[] page = new byte[0x4000];
        foreach (MemoryRange heap in runtime.EnumerateClrNativeHeaps().Where(h => h.Kind == NativeHeapKind.FixupPrecodeHeap).Select(h => h.MemoryRange).Distinct())
        {
            for (ulong start = heap.Start; start < heap.End; start += (ulong)page.Length)
            {
                int read = memory.Read(start, page.AsSpan(0, (int)Math.Min((ulong)page.Length, heap.End - start)));
                for (int at = 0; at + 6 <= read; at++)
                {
                    if (page[at] == 0xFF && page[at + 1] == 0x25 && BitConverter.ToInt32(page, at + 2) is 0x4000 - 6 or 0x1000 - 6
                        && runtime.GetMethodByInstructionPointer(start + (ulong)at) is not null)
                    {
                        return start + (ulong)at;
                    }
                }
            }
        }

        return 0;
    }

    // The first native function in the runtime's library that the runtime names a method at. It keeps them in lists that its data
    // leads to: each entry holds the next one, the function and the method's descriptor.
    private static ulong FunctionOfMethod(ClrRuntime runtime)
    {
        IDataReader memory = runtime.DataTarget.DataReader;
        ulong[] entry = new ulong[3];
        HashSet<ulong> tables = [.. runtime.BaseClassLibrary.EnumerateTypeDefToMethodTableMap().Select(static t => t.MethodTable)];
        return WordsOfRuntime(runtime)
            .Select(w => memory.Read(w, MemoryMarshal.AsBytes(entry.AsSpan())) == entry.Length * sizeof(ulong) ? (Function: entry[1], Method: entry[2]) : default)
            .FirstOrDefault(e => ClrCode.InRuntime(runtime, e.Function)
                && MethodTableCheck.ChunkOf(memory, e.Method) is { } chunk && tables.Contains(memory.ReadPointer(chunk))
                && runtime.GetMethodByInstructionPointer(e.Function)?.MethodDesc == e.Method)
            .Function;
    }

    private static HashSet<ulong> WordsOfRuntime(ClrRuntime runtime)
    {
        ModuleInfo module = runtime.ClrInfo.ModuleInfo;
        HashSet<ulong> words = [];
        ulong[] page = new ulong[0x1000 / sizeof(ulong)];
        for (ulong start = module.ImageBase; start < module.ImageBase + (ulong)module.ImageSize; start += 0x1000)
        {
            int read = runtime.DataTarget.DataReader.Read(start, MemoryMarshal.AsBytes(page.AsSpan()));
            words.UnionWith(page.Take(read / sizeof(ulong)));
        }

        return words;
    }

    // The dump's memory and registers, with one thread stopped at another instruction and the return address to its caller on top of its stack.
    private sealed class ThreadStoppedAt(IDataReader memory, uint threadId, ulong instruction, ulong stackPointer, ulong returnAddress) : IDataReader
    {
        public string DisplayName => memory.DisplayName;

        public bool IsThreadSafe => memory.IsThreadSafe;

        public OSPlatform TargetPlatform => memory.TargetPlatform;

        public Architecture Architecture => memory.Architecture;

        public int ProcessId => memory.ProcessId;

        public int PointerSize => memory.PointerSize;

        public IEnumerable<ModuleInfo> EnumerateModules() => memory.EnumerateModules();

        public bool GetThreadContext(uint threadID, uint contextFlags, Span<byte> context)
        {
            if (!memory.GetThreadContext(threadID, contextFlags, context))
            {
                return false;
            }

            if (threadID == threadId)
            {
                ref AMD64Context registers = ref MemoryMarshal.AsRef<AMD64Context>(context);
                registers.Rip = instruction;
                registers.Rsp = stackPointer;
            }

            return true;
        }

        public void FlushCachedData() => memory.FlushCachedData();

        public int Read(ulong address, Span<byte> buffer)
        {
            int read = memory.Read(address, buffer);
            for (int i = 0; i < 8; i++)
            {
                ulong at = stackPointer + (ulong)i;
                if (at >= address && at < address + (ulong)read)
                {
                    buffer[(int)(at - address)] = (byte)(returnAddress >> (8 * i));
                }
            }

            return read;
        }

        public bool Read<T>(ulong address, out T value)
            where T : unmanaged
        {
            value = default;
            return Read(address, MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref value, 1))) == Unsafe.SizeOf<T>();
        }

        public T Read<T>(ulong address)
            where T : unmanaged => Read(address, out T value) ? value : default;

        public bool ReadPointer(ulong address, out ulong value) => Read(address, out value);

        public ulong ReadPointer(ulong address) => Read<ulong>(address);
    }

    // The dump without the memory in some ranges.
    private sealed class MemoryWithout(IDataReader memory, MemoryRange[] missing) : IDataReader
    {
        public string DisplayName => memory.DisplayName;

        public bool IsThreadSafe => memory.IsThreadSafe;

        public OSPlatform TargetPlatform => memory.TargetPlatform;

        public Architecture Architecture => memory.Architecture;

        public int ProcessId => memory.ProcessId;

        public int PointerSize => memory.PointerSize;

        public IEnumerable<ModuleInfo> EnumerateModules() => memory.EnumerateModules();

        public bool GetThreadContext(uint threadID, uint contextFlags, Span<byte> context) => memory.GetThreadContext(threadID, contextFlags, context);

        public void FlushCachedData() => memory.FlushCachedData();

        public int Read(ulong address, Span<byte> buffer) => missing.Any(m => m.Contains(address)) ? 0 : memory.Read(address, buffer);

        public bool Read<T>(ulong address, out T value)
            where T : unmanaged
        {
            value = default;
            return !missing.Any(m => m.Contains(address)) && memory.Read(address, out value);
        }

        public T Read<T>(ulong address)
            where T : unmanaged => Read(address, out T value) ? value : default;

        public bool ReadPointer(ulong address, out ulong value) => Read(address, out value);

        public ulong ReadPointer(ulong address) => Read<ulong>(address);
    }

    // The dump's memory with about one byte in 2^density changed, the same bytes on every read; the threads' registers intact.
    private sealed class DamagedMemory(IDataReader memory, ulong seed, int density) : IDataReader
    {
        public string DisplayName => memory.DisplayName;

        public bool IsThreadSafe => memory.IsThreadSafe;

        public OSPlatform TargetPlatform => memory.TargetPlatform;

        public Architecture Architecture => memory.Architecture;

        public int ProcessId => memory.ProcessId;

        public int PointerSize => memory.PointerSize;

        public IEnumerable<ModuleInfo> EnumerateModules() => memory.EnumerateModules();

        public bool GetThreadContext(uint threadID, uint contextFlags, Span<byte> context) => memory.GetThreadContext(threadID, contextFlags, context);

        public void FlushCachedData() => memory.FlushCachedData();

        public int Read(ulong address, Span<byte> buffer)
        {
            int read = memory.Read(address, buffer);
            for (int i = 0; i < read; i++)
            {
                ulong hash = ((address + (ulong)i) ^ (seed * 0x9E3779B97F4A7C15)) * 0xBF58476D1CE4E5B9;
                hash ^= hash >> 31;
                if ((hash & ((1UL << density) - 1)) == 0)
                {
                    buffer[i] ^= (byte)((hash >> 40) | 1);
                }
            }

            return read;
        }

        public bool Read<T>(ulong address, out T value)
            where T : unmanaged
        {
            value = default;
            return Read(address, MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref value, 1))) == Unsafe.SizeOf<T>();
        }

        public T Read<T>(ulong address)
            where T : unmanaged => Read(address, out T value) ? value : default;

        public bool ReadPointer(ulong address, out ulong value) => Read(address, out value);

        public ulong ReadPointer(ulong address) => Read<ulong>(address);
    }
}
