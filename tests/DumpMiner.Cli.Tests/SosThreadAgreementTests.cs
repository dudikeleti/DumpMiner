// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Cli;

/// <summary>
/// The thread table of <c>threads</c> is what SOS's <c>clrthreads</c>, <c>threads</c> and <c>threadstate</c> print, and
/// the stack slots of an object's stack roots are those SOS's <c>gcroot</c> lists, for each corpus dump of .NET.
/// </summary>
public sealed partial class SosAgreementTests
{
    // gcroot for this many objects that the frames of a dump hold, at most.
    private const int MaxStackHeldObjects = 8;

    // The names threadstate prints for the bits of a thread's state word.
    private static readonly Dictionary<ThreadStateBit, string> SosStateNames = new()
    {
        [ThreadStateBit.AbortRequested] = "Thread Abort Requested",
        [ThreadStateBit.GcSuspendPending] = "GC Suspend Pending",
        [ThreadStateBit.UserSuspendPending] = "User Suspend Pending",
        [ThreadStateBit.DebugSuspendPending] = "Debug Suspend Pending",
        [ThreadStateBit.GcOnTransitions] = "GC On Transitions",
        [ThreadStateBit.LegalToJoin] = "Legal to Join",
        [ThreadStateBit.YieldRequested] = "Yield Requested",
        [ThreadStateBit.Hijacked] = "Hijacked by the GC",
        [ThreadStateBit.BlockingGcForStackOverflow] = "Blocking GC for Stack Overflow",
        [ThreadStateBit.Background] = "Background",
        [ThreadStateBit.Unstarted] = "Unstarted",
        [ThreadStateBit.Dead] = "Dead",
        [ThreadStateBit.ClrOwns] = "CLR Owns",
        [ThreadStateBit.CoInitialized] = "CoInitialized",
        [ThreadStateBit.InSta] = "In Single Threaded Apartment",
        [ThreadStateBit.InMta] = "In Multi Threaded Apartment",
        [ThreadStateBit.ReportedDead] = "Reported Dead",
        [ThreadStateBit.FullyInitialized] = "Fully initialized",
        [ThreadStateBit.TaskReset] = "Task Reset",
        [ThreadStateBit.SyncSuspended] = "Sync Suspended",
        [ThreadStateBit.DebugWillSync] = "Debug Will Sync",
        [ThreadStateBit.StackCrawlNeeded] = "Stack Crawl Needed",
        [ThreadStateBit.SuspendUnstarted] = "Suspend Unstarted",
        [ThreadStateBit.Aborted] = "Aborted",
        [ThreadStateBit.ThreadPoolWorker] = "Thread Pool Worker Thread",
        [ThreadStateBit.Interruptible] = "Interruptible",
        [ThreadStateBit.Interrupted] = "Interrupted",
        [ThreadStateBit.CompletionPort] = "Completion Port Thread",
        [ThreadStateBit.AbortInitiated] = "Abort Initiated",
        [ThreadStateBit.Finalized] = "Finalized",
        [ThreadStateBit.FailedToStart] = "Failed to Start",
        [ThreadStateBit.Detached] = "Detached",
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_thread_table_is_what_clrthreads_prints(string id)
    {
        (string sos, string dump, RuntimeSummary summary, string runtimeDirectory) = SosCase(id);
        ThreadReport report = Read(AnalysisJsonContext.Default.ThreadReport, "threads", dump, "--offline");
        ThreadDetails[] runtime = [.. report.ThreadList.Where(t => t.ManagedThreadId is not null)];
        string[] states = [.. runtime.Select(t => t.State!).Distinct(StringComparer.Ordinal)];
        string[] outputs = Sos(sos, dump, runtimeDirectory, ["clrthreads", "threads", .. states.Select(s => $"threadstate {s}")]);

        // The counts above the table.
        Assert.Equal(runtime.Length, SosCount(outputs[0], "ThreadCount"));
        Assert.Equal(runtime.Count(t => t.IsBackground == true), SosCount(outputs[0], "BackgroundThread"));
        int unstarted = runtime.Count(t => !t.IsAlive && t.StateFlags!.Contains(ThreadStateBit.Unstarted));
        Assert.Equal(unstarted, SosCount(outputs[0], "UnstartedThread"));
        Assert.Equal(runtime.Count(t => !t.IsAlive) - unstarted, SosCount(outputs[0], "DeadThread"));
        // ThreadCount has the threads that ended and those not started yet, which the dump's summary leaves out.
        Assert.Equal(SosCount(outputs[0], "ThreadCount") - SosCount(outputs[0], "DeadThread") - SosCount(outputs[0], "UnstartedThread"), summary.Threads);

        // One row per thread of the runtime, in its order.
        Match[] rows = [.. ClrThreadsRow().Matches(outputs[0]).Cast<Match>()];
        Assert.Equal(rows.Select(r => int.Parse(r.Groups["id"].Value, CultureInfo.InvariantCulture)), runtime.Select(t => t.ManagedThreadId!.Value));
        foreach ((Match row, ThreadDetails thread) in rows.Zip(runtime))
        {
            string rest = row.Groups["rest"].Value;
            string at = $"{id}, thread {thread.ManagedThreadId}";
            Assert.True(row.Groups["dbg"].Value == (thread.DebuggerIndex?.ToString(CultureInfo.InvariantCulture) ?? "XXXX"), $"{at}: DBG {row.Groups["dbg"].Value}, debuggerIndex {thread.DebuggerIndex}");
            Assert.Equal(Parse(row.Groups["osid"].Value), thread.OSThreadId);
            Assert.Equal(Parse(row.Groups["obj"].Value), Address(thread.Address!));
            Assert.Equal(Parse(row.Groups["state"].Value), Address(thread.State!));
            Assert.Equal(row.Groups["mode"].Value, thread.GcMode == ThreadGcMode.Cooperative ? "Cooperative" : "Preemptive");
            Assert.Equal(
                (Parse(row.Groups["start"].Value), Parse(row.Groups["end"].Value)),
                thread.AllocationContext is { } context ? (Address(context.Start), Address(context.End)) : (0UL, 0UL));
            Assert.Equal(Parse(row.Groups["domain"].Value), thread.Domain is { } domain ? Address(domain) : 0);
            Assert.Equal(int.Parse(row.Groups["lock"].Value, CultureInfo.InvariantCulture), thread.LockCount);
            // The clrthreads of the SOS that dotnet-dump runs reads the apartment only for a thread whose debugger index
            // is not 0 (strike.cpp takes an index of 0 for no index), so it prints Ukn for the thread at index 0.
            string apartment = thread.Apartment switch { ThreadApartment.Sta => "STA", ThreadApartment.Mta => "MTA", ThreadApartment.Neutral => "NTA", _ => "Ukn" };
            Assert.True(
                row.Groups["apt"].Value == apartment || (thread.DebuggerIndex == 0 && row.Groups["apt"].Value == "Ukn"),
                $"{at}: SOS printed the apartment {row.Groups["apt"].Value}, DumpMiner read {apartment}.");

            // The exception column: the exception, then a tag for the finalizer, the pool's threads and the GC's.
            Match exception = SosException().Match(SosTag().Replace(rest, string.Empty).Trim());
            Assert.True(
                exception.Success ? thread.CurrentException is { } current && current.Type == exception.Groups["type"].Value && Address(current.Address) == Parse(exception.Groups["address"].Value) : thread.CurrentException is null,
                $"{at}: SOS printed '{rest}', DumpMiner read {thread.CurrentException}.");
            Assert.Equal(rest.Contains("(Finalizer)", StringComparison.Ordinal), thread.Roles.Contains(ThreadRole.Finalizer));
            Assert.Equal(rest.Contains("(Threadpool Worker)", StringComparison.Ordinal), thread.StateFlags!.Contains(ThreadStateBit.ThreadPoolWorker));
            Assert.Equal(rest.Contains("(Threadpool Completion Port)", StringComparison.Ordinal), thread.StateFlags!.Contains(ThreadStateBit.CompletionPort));
            Assert.Equal(rest.Contains("(GC)", StringComparison.Ordinal), thread.Roles.Contains(ThreadRole.Gc));
        }

        // The dump's OS threads, numbered as threads numbers them: each one the runtime does not know has a row too.
        Dictionary<uint, int> osThreads = OSThreadRow().Matches(outputs[1]).ToDictionary(m => (uint)Parse(m.Groups["os"].Value), m => int.Parse(m.Groups["index"].Value, CultureInfo.InvariantCulture));
        Assert.Equal(
            osThreads.OrderBy(t => t.Value).Select(t => (t.Key, (int?)t.Value)),
            report.ThreadList.Where(t => t.DebuggerIndex is not null).OrderBy(t => t.DebuggerIndex).Select(t => (t.OSThreadId, t.DebuggerIndex)));
        Assert.All(report.ThreadList.Where(t => t.ManagedThreadId is null), t => Assert.DoesNotContain(t.OSThreadId, runtime.Select(r => r.OSThreadId)));

        // The bits of each state word, by the names threadstate prints.
        foreach ((string state, string output) in states.Zip(outputs[2..]))
        {
            string[] names = [.. output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)];
            ThreadStateBit[] bits = [.. runtime.First(t => t.State == state).StateFlags!];
            Assert.Equal(names, bits.Select(b => SosStateNames[b]));
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Stack_roots_are_the_slots_gcroot_lists(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);
        using var session = DumpSession.Open(dump, new DumpOpenOptions { Symbols = new() { Offline = true } }, TestContext.Current.CancellationToken);
        StackReport[] stacks = Stacks(session);
        // gcroot crashes on a dump whose runtime cannot report a thread's references, as the stack report says.
        Assert.SkipWhen(stacks.Any(s => s.RootsNote == StackRootsNote.ExceptionDispatch), $"gcroot crashes SOS on {id}: a thread throws an exception on .NET 10.");
        // A stack that overflowed holds some 260,000 references in 350,000 frames, and gcroot lists each one that leads
        // to the object: the test ran for 21 minutes on such a dump. The root paths list only the slots of the frames the
        // stack report reads.
        Assert.SkipWhen(stacks.Any(s => s.Frames!.TotalIsLowerBound), $"gcroot takes too long on {id}: a thread's stack overflowed.");
        // It also crashes on a dump of .NET 10 where a thread runs a dynamic method, such as a compiled regular expression's
        // code, which no module defines: after the handles, as it walks the stacks.
        Assert.SkipWhen(
            id.EndsWith(".net10.0", StringComparison.Ordinal) && stacks.Any(s => s.Frames!.Items.Any(static f => f is { Kind: FrameKind.Managed, Module: null })),
            $"gcroot crashes SOS on {id}: a thread runs a dynamic method on .NET 10.");
        // A thread can be caught while it makes an object whose type is written and nothing else: it holds the address then, and
        // no walk of the heap finds an object there yet. 3 of 450 Windows dumps of a thread that makes strings all the time had one.
        HashSet<ulong> unmade = [.. session.Runtime!.Heap.EnumerateAllocationContexts().Select(static c => c.Start)];
        string[] objects = [.. stacks
            .SelectMany(s => s.Frames!.Items.SelectMany(f => f.Roots ?? []).Select(r => r.Target?.Address).OfType<string>().Where(o => !unmade.Contains(Address(o))).Distinct(StringComparer.Ordinal).Take(2))
            .Distinct(StringComparer.Ordinal)
            .Take(MaxStackHeldObjects)];
        Assert.SkipWhen(objects.Length == 0, $"No frame of {id} holds an object.");
        string[] outputs = Sos(sos, dump, runtimeDirectory, [.. objects.Select(o => $"gcroot {o}")]);

        using RootIndex index = RootIndex.Build(session, TestContext.Current.CancellationToken);
        ClrHeap heap = session.Runtime.Heap;
        IDataReader memory = session.Runtime.DataTarget.DataReader;
        ulong[] staticSlots = StaticFieldSlots(session.Runtime);
        HashSet<(uint, ulong, string)> interior = [.. stacks.SelectMany(s => s.Frames!.Items.SelectMany(f => (f.Roots ?? [])
            .Where(r => r.Interior)
            .Select(r => (s.Thread!.OSThreadId, Address(f.StackPointer), SosLocation(r)))))];
        // A Windows dump can lack the registers of a thread that started while it was written, such as the last worker
        // a starved pool added. The runtime's library walks none of its frames, so its stack report and its root paths
        // say the dump has no registers for it, while gcroot lists the references the runtime reports for its stack.
        HashSet<uint> unwalked = [.. stacks.Where(s => s.RootsNote == StackRootsNote.NoThreadContext).Select(s => s.Thread!.OSThreadId)];
        // gcroot reports nothing for the frames that SOS does not find.
        HashSet<(uint, ulong)> unmarked = [.. stacks.SelectMany(s => CalledWithoutAMark(s.Frames!).Select(f => (s.Thread!.OSThreadId, Address(f.StackPointer))))];
        foreach ((string address, string output) in objects.Zip(outputs))
        {
            RootPathReport roots = index.Find(Address(address), new RootPathOptions { MaxPaths = 0 }, TestContext.Current.CancellationToken);
            Dictionary<(uint Thread, ulong StackPointer, string Where), int> mine = roots.Roots!.Items
                .Where(p => p.StackSlots is not null)
                .SelectMany(p => p.StackSlots!.Select(s => (Key: (p.Thread!.OSThreadId, Address(s.StackPointer), SosLocation(s.Root)), s.Length)))
                .Where(s => !interior.Contains(s.Key) && !unmarked.Contains((s.Key.OSThreadId, s.Key.Item2)))
                .GroupBy(s => s.Key, s => s.Length)
                .ToDictionary(g => g.Key, g => g.Min());

            // Three kinds of slot gcroot lists are not stack roots to DumpMiner. A slot whose chain runs through the
            // runtime's array of static fields: DumpMiner counts the static field as the root of what it holds. A ref
            // to a location on the stack, such as the this of a struct's method: the frame that owns the location
            // reports it. And a ref into an object, such as to a static field's place in that array: the heap walk
            // takes a word of a stack for a reference only where an object starts, so such a slot is compared on
            // neither side.
            Assert.All(roots.Roots.Items.Where(p => p.Thread is { } thread && unwalked.Contains(thread.OSThreadId)), p => Assert.Equal(StackRootsNote.NoThreadContext, p.StackSlotsNote));
            var listed = GcRootStackSlots(output)
                .Where(s => !unwalked.Contains(s.Thread))
                .Where(s => !s.Chain[..^1].Any(o => IsStaticStorage(heap, staticSlots, o)))
                .Where(s => s.Slot is not { } slot || !memory.ReadPointer(slot, out ulong value) || heap.GetSegmentByAddress(value) is not null)
                .Where(s => !interior.Contains((s.Thread, s.StackPointer, s.Where)) && !unmarked.Contains((s.Thread, s.StackPointer)))
                .ToArray();
            string message = $"{id}, gcroot {address}: SOS listed\n{string.Join('\n', listed.Select(s => (s.Thread, s.StackPointer, s.Where, s.Chain.Count)).Order())}\nDumpMiner listed\n{string.Join('\n', mine.Select(m => (m.Key.Thread, m.Key.StackPointer, m.Key.Where, m.Value)).Order())}\n{output}";

            // gcroot does not walk again the objects an earlier root's walk went through, so it can leave out a slot
            // whose chain joins one it already listed, and it shows the first chain it finds, which can be longer than
            // the shortest. Every slot it lists is listed here, with a chain no longer than gcroot's; every slot that
            // holds the object itself is listed by both.
            Assert.True(listed.All(s => mine.TryGetValue((s.Thread, s.StackPointer, s.Where), out int length) && length <= s.Chain.Count), message);
            Assert.True(
                listed.Where(s => s.Chain.Count == 1).Select(s => (s.Thread, s.StackPointer, s.Where)).Order().SequenceEqual(mine.Where(m => m.Value == 1).Select(m => m.Key).Order()),
                message);
        }
    }

    // The addresses of the static fields that hold objects, in order; the runtime keeps them in arrays on the heap.
    private static ulong[] StaticFieldSlots(ClrRuntime runtime) =>
        [.. runtime.AppDomains.SelectMany(domain => domain.Modules.SelectMany(module => module.EnumerateTypeDefToMethodTableMap()
                .Select(t => runtime.GetTypeByMethodTable(t.MethodTable))
                .OfType<ClrType>()
                .SelectMany(type => type.StaticFields.Where(f => f.IsObjectReference).Select(f => f.GetAddress(domain)))))
            .Where(a => a != 0)
            .Distinct()
            .Order()];

    private static bool IsStaticStorage(ClrHeap heap, ulong[] staticSlots, ulong address)
    {
        ClrObject obj = heap.GetObject(address);
        if (!obj.IsValid)
        {
            return false;
        }

        int index = Array.BinarySearch(staticSlots, address);
        index = index < 0 ? ~index : index;
        return index < staticSlots.Length && staticSlots[index] < address + obj.Size;
    }

    // gcroot: "Thread 6d5:", then each frame "    7f1eee119a50 7f2ba92b8b52 Method(...)", with no name where the
    // library SOS runs on did not walk the frame (it takes the frame from the reference), each slot under it
    // "        rbp-30: 00007f1eee119ab0" or a register alone, "        rbx:", and the chain "          -> 7f1f0dc12310     Type".
    private static List<(uint Thread, ulong StackPointer, string Where, ulong? Slot, List<ulong> Chain)> GcRootStackSlots(string output)
    {
        List<(uint, ulong, string, ulong?, List<ulong>)> slots = [];
        uint? thread = null;
        ulong stackPointer = 0;
        foreach (string line in output.Split('\n'))
        {
            if (GcRootThread().Match(line) is { Success: true } threadLine)
            {
                thread = (uint)Parse(threadLine.Groups["os"].Value);
            }
            else if (thread is not null && GcRootFrame().Match(line) is { Success: true } frame)
            {
                stackPointer = Parse(frame.Groups["sp"].Value);
            }
            else if (thread is not null && GcRootSlot().Match(line) is { Success: true } slot)
            {
                ulong? address = slot.Groups["slot"].Success ? Parse(slot.Groups["slot"].Value) : null;
                string where = slot.Groups["where"].Success ? slot.Groups["where"].Value : address!.Value.ToString("x", CultureInfo.InvariantCulture);
                slots.Add((thread.Value, stackPointer, where, address, []));
            }
            else if (thread is not null && GcRootChain().Match(line) is { Success: true } link && slots.Count > 0)
            {
                slots[^1].Item5.Add(Parse(link.Groups["object"].Value));
            }
            else if (line.Length > 0 && !char.IsWhiteSpace(line[0]))
            {
                // Another kind of root, such as "HandleTable:", ends the thread's.
                thread = null;
            }
        }

        return slots;
    }

    // gcroot names a slot by its register and offset without 0x, "rbp-30", a register alone, or the slot's address.
    private static string SosLocation(StackRoot root) =>
        root.Register?.Replace("0x", string.Empty, StringComparison.Ordinal) ?? Address(root.Slot!).ToString("x", CultureInfo.InvariantCulture);

    private static int SosCount(string output, string label) =>
        int.Parse(Regex.Match(output, $@"^{label}:\s+(\d+)", RegexOptions.Multiline).Groups[1].Value, CultureInfo.InvariantCulture);

    // clrthreads: DBG (XXXX for a thread the dump has no OS thread for), ID, OSID, ThreadOBJ, State, GC Mode, GC Alloc
    // Context, Domain, Lock Count, Apt, then the exception and the tags.
    [GeneratedRegex(@"^\s*(?<dbg>\d+|XXXX)\s+(?<id>\d+)\s+(?<osid>[0-9a-fA-F]+)\s+(?<obj>[0-9A-Fa-f]{16})\s+(?<state>[0-9a-fA-F]+)\s+(?<mode>Preemptive|Cooperative)\s+(?<start>[0-9A-Fa-f]{16}):(?<end>[0-9A-Fa-f]{16})\s+(?<domain>[0-9A-Fa-f]{16})\s+(?<lock>-?\d+)\s+(?<apt>\w+) ?(?<rest>.*)$", RegexOptions.Multiline)]
    private static partial Regex ClrThreadsRow();

    // clrthreads' exception column: "System.NullReferenceException 00007fce61c0d440", with the tags before or after it.
    [GeneratedRegex(@"^(?<type>\S+) (?<address>[0-9a-fA-F]{16})")]
    private static partial Regex SosException();

    [GeneratedRegex(@"\([^)]*\)")]
    private static partial Regex SosTag();

    // threads: "*0 0x06CE (1742)", the current thread starred.
    [GeneratedRegex(@"^\s*\*?(?<index>\d+) 0x(?<os>[0-9A-Fa-f]+) \(\d+\)", RegexOptions.Multiline)]
    private static partial Regex OSThreadRow();

    [GeneratedRegex(@"^Thread (?<os>[0-9a-fA-F]+):$")]
    private static partial Regex GcRootThread();

    [GeneratedRegex(@"^ {4}(?<sp>[0-9a-fA-F]+) (?<ip>[0-9a-fA-F]+)(\s|$)")]
    private static partial Regex GcRootFrame();

    // A slot under a frame: "rbp-30: 000000de045ff780", a register alone, "rbx:", or, for a slot that no register
    // names, such as one an explicit frame like [ExternalMethodFrame] reports, its address alone one space further in.
    [GeneratedRegex(@"^ {8}(?:(?<where>[^\s:]+):(?: (?<slot>[0-9a-fA-F]+))?| (?<slot>[0-9a-fA-F]{16}))$")]
    private static partial Regex GcRootSlot();

    [GeneratedRegex(@"^\s+-> (?<object>[0-9a-fA-F]+)\s")]
    private static partial Regex GcRootChain();
}
