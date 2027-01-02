// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Native;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The heap graph scans a thread's stack only up to where the stack ends. On Linux the memory past a thread's stack
/// can be a malloc arena the kernel merged with it, and on macOS a region of the managed heap, and words there would
/// make dead objects look live.
/// </summary>
public sealed class StackScanTests
{
    // glibc's struct pthread sits between its control block and the end of the stack mapping; it is about 2.3 KB.
    private const ulong MaxThreadDescriptorBytes = 16 * 1024;

    private const ulong MaxStackBytes = 64 * 1024 * 1024;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    public static TheoryData<string> Deadlocks => [.. CorpusCase.IdsOf("deadlock")];

    public static TheoryData<string> SharedCases => [.. CorpusCase.IdsOf("live-calls")];

    /// <summary>Cases of a check that has several kinds of findings, some of which say nothing of the threads.</summary>
    public static TheoryData<string> FoundOnHeap =>
        [.. FoundOnHeapScenarios.SelectMany(CorpusCase.IdsOf)];

    private static readonly string[] FoundOnHeapScenarios = ["async-circles", "host-start-wait", "http-client-per-request", "http-clients-lost-keys", "dropped-workers"];

    /// <summary>
    /// Whether the dump saved the thread's registers outside its stack: on Linux the runtime handles the SIGSEGV of a
    /// stack overflow or of a fault in native code on the thread's alternate signal stack, a small mapping of its own,
    /// and writes the crash dump from there.
    /// </summary>
    private static bool OnItsSignalStack(CorpusCase corpusCase, ClrThread thread) =>
        corpusCase.Scenario is "stack-overflow" or "native-crash" or "native-crash-in-catch" or "damaged-reference" or "data-run-as-code" or "null-callback"
        && corpusCase.Labels["dump"]!["os"]!.GetValue<string>() == "linux"
        && thread.ManagedThreadId == corpusCase.Facts["thread"]!["managedThreadId"]!.GetValue<int>();

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_runtime_publishes_where_each_thread_stack_ends(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.RuntimeMajorVersion < 11)
        {
            Assert.Skip("The runtime publishes each thread's stack bounds from .NET 11 on.");
        }

        using OpenDump dump = corpusCase.Open();
        IDataReader reader = dump.Runtime.DataTarget.DataReader;
        var descriptor = RuntimeDataDescriptor.TryRead(reader, dump.Runtime.ClrInfo.ContractDescriptorAddress);
        Assert.NotNull(descriptor);
        Assert.True(descriptor.TryGetOffset("Thread", "CachedStackBase", out int baseOffset));
        Assert.True(descriptor.TryGetOffset("Thread", "CachedStackLimit", out int limitOffset));

        int threads = 0;
        foreach (ClrThread thread in dump.Runtime.Threads.Where(t => t.IsAlive && t.OSThreadId != 0 && !OnItsSignalStack(corpusCase, t)))
        {
            if (StackPointer(reader, thread.OSThreadId) is not { } stackPointer)
            {
                continue;
            }

            Assert.True(reader.ReadPointer(thread.Address + (ulong)baseOffset, out ulong stackBase));
            Assert.True(reader.ReadPointer(thread.Address + (ulong)limitOffset, out ulong stackLimit));
            Assert.InRange(stackPointer, stackLimit, stackBase - 1);
            if (OperatingSystem.IsWindows())
            {
                Assert.Equal(thread.StackBase, stackBase);
            }

            threads++;
        }

        Assert.True(threads > 0);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_stack_bounds_the_runtime_caches_are_found_where_it_does_not_publish_them(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.IsNetFramework)
        {
            Assert.Skip("Only .NET runtimes are searched for the stack bounds they cache; .NET Framework runs on Windows, whose dumps record them.");
        }

        using OpenDump dump = corpusCase.Open();
        IDataReader reader = dump.Runtime.DataTarget.DataReader;
        List<(ulong Thread, ulong StackPointer)> threads = [];
        foreach (ClrThread thread in dump.Runtime.Threads.Where(t => t.IsAlive && t.OSThreadId != 0 && !OnItsSignalStack(corpusCase, t)))
        {
            if (StackPointer(reader, thread.OSThreadId) is { } stackPointer)
            {
                threads.Add((thread.Address, stackPointer));
            }
        }

        Assert.NotEmpty(threads);
        int? found = HeapGraph.ScanCachedStackBounds(reader, threads);
        Assert.NotNull(found);

        // From .NET 11 on, the search must find the offsets the runtime publishes. .NET 10 publishes others, which only a full
        // dump holds.
        if (dump.RuntimeMajorVersion >= 11 && RuntimeDataDescriptor.TryRead(reader, dump.Runtime.ClrInfo.ContractDescriptorAddress) is { } descriptor)
        {
            Assert.True(descriptor.TryGetOffset("Thread", "CachedStackBase", out int baseOffset));
            Assert.True(descriptor.TryGetOffset("Thread", "CachedStackLimit", out int limitOffset));
            Assert.Equal(baseOffset, found);
            Assert.Equal(limitOffset, found + reader.PointerSize);
        }

        foreach ((ulong thread, ulong stackPointer) in threads)
        {
            Assert.True(reader.ReadPointer(thread + (ulong)found.Value, out ulong stackBase));
            Assert.True(reader.ReadPointer(thread + (ulong)(found.Value + reader.PointerSize), out ulong stackLimit));
            Assert.NotEqual(0UL, stackBase);
            Assert.InRange(stackPointer, stackLimit, stackBase - 1);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_thread_control_block_ends_each_stack_but_the_main_thread_one(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (!OperatingSystem.IsLinux() || RuntimeInformation.OSArchitecture != Architecture.X64)
        {
            Assert.Skip("Only x64 glibc is searched for the thread control block at the top of the stack.");
        }

        // The stack base the runtime caches, which .NET 11 publishes and the heap graph finds before it, must agree with
        // the control block.
        using OpenDump dump = corpusCase.Open();
        IDataReader reader = dump.Runtime.DataTarget.DataReader;
        Assert.Equal(corpusCase.RuntimeMajorVersion >= 11, PublishedStackBaseOffset(dump) is not null);
        int? baseOffset = CachedStackBaseOffset(corpusCase, dump);
        Assert.NotNull(baseOffset);

        int threads = 0;
        foreach (ClrThread thread in dump.Runtime.Threads)
        {
            if (!thread.IsAlive || thread.OSThreadId == 0 || OnItsSignalStack(corpusCase, thread) || StackPointer(reader, thread.OSThreadId) is not { } stackPointer)
            {
                continue;
            }

            ulong controlBlock = HeapGraph.FindThreadControlBlock(reader, stackPointer);
            if (thread.OSThreadId == (uint)dump.ProcessId)
            {
                // The main thread's control block is not on its stack, so the scan runs to the end of the stack mapping.
                Assert.Equal(0UL, controlBlock);
                continue;
            }

            Assert.InRange(controlBlock, stackPointer + 1, stackPointer + MaxStackBytes);
            Assert.True(reader.ReadPointer(thread.Address + (ulong)baseOffset.Value, out ulong stackBase));
            Assert.InRange(controlBlock, stackPointer + 1, stackBase - 1);
            Assert.True(stackBase - controlBlock <= MaxThreadDescriptorBytes, $"Thread {thread.ManagedThreadId}: control block {controlBlock:x}, stack base {stackBase:x}.");

            threads++;
        }

        Assert.True(threads > 0);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_stack_word_into_a_buffer_is_not_taken_for_the_object_its_contents_look_like(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "idle")
        {
            return;
        }

        var facts = corpusCase.Facts;
        using OpenDump dump = corpusCase.Open();
        ClrThread worker = dump.Thread(facts["worker"]!["managedThreadId"]!.GetValue<int>());
        ulong lookalike = facts["lookalikeAddress"]!.GetValue<ulong>();
        Assert.Contains(lookalike, StackWords(dump.Runtime.DataTarget.DataReader, worker.OSThreadId));

        var heap = new HeapGraph(dump.Runtime, TestContext.Current.CancellationToken);

        Assert.False(heap.IsLive(lookalike));
        Assert.DoesNotContain(heap.RootReferences, r => r.Object == lookalike);

        // An object only the stack references is still found.
        ulong item = Assert.Single(dump.Runtime.Heap.EnumerateObjects(carefully: true), o => o.Type?.DisplayName == facts["stackOnlyType"]!.GetValue<string>()).Address;
        Assert.True(heap.IsLive(item));
        Assert.Contains(heap.Roots, r => r.Object == item && r.Kind == RootKind.Stack && r.Name == $"stack of thread {worker.ManagedThreadId}");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_stack_word_is_taken_for_an_object_only_where_one_starts(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        var heap = new HeapGraph(dump.Runtime, TestContext.Current.CancellationToken);

        ClrHeap clrHeap = dump.Runtime.Heap;
        var words = heap.RootReferences.Where(static r => r.Kind == RootKind.Stack).Select(static r => r.Object).ToHashSet();
        Assert.NotEmpty(words);
        foreach (var bySegment in words.GroupBy(clrHeap.GetSegmentByAddress))
        {
            Assert.NotNull(bySegment.Key);
            // Carefully, since a thread can be stopped while it makes an object: a walk with no care ends there.
            HashSet<ulong> starts = [.. bySegment.Key.EnumerateObjects(carefully: true).Select(static o => o.Address)];
            Assert.All(bySegment, word => Assert.True(starts.Contains(word), $"No object starts at {word:x}."));
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_thread_that_runs_no_managed_code_is_not_a_root(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        IDataReader reader = dump.Runtime.DataTarget.DataReader;
        var heap = new HeapGraph(dump.Runtime, TestContext.Current.CancellationToken);

        // From .NET 11 the runtime publishes where each thread's chain of objects its native code protects starts.
        int? protectedObjectsOffset = HeapGraph.ProtectedObjectsOffset(dump.Runtime);
        Assert.Equal(corpusCase.RuntimeMajorVersion >= 11, protectedObjectsOffset is not null);

        HashSet<string> idle = [.. dump.Runtime.Threads
            .Where(t => t.IsAlive && t.OSThreadId != 0 && StackPointer(reader, t.OSThreadId) is not null && HeapGraph.HoldsNoReferences(t, ThreadWalk.Frames(t), protectedObjectsOffset))
            .Select(static t => HeapGraph.StackRootName(t.ManagedThreadId))];
        TestContext.Current.SendDiagnosticMessage($"{id}: {string.Join(", ", idle)}");

        Assert.DoesNotContain(heap.RootReferences, r => r.Kind == RootKind.Stack && idle.Contains(r.Name));
        Assert.DoesNotContain(heap.UnscannedThreads, t => idle.Contains(HeapGraph.StackRootName(t.ManagedThreadId)));
    }

    // A thread that throws runs managed code, even where its walk shows none, as on a stack that overflowed, which the
    // .NET 10 runtime on Windows walks no further than its handler: its stack holds references and is scanned.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_thread_with_an_exception_in_flight_is_a_root(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        int? protectedObjectsOffset = HeapGraph.ProtectedObjectsOffset(dump.Runtime);

        Assert.All(
            dump.Runtime.Threads.Where(t => t.IsAlive && t.CurrentException is not null),
            t => Assert.False(HeapGraph.HoldsNoReferences(t, ThreadWalk.Frames(t), protectedObjectsOffset), $"Thread {t.ManagedThreadId} throws."));
        if (corpusCase.Scenario == "stack-overflow")
        {
            // The overflowed stack holds the categories that the recursion walks.
            var heap = new HeapGraph(dump.Runtime, TestContext.Current.CancellationToken);
            string name = HeapGraph.StackRootName(corpusCase.Facts["thread"]!["managedThreadId"]!.GetValue<int>());
            Assert.Contains(heap.RootReferences, r => r.Kind == RootKind.Stack && r.Name == name);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void An_address_on_the_stack_of_a_thread_in_no_managed_code_does_not_make_its_object_shared(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["staleWord"] is not { } staleWord)
        {
            return;
        }

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using OpenDump dump = corpusCase.Open();
        IDataReader reader = dump.Runtime.DataTarget.DataReader;
        ClrThread thread = dump.Thread(staleWord["managedThreadId"]!.GetValue<int>());
        ulong address = staleWord["address"]!.GetValue<ulong>();

        // The case still shows what it is built for: the thread runs no managed code, and a word between its stack pointer
        // and the end of its stack holds the address of the object.
        Assert.True(HeapGraph.HoldsNoReferences(thread, ThreadWalk.Frames(thread), HeapGraph.ProtectedObjectsOffset(dump.Runtime)));
        ulong stackPointer = StackPointer(reader, thread.OSThreadId) ?? throw new InvalidOperationException($"No context for thread {thread.ManagedThreadId}.");
        int baseOffset = CachedStackBaseOffset(corpusCase, dump) ?? throw new InvalidOperationException("The stack bounds the runtime caches were not found.");
        Assert.True(reader.ReadPointer(thread.Address + (ulong)baseOffset, out ulong stackBase));
        Assert.Contains(address, Words(reader, stackPointer, stackBase));

        var heap = new HeapGraph(dump.Runtime, cancellationToken);
        Assert.DoesNotContain(heap.RootReferences, r => r.Kind == RootKind.Stack && r.Object == address);
        Assert.True(heap.HasSingleReferrer(address));

        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
        using RootIndex index = RootIndex.Build(session, cancellationToken);
        RootPath path = Assert.Single(index.Find(address, new RootPathOptions(), cancellationToken).Roots!.Items);
        Assert.Equal((RootKind.StaticField, corpusCase.Facts["retainedBy"]!.GetValue<string>()), (path.Root.Kind, path.Root.Name));
    }

    // A stale word can have the address of any object. The word planted here lies where a thread waits in native code: the
    // runtime reports no reference there.
    [Theory]
    [MemberData(nameof(SharedCases))]
    public void A_word_that_earlier_work_left_on_a_stack_hides_nothing_that_holds_its_object(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Only a Linux core and a Windows minidump can be written to.");
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var corpusCase = CorpusCase.Load(id);
        string field = corpusCase.Facts["heldIn"]!.GetValue<string>();
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            ulong calls;
            using (var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken))
            {
                (string type, string member) = OpenDump.SplitMember(field);
                calls = session.Runtime!.Heap.EnumerateObjects().Single(o => o.Type?.Name == type).ReadObjectField(member).Address;
                ClrThread waiting = session.Runtime.Threads.First(static t => t is { IsAlive: true, IsFinalizer: false, GCMode: GCMode.Preemptive } && ThreadWalk.Frames(t).Any(static f => f.Method is not null));
                ulong stackPointer = StackPointer(session.Runtime.DataTarget.DataReader, waiting.OSThreadId)!.Value;
                Assert.True(ThreadWalk.Frames(waiting).First(static f => f.Method is not null).StackPointer > stackPointer);
                File.Copy(corpusCase.DumpPath, copy);
                DumpMemory.Write(copy, stackPointer, calls);
            }

            using var changed = DumpSession.Open(copy, corpusCase.OpenOptions, cancellationToken);

            Assert.Contains(new HeapGraph(changed.Runtime!, cancellationToken).RootReferences, r => r.Kind == RootKind.Stack && r.Object == calls);
            var heap = new HeapGraph(changed.Runtime!, cancellationToken, session: changed);
            Assert.DoesNotContain(heap.RootReferences, r => r.Kind == RootKind.Stack && r.Object == calls);
            Assert.True(heap.HasSingleReferrer(calls));
        }
        finally
        {
            File.Delete(copy);
        }
    }

    // Such a word says that a thread worked with an object, so one that nothing else holds stays in the reports.
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_only_a_word_left_on_a_stack_refers_to_is_live(string id)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);

        var everyWord = new HeapGraph(session.Runtime!, cancellationToken);
        var heap = new HeapGraph(session.Runtime!, cancellationToken, session: session);

        Assert.Equal((everyWord.LiveObjects, everyWord.LiveBytes), (heap.LiveObjects, heap.LiveBytes));

        // Where the runtime reports nothing of Main's frame, only a session tells which of the words are its variables.
        Assert.Subset(Words(everyWord), Words(heap));

        static HashSet<(RootKind, string, ulong)> Words(HeapGraph heap) => [.. heap.RootReferences.Select(static r => (r.Kind, r.Name, r.Object))];
    }

    // The scan reads every word of a stack, so it finds at least what the runtime does.
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_the_runtime_reports_that_a_stack_holds_is_a_root(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        var heap = new HeapGraph(session.Runtime!, TestContext.Current.CancellationToken, session: session);
        ILookup<string, ulong> counted = heap.RootReferences.Where(static r => r.Kind == RootKind.Stack).ToLookup(static r => r.Name, static r => r.Object);
        // A thread can be caught while it makes an object whose type is written and nothing else, which no walk of the heap finds yet.
        HashSet<ulong> unmade = [.. session.Runtime!.Heap.EnumerateAllocationContexts().Select(static c => c.Start)];
        int references = 0;
        foreach (ClrThread thread in session.Runtime.Threads.Where(static t => t.IsAlive))
        {
            // The runtime of .NET Framework also reports values that are no object's address, such as 1.
            ClrStackRoot[] held = [.. thread.EnumerateStackRoots().Where(r => !r.IsInterior && r.Object.IsValid && !unmade.Contains(r.Object.Address))];
            HashSet<ulong> found = [.. counted[HeapGraph.StackRootName(thread.ManagedThreadId)]];
            Assert.All(held.Where(r => !found.Contains(r.Object.Address)), r => Assert.Fail(
                $"{r.Object} of {r.StackFrame} is not found, in slot {r.Address:x} ({r.RegisterName} {r.RegisterOffset}). In the dump: {DumpMemory.Copies(corpusCase.DumpPath, r.Address)}"));
            references += held.Length;
        }

        Assert.SkipWhen(references == 0, "The runtime reports no object on any stack.");
    }

    // A Windows dump lists the threads that its writer stopped, so one that started later, such as a worker that a starved
    // thread pool added, is in the dump's memory alone. Every thread is read here as though it had started then, and where
    // the runtime's library looks for its registers, a walk of another thread has left that one's.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_thread_that_a_Windows_dump_does_not_list_holds_what_the_runtime_reports_for_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        IDataReader reader = dump.Runtime.DataTarget.DataReader;
        ClrThread[] threads = [.. dump.Runtime.Threads.Where(t => t.IsAlive && t.OSThreadId != 0 && StackPointer(reader, t.OSThreadId) is not null)];
        using OpenDump unlisted = corpusCase.Open(new WalkContextReader(new StartedLater(reader, LeftBehind(threads)), new Dictionary<uint, X64Registers>()));

        var heap = new HeapGraph(unlisted.Runtime, TestContext.Current.CancellationToken);

        HashSet<ulong> unscanned = [.. heap.UnscannedThreads.Select(static t => t.Address)];
        ILookup<string, ulong> counted = StackReferences(heap);
        ILookup<string, ulong> listed = StackReferences(new HeapGraph(dump.Runtime, TestContext.Current.CancellationToken));
        int references = 0;
        foreach (ClrThread thread in threads)
        {
            // What a thread in cooperative mode or one that throws holds is not known without its registers.
            if (thread.GCMode != GCMode.Preemptive || thread.CurrentException is not null)
            {
                Assert.Contains(thread.Address, unscanned);
                continue;
            }

            // The runtime of .NET Framework also reports values that are no object's address, such as 1.
            ClrStackRoot[] roots = [.. thread.EnumerateStackRoots()];
            ClrStackRoot[] reported = [.. roots.Where(static r => !r.IsInterior)];
            HashSet<ulong> held = [.. reported.Where(static r => r.Object.IsValid).Select(static r => r.Object.Address)];
            string name = HeapGraph.StackRootName(thread.ManagedThreadId);
            Assert.Subset(counted[name].ToHashSet(), held);
            Assert.Equal(reported.Length == 0, unscanned.Contains(thread.Address));
            references += held.Count;

            // The words read besides are of the thread's own stack, where they are read when the dump lists it, unless its
            // stack pointer is then on another.
            if (!OnItsSignalStack(corpusCase, thread))
            {
                Assert.Subset(listed[name].ToHashSet(), counted[name].Except(roots.Select(static r => r.Object.Address)).ToHashSet());
            }
        }

        Assert.Equal(0, heap.ExitedThreads);
        Assert.SkipWhen(references == 0, "Every thread that holds an object throws or runs managed code.");

        static ILookup<string, ulong> StackReferences(HeapGraph heap) =>
            heap.RootReferences.Where(static r => r.Kind == RootKind.Stack).ToLookup(static r => r.Name, static r => r.Object);
    }

    // The same through a file: a copy of the dump that lists one of its threads under an ID that no managed thread has.
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void A_session_reads_what_a_thread_holds_that_its_dump_has_no_registers_for(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Only a Linux core and a Windows minidump can be written to.");
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var corpusCase = CorpusCase.Load(id);
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
            var walk = session.Runtime!.DataTarget.DataReader as WalkContextReader;
            Assert.Equal(LacksRegisters(session) || session.Runtime.Threads.Any(t => walk?.ManagedCaller(t.OSThreadId) is not null), walk is not null);
            ClrThread thread = session.Runtime.Threads.First(static t => t is { IsAlive: true, GCMode: GCMode.Preemptive, CurrentException: null } && t.EnumerateStackRoots().Any());
            File.Copy(corpusCase.DumpPath, copy);
            DumpMemory.HideThread(copy, thread.OSThreadId);

            using var hidden = DumpSession.Open(copy, corpusCase.OpenOptions, cancellationToken);

            Assert.True(LacksRegisters(hidden));
            Assert.IsType<WalkContextReader>(hidden.Runtime!.DataTarget.DataReader);
            Assert.Same(hidden.Runtime.DataTarget, hidden.Target);
            Assert.Equal(
                thread.EnumerateStackRoots().Select(static r => (r.Address, r.Object.Address)),
                hidden.Runtime.Threads.Single(t => t.Address == thread.Address).EnumerateStackRoots().Select(static r => (r.Address, r.Object.Address)));
        }
        finally
        {
            File.Delete(copy);
        }

        static bool LacksRegisters(DumpSession session) =>
            session.Runtime!.Threads.Any(t => t is { IsAlive: true, OSThreadId: not 0 } && StackPointer(session.Target.DataReader, t.OSThreadId) is null);
    }

    // Such a thread lived, and what it held is not known, as on macOS where the core has zeros for its registers. The rules say
    // so where it bears on what they found, and find it all the same. The finalizer thread waits for work, so it holds nothing.
    [Theory]
    [MemberData(nameof(FoundOnHeap))]
    public void What_is_found_on_the_heap_is_found_where_the_references_of_a_thread_are_not_known(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Only a Linux core and a Windows minidump can be written to.");
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var corpusCase = CorpusCase.Load(id);
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            string[] expected;
            uint thread;
            using (var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken))
            {
                expected = Outcomes(session);
                thread = session.Runtime!.Threads.Single(static t => t.IsFinalizer).OSThreadId;
            }

            File.Copy(corpusCase.DumpPath, copy);
            DumpMemory.HideThread(copy, thread);
            using var hidden = DumpSession.Open(copy, corpusCase.OpenOptions, cancellationToken);
            MachOThreadStates.HiddenThreads.Add(hidden.Runtime!.DataTarget, new HashSet<uint> { thread });
            Assert.Single(new HeapGraph(hidden.Runtime, cancellationToken, session: hidden).UnscannedThreads);
            Assert.Equal(expected, Outcomes(hidden));
        }
        finally
        {
            File.Delete(copy);
        }

        string[] Outcomes(DumpSession session)
        {
            using var state = new AnalysisState(session.Summary, session.Runtime!, cancellationToken) { Session = session };
            AnalysisReport report = AnalysisRunner.CreateDefault().Execute(session.Summary, state, new AnalysisOptions(), started: 0, openMs: 0, cancellationToken)
                .Select(static u => u.Value).OfType<AnalysisCompleted>().Single().Report;
            return [.. report.Rules.Where(static r => r.Cost == RuleCost.Heap).Select(static r => $"{r.RuleId} {r.Outcome} {r.FindingIds.Count} {r.ReasonCode}")];
        }
    }

    // A thread that crashed in native code on Linux wrote its dump from its signal stack, and one whose stack overflowed
    // from another that the runtime allocated. From where its own stack is in use, the frame says that the signal
    // interrupted, which unwinding finds through the C library's own tables, or after an overflow the innermost method.
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_the_own_stack_of_a_thread_on_its_signal_stack_holds_is_counted(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        IDataReader reader = dump.Runtime.DataTarget.DataReader;
        ClrThread? thread = dump.Runtime.Threads.SingleOrDefault(t => t.IsAlive && OnItsSignalStack(corpusCase, t));
        if (thread is null || !NativeStack.Supports(reader))
        {
            Assert.Skip($"No thread of {id} runs on its signal stack, or native frames are not unwound.");
        }

        ulong handler = StackPointer(reader, thread.OSThreadId) ?? throw new InvalidOperationException($"No context for thread {thread.ManagedThreadId}.");
        int baseOffset = CachedStackBaseOffset(corpusCase, dump) ?? throw new InvalidOperationException("The stack bounds the runtime caches were not found.");
        ulong stackBase = reader.ReadPointer(thread.Address + (ulong)baseOffset);
        Assert.True(handler < reader.ReadPointer(thread.Address + (ulong)(baseOffset + reader.PointerSize)) || handler >= stackBase, "The thread runs on its own stack.");
        using var modules = corpusCase.NativeModules(dump.Runtime, reader);
        NativeEntry? interrupted = NativeStack.Read(modules, reader, dump.Runtime, thread.OSThreadId, [], cut: false, TestContext.Current.CancellationToken)
            .OfType<NativeEntry>().LastOrDefault(static e => e.Source == NativeFrameSource.InterruptedContext);
        Assert.Equal(corpusCase.Scenario == "stack-overflow", interrupted is null);

        SignalStack? found = SignalStack.Find(reader, reader.Architecture, handler, stackBase, MaxStackBytes);
        var heap = new HeapGraph(dump.Runtime, TestContext.Current.CancellationToken);

        Assert.Equal(interrupted?.StackPointer, found?.InterruptedAt);
        Assert.DoesNotContain(heap.UnscannedThreads, t => t.Address == thread.Address);
        ulong innermost = interrupted?.StackPointer ?? ThreadWalk.Frames(thread, maxFrames: 100).First(static f => f.Kind == ClrStackFrameKind.ManagedMethod).StackPointer;
        HashSet<ulong> counted = [.. heap.RootReferences.Where(r => r.Kind == RootKind.Stack && r.Name == HeapGraph.StackRootName(thread.ManagedThreadId)).Select(static r => r.Object)];
        HashSet<ulong> held = [.. Words(reader, innermost, stackBase).Intersect(dump.Runtime.Heap.EnumerateObjects(carefully: true).Where(static o => o.IsValid && !o.IsFree).Select(static o => o.Address))
            .Where(o => !dump.Runtime.Heap.IsObjectCorrupted(o, out _))];
        Assert.NotEmpty(held);
        Assert.Subset(counted, held);
    }

    // The offset of the stack base the runtime caches in its native thread object: where .NET 11 publishes it, or where
    // the heap graph finds it.
    private static int? CachedStackBaseOffset(CorpusCase corpusCase, OpenDump dump)
    {
        IDataReader reader = dump.Runtime.DataTarget.DataReader;
        return PublishedStackBaseOffset(dump) ?? HeapGraph.ScanCachedStackBounds(reader, [.. dump.Runtime.Threads
            .Where(t => t.IsAlive && t.OSThreadId != 0 && !OnItsSignalStack(corpusCase, t))
            .Select(t => (t.Address, StackPointer: StackPointer(reader, t.OSThreadId)))
            .Where(static t => t.StackPointer is not null)
            .Select(static t => (t.Address, t.StackPointer!.Value))]);
    }

    private static int? PublishedStackBaseOffset(OpenDump dump) =>
        RuntimeDataDescriptor.TryRead(dump.Runtime.DataTarget.DataReader, dump.Runtime.ClrInfo.ContractDescriptorAddress) is { } descriptor &&
        descriptor.TryGetOffset("Thread", "CachedStackBase", out int offset) ? offset : null;

    // The words of the stack from its stack pointer up to where it ends.
    private static List<ulong> Words(IDataReader reader, ulong stackPointer, ulong stackEnd)
    {
        List<ulong> words = [];
        for (ulong address = stackPointer; address < stackEnd; address += (ulong)reader.PointerSize)
        {
            if (reader.ReadPointer(address, out ulong word))
            {
                words.Add(word);
            }
        }

        return words;
    }

    // The thread's registers and the words of its stack up to 256 KiB above its stack pointer.
    private static ulong[] StackWords(IDataReader reader, uint osThreadId)
    {
        const int Bytes = 256 * 1024;
        byte[] context = new byte[ThreadRegisters.ContextSize];
        var (stackPointer, registers) = ThreadRegisters.Read(reader, osThreadId, context) ?? throw new InvalidOperationException($"No context for OS thread {osThreadId}.");
        byte[] stack = new byte[Bytes];
        int read = 0;
        while (read < Bytes && reader.Read(stackPointer + (ulong)read, stack.AsSpan(read)) is > 0 and var count)
        {
            read += count;
        }

        Span<byte> words = stack.AsSpan(0, read / reader.PointerSize * reader.PointerSize);
        return reader.PointerSize == sizeof(ulong)
            ? [.. registers, .. MemoryMarshal.Cast<byte, ulong>(words)]
            : [.. registers, .. MemoryMarshal.Cast<byte, uint>(words).ToArray().Select(static w => (ulong)w)];
    }

    private static ulong? StackPointer(IDataReader reader, uint osThreadId) =>
        ThreadRegisters.Pointers(reader, osThreadId, new byte[ThreadRegisters.ContextSize])?.StackPointer;

    // By thread, the registers that the walk of another one ends with: those of its outermost method.
    private static Dictionary<uint, byte[]> LeftBehind(ClrThread[] threads)
    {
        (uint Thread, byte[] Registers)[] ends = [.. threads
            .Where(static t => t.CurrentException is null)
            .Select(static t => (t.OSThreadId, Frame: ThreadWalk.Frames(t, includeContext: true).LastOrDefault(static f => f.Kind == ClrStackFrameKind.ManagedMethod)))
            .Where(static t => t.Frame is not null)
            .Select(static t => (t.OSThreadId, t.Frame!.Context.ToArray()))];
        return threads.ToDictionary(static t => t.OSThreadId, t => ends.FirstOrDefault(e => e.Thread != t.OSThreadId).Registers ?? []);
    }

    /// <summary>
    /// A dump as a Windows dump is whose writer listed the process's threads before those of <paramref name="threads"/>
    /// started, and which answers for one as ClrMD's readers do: that it has no registers, with what was in the buffer.
    /// </summary>
    private sealed class StartedLater(IDataReader dump, Dictionary<uint, byte[]> threads) : IDataReader, IThreadReader
    {
        public string DisplayName => dump.DisplayName;

        public bool IsThreadSafe => dump.IsThreadSafe;

        public OSPlatform TargetPlatform => OSPlatform.Windows;

        public Architecture Architecture => dump.Architecture;

        public int ProcessId => dump.ProcessId;

        public int PointerSize => dump.PointerSize;

        public IEnumerable<ModuleInfo> EnumerateModules() => dump.EnumerateModules();

        public IEnumerable<uint> EnumerateOSThreadIds() => ((IThreadReader)dump).EnumerateOSThreadIds().Where(t => !threads.ContainsKey(t));

        public ulong GetThreadTeb(uint osThreadId) => threads.ContainsKey(osThreadId) ? 0 : ((IThreadReader)dump).GetThreadTeb(osThreadId);

        public bool GetThreadContext(uint threadID, uint contextFlags, Span<byte> context)
        {
            if (!threads.TryGetValue(threadID, out byte[]? inBuffer))
            {
                return dump.GetThreadContext(threadID, contextFlags, context);
            }

            inBuffer.AsSpan(0, Math.Min(inBuffer.Length, context.Length)).CopyTo(context);
            return false;
        }

        public void FlushCachedData() => dump.FlushCachedData();

        public int Read(ulong address, Span<byte> buffer) => dump.Read(address, buffer);

        public bool Read<T>(ulong address, out T value)
            where T : unmanaged => dump.Read(address, out value);

        public T Read<T>(ulong address)
            where T : unmanaged => dump.Read<T>(address);

        public bool ReadPointer(ulong address, out ulong value) => dump.ReadPointer(address, out value);

        public ulong ReadPointer(ulong address) => dump.ReadPointer(address);
    }
}
