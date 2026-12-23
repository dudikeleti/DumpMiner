// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Cli;

/// <summary>
/// The thread pool, timers and async chains that <c>threadpool</c>, <c>timers</c> and <c>async</c> list are those SOS's
/// <c>threadpool -wi</c>, <c>timerinfo</c> and <c>dumpasync --tasks</c> print for each corpus dump of .NET.
/// </summary>
public sealed partial class SosAgreementTests
{
    [Theory]
    [MemberData(nameof(Cases))]
    public void Thread_pool_timers_and_async_chains_are_those_sos_prints(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);

        ThreadPoolReport pool = Read(AnalysisJsonContext.Default.ThreadPoolReport, "threadpool", dump, "--offline", "--top", "0");
        TimerReport timers = Read(AnalysisJsonContext.Default.TimerReport, "timers", dump, "--offline", "--top", "0");
        AsyncReport calls = Read(AnalysisJsonContext.Default.AsyncReport, "async", dump, "--offline", "--tasks", "--top", "0", "--frames", "0");
        string[] outputs = Sos(sos, dump, runtimeDirectory, ["threadpool -wi", "timerinfo", "dumpasync --tasks"]);

        AssertSamePool(pool, outputs[0]);
        AssertSameTimers(timers, outputs[1]);
        using var session = DumpSession.Open(dump, cancellationToken: TestContext.Current.CancellationToken);
        AssertSameChains(calls, outputs[2], session.Runtime!.DataTarget.DataReader.ReadPointer, (tables, collected) =>
        {
            (HashSet<ulong> reached, MemoryRange[] segments) = WalkedWithoutCare(dump);
            MemoryRange? SegmentOf(ulong address) => segments.Select(static r => (MemoryRange?)r).FirstOrDefault(r => r!.Value.Contains(address));

            // The furthest object dumpasync's walk is shown to have reached in each segment: one it collected.
            Dictionary<ulong, ulong> furthest = collected.Select(a => (Segment: SegmentOf(a), Address: a)).Where(static p => p.Segment is not null)
                .GroupBy(static p => p.Segment!.Value.Start).ToDictionary(static g => g.Key, static g => g.Max(static p => p.Address));
            return [.. Sos(sos, dump, runtimeDirectory, [.. tables.Select(t => $"dumpheap -mt {t}")]).SelectMany(ObjectRows).Select(r => r.Address)
                .Where(a => reached.Contains(a) && SegmentOf(a) is { } segment && furthest.TryGetValue(segment.Start, out ulong last) && a <= last)];
        });
    }

    // The objects a walk of the heap without care reaches, as dumpasync walks it (ClrHeap.EnumerateObjects()): such a walk
    // ends a region at the first object whose type it cannot read, where dumpheap and DumpMiner walk with care and step
    // over it. A walk steps over the free part of each allocation context, and also over the gap the GC keeps after it
    // for a filler object, which holds no object yet. The ClrMD that dotnet-dump 10.0.750501 ships (4.2.747901) knows
    // only the contexts that have room left (start < end); at a full one (start == end) it reads that gap as an object
    // of no type and ends the region there. The ClrMD that DumpMiner uses (4.2.751201) steps over a full context too, so
    // this walk ends the region where dotnet-dump's ends it.
    private static (HashSet<ulong> Reached, MemoryRange[] Segments) WalkedWithoutCare(string dump)
    {
        using var session = DumpSession.Open(dump, cancellationToken: TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        ulong pointerSize = (ulong)runtime.DataTarget.DataReader.PointerSize;
        HashSet<ulong> full = [.. runtime.Threads.Select(static t => t.AllocationContext).Concat(runtime.Heap.SubHeaps.Select(static h => h.AllocationContext))
            .Where(static c => c.Start != 0 && c.Start == c.End).Select(static c => c.Start)];
        HashSet<ulong> reached = [];
        foreach (ClrSegment segment in runtime.Heap.Segments)
        {
            // As ClrMD walks: sizes aligned to 8 bytes on the large and pinned object heaps, else to the pointer size;
            // allocation contexts skipped everywhere but on the large object heap and in frozen segments.
            bool contexts = segment.Kind is not (GCSegmentKind.Large or GCSegmentKind.Frozen);
            ulong alignment = segment.Kind is GCSegmentKind.Large or GCSegmentKind.Pinned ? 7 : pointerSize - 1;
            foreach (ClrObject obj in segment.EnumerateObjects(carefully: false))
            {
                reached.Add(obj.Address);
                ulong end = obj.Address + ((Math.Max(obj.Size, 3 * pointerSize) + alignment) & ~alignment);
                if (contexts && full.Contains(end))
                {
                    break;
                }
            }
        }

        return (reached, [.. runtime.Heap.Segments.Select(static s => s.ObjectRange)]);
    }

    // threadpool: the counters as "Name: value" rows, or "Failed to obtain ThreadPool data." for a pool that never
    // started; -wi: a row per queued work item, "[Global] address type", whichever queue holds it.
    private static void AssertSamePool(ThreadPoolReport pool, string output)
    {
        if (output.Contains("Failed to obtain ThreadPool data.", StringComparison.Ordinal))
        {
            Assert.Null(pool.Counters);
            return;
        }

        ThreadPoolCountersView counters = Assert.IsType<ThreadPoolCountersView>(pool.Counters);
        Assert.Equal(Counter(output, "CPU utilization"), counters.CpuUtilization);
        Assert.Equal(Counter(output, "Workers Total"), counters.WorkersTotal);
        Assert.Equal(Counter(output, "Workers Running"), counters.WorkersRunning);
        Assert.Equal(Counter(output, "Workers Idle"), counters.WorkersIdle);
        Assert.Equal(Counter(output, "Worker Min Limit"), counters.MinThreads);
        Assert.Equal(Counter(output, "Worker Max Limit"), counters.MaxThreads);

        QueuedWorkItemList items = Assert.IsType<QueuedWorkItemList>(pool.WorkItems);
        Assert.Equal(
            SosWorkItem().Matches(output).Select(m => (Parse(m.Groups["address"].Value), m.Groups["type"].Value)).Order(),
            items.Items.Select(i => (Address(i.Address!), i.Type!)).Order());
    }

    private static int Counter(string output, string name) =>
        int.Parse(Regex.Match(output, $@"^{name}:\s+(\d+)", RegexOptions.Multiline).Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

    // timerinfo: "(L) 0x<timer> @ <due> ms every <period|------> ms | <state> (<state type>) -> <callback>"; SOS names a
    // callback only when it runs on an object.
    private static void AssertSameTimers(TimerReport timers, string output)
    {
        Match[] rows = [.. SosTimer().Matches(output).Cast<Match>()];
        TimerView[] listed = [.. Assert.IsType<TimerList>(timers.Timers).Items];
        Assert.Equal(
            rows.Select(r => (Parse(r.Groups["timer"].Value), r.Groups["list"].Value, long.Parse(r.Groups["due"].Value, System.Globalization.CultureInfo.InvariantCulture),
                r.Groups["period"].Value.StartsWith('-') ? (long?)null : long.Parse(r.Groups["period"].Value, System.Globalization.CultureInfo.InvariantCulture),
                Parse(r.Groups["state"].Value), r.Groups["stateType"].Value)).Order(),
            listed.Select(t => (Address(t.Address), t.List == TimerListKind.ShortTimers ? "S" : "L", t.DueTime, t.Period, t.State is { } s ? Address(s.Address) : 0UL, t.State?.Type ?? "")).Order());

        Dictionary<ulong, string> callbacks = listed.Where(t => t.Callback is not null).ToDictionary(t => Address(t.Address), t => t.Callback!.Name);
        Assert.All(rows.Where(r => r.Groups["callback"].Value.Length > 0), r => Assert.Equal(r.Groups["callback"].Value, callbacks[Parse(r.Groups["timer"].Value)]));
    }

    // The flags of a task's state that dumpasync names in its row, lowest bit first, as SOS's DescribeTaskFlags does: it
    // leaves out the others, so a task that waits to be completed shows none.
    private static readonly (int Bit, string Name)[] SosTaskStates =
    [
        (0x10000, "Started"), (0x20000, "DelegateInvoked"), (0x40000, "Disposed"), (0x80000, "ExceptionObservedByParent"),
        (0x100000, "CancellationAcknowledged"), (0x200000, "Faulted"), (0x400000, "Canceled"), (0x800000, "WaitingOnChildren"),
        (0x1000000, "RanToCompletion"), (0x4000000, "CompletionReserved"),
    ];

    private static string SosTaskFlags(int? flags) => string.Join('|', SosTaskStates.Where(s => (flags & s.Bit) is not (0 or null)).Select(static s => s.Name));

    // dumpasync --tasks: "STACK n", then a row per frame, indented two spaces a level: address, method table, the state
    // machine's state in parentheses (the flags of another task, "( )" when it has none of them, "()" for an object that
    // is not one), the type, and for a task that runs a delegate its method in braces. A chain that starts at a state
    // machine box first shows what it awaits: "<< Awaiting: address method-table type >>", which indents the frames one
    // level more.
    private static void AssertSameChains(AsyncReport calls, string output, Func<ulong, ulong> pointerAt, Func<IEnumerable<string>, HashSet<ulong>, HashSet<ulong>> withinReach)
    {
        List<(ulong Address, ulong MethodTable)?> awaiting = [];
        List<List<(int Depth, ulong Address, ulong MethodTable, string State, string Type)>> stacks = [];
        int indent = 0;
        foreach (string line in output.Split('\n'))
        {
            if (line.StartsWith("STACK ", StringComparison.Ordinal))
            {
                stacks.Add([]);
                awaiting.Add(null);
                indent = 0;
            }
            else if (SosAwaiting().Match(line) is { Success: true } awaiter && stacks.Count > 0)
            {
                awaiting[^1] = (Parse(awaiter.Groups["address"].Value), Parse(awaiter.Groups["mt"].Value));
                indent = 1;
            }
            else if (SosAsyncFrame().Match(line.TrimEnd()) is { Success: true } frame && stacks.Count > 0)
            {
                stacks[^1].Add((
                    (frame.Groups["indent"].Length / 2) - indent, Parse(frame.Groups["address"].Value), Parse(frame.Groups["mt"].Value),
                    frame.Groups["state"].Value.Trim(), frame.Groups["type"].Value));
            }
        }

        AsyncChain[] chains = AsSosSplits(Assert.IsType<AsyncChainList>(calls.Chains).Items);
        HashSet<ulong> printed = [.. stacks.SelectMany(s => s.Select(f => f.Address))];
        AsyncFrame[] unprinted = [.. chains.SelectMany(c => c.Frames).Where(f => !printed.Contains(Address(f.Address))).DistinctBy(f => f.Address)];
        if (unprinted.Length == 0)
        {
            Assert.True(
                stacks.Count == chains.Length,
                $"dumpasync printed {stacks.Count} stacks, DumpMiner listed {chains.Length} chains:\n" +
                string.Join('\n', chains.Select(c => string.Join(" < ", c.Frames.Select(f => $"{f.Address} {f.StateMachineType ?? f.Type}")))) +
                $"\n{output}");
            for (int i = 0; i < chains.Length; i++)
            {
                AssertSameStack(chains[i], stacks[i], awaiting[i], pointerAt);
            }

            return;
        }

        // dumpasync finds the tasks by walking the heap without care, so its walk can end a region before the end
        // DumpMiner's careful walk reaches: on dumps of Windows and Linux, every object it left out lay past its last
        // object in one region. The chains are compared on the objects within its reach: those SOS's own dumpheap
        // lists, that a walk without care reaches, and that lie no further in their region than an object dumpasync
        // collected, which shows that its walk got that far. dumpasync collected the first object of each stack and
        // each state machine box it prints with its await state; one it only reached as a continuation shows its
        // flags instead. Each object within reach is one dumpasync prints, as the same object, and a chain of only
        // such objects is the stack it prints from the same first object.
        HashSet<ulong> collected = [.. stacks.SelectMany(static s => s.Where((f, i) => i == 0 || int.TryParse(f.State, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out _)).Select(static f => f.Address))];
        HashSet<ulong> walked = withinReach(unprinted.Select(f => f.MethodTable).Distinct(StringComparer.Ordinal), collected);
        AsyncFrame[] missed = [.. unprinted.Where(f => walked.Contains(Address(f.Address)))];
        Assert.True(
            missed.Length == 0,
            $"dumpheap lists {missed.Length} objects of DumpMiner's chains that dumpasync does not print:\n" +
            string.Join('\n', missed.Select(f => $"{f.Address} {f.StateMachineType ?? f.Type}")) +
            $"\n{output}");

        Dictionary<ulong, AsyncFrame> listed = chains.SelectMany(c => c.Frames).DistinctBy(f => f.Address).ToDictionary(f => Address(f.Address));
        foreach ((_, ulong address, ulong methodTable, string state, string type) in stacks.SelectMany(s => s))
        {
            Assert.True(listed.TryGetValue(address, out AsyncFrame? frame), $"dumpasync prints {address:x} {type}, which no chain of DumpMiner holds.");
            (_, _, ulong listedTable, string listedState, string listedType) = Row(frame, collected);
            Assert.Equal((methodTable, state, type), (listedTable, listedState, listedType));
        }

        Dictionary<ulong, int> startsStack = stacks.Select((s, i) => (s, i)).Where(p => p.s.Count > 0).ToDictionary(p => p.s[0].Address, p => p.i);
        int compared = 0;
        foreach (AsyncChain chain in chains.Where(c => c.Frames.All(f => printed.Contains(Address(f.Address)))))
        {
            AsyncFrame first = chain.Frames[0];
            Assert.True(startsStack.TryGetValue(Address(first.Address), out int i), $"dumpasync prints no stack from {first.Address} {first.StateMachineType ?? first.Type}, the first object of chain {chain.Number}.");
            AssertSameStack(chain, stacks[i], awaiting[i], pointerAt, collected);
            compared++;
        }

        Assert.SkipWhen(compared == 0, $"Every chain holds an object beyond SOS's walk of the heap ({unprinted.Length} objects), so none is compared as a stack.");
    }

    // DumpMiner's chains as dumpasync prints them. A DumpMiner chain goes on through a call that runtime async runs: how the
    // call awaits, its suspended methods, then its task. dumpasync ends a stack at how the call awaits, does not print the
    // methods, and starts another stack at the call's task, by whose address it takes its place among the others.
    private static AsyncChain[] AsSosSplits(IEnumerable<AsyncChain> chains)
    {
        List<AsyncChain> split = [];
        foreach (AsyncChain chain in chains)
        {
            // For each frame that the current one continues, the nearest last: the stack that SOS goes on with after it, null
            // when SOS starts another, and the depth of what continues it there.
            List<(List<AsyncFrame>? Stack, int Depth)> path = [];
            foreach (AsyncFrame frame in chain.Frames)
            {
                path.RemoveRange(frame.Depth, path.Count - frame.Depth);
                (List<AsyncFrame>? stack, int depth) = path.Count > 0 ? path[^1] : (null, 0);
                bool howACallAwaits = frame.Kind == AsyncFrameKind.RuntimeAsyncContinuation;
                if (frame.Kind != AsyncFrameKind.RuntimeAsyncMethod && !(howACallAwaits && stack is null))
                {
                    if (stack is null)
                    {
                        stack = [];
                        split.Add(chain with { Frames = stack });
                    }

                    stack.Add(frame with { Depth = depth++ });
                }

                path.Add(howACallAwaits ? (null, 0) : (stack, depth));
            }
        }

        // Chains that start apart and meet before a runtime-async call go through the same task, which SOS prints once.
        return [.. split.GroupBy(static c => c.Frames[0].Address).Select(static same =>
        {
            AsyncChain first = same.First();
            Assert.All(same.Skip(1), other => Assert.Equal(first.Frames.Select(static f => Row(f)), other.Frames.Select(static f => Row(f))));
            return first;
        }).OrderBy(static c => Address(c.Frames[0].Address))];
    }

    private static void AssertSameStack(AsyncChain chain, List<(int Depth, ulong Address, ulong MethodTable, string State, string Type)> stack, (ulong Address, ulong MethodTable)? awaiting, Func<ulong, ulong> pointerAt, HashSet<ulong>? collected = null)
    {
        Assert.Equal(stack, chain.Frames.Select(f => Row(f, collected)));
        if (awaiting is { } awaited)
        {
            AsyncAwaiter awaiter = Assert.IsType<AsyncAwaiter>(chain.Frames[0].Awaiter);
            // dumpasync, too, takes the first awaiter that is not all zeros, but reads as many bytes as the awaiter's type
            // has. Where that is the generic definition, which can be larger than the awaiter (.NET 10 on Windows), it can
            // print the awaiter of an await that is over: the compiler cleared what it held, its first field.
            if (awaited.Address != Address(awaiter.Address) && chain.Frames[0].Awaits is not null && pointerAt(awaited.Address) == 0)
            {
                return;
            }

            Assert.Equal(awaited, (Address(awaiter.Address), Address(awaiter.MethodTable)));
        }
    }

    // A frame as dumpasync prints it: its depth, address, method table, state and type. dumpasync prints the await state
    // of a state machine box it collected; a box it did not collect, which it reaches only as another's continuation,
    // shows its task flags instead. With collected null, every box is one it collected.
    private static (int Depth, ulong Address, ulong MethodTable, string State, string Type) Row(AsyncFrame frame, HashSet<ulong>? collected = null) =>
        (frame.Depth, Address(frame.Address), Address(frame.MethodTable),
         frame.State is { } state && (collected is null || collected.Contains(Address(frame.Address)))
             ? state.ToString(System.Globalization.CultureInfo.InvariantCulture)
             : SosTaskFlags(frame.StateFlags),
         frame.StateMachineType ?? frame.Type);

    [GeneratedRegex(@"^\[Global[^\]]*\]\s+(?<address>[0-9a-fA-F]+)\s+(?<type>\S+)", RegexOptions.Multiline)]
    private static partial Regex SosWorkItem();

    [GeneratedRegex(@"^\((?<list>[SL])\) 0x(?<timer>[0-9A-Fa-f]+) @\s+(?<due>\d+) ms every\s+(?<period>\S+) ms \|\s+(?<state>[0-9A-Fa-f]+) \((?<stateType>[^)]*)\) -> ?(?<callback>.*?)\s*$", RegexOptions.Multiline)]
    private static partial Regex SosTimer();

    [GeneratedRegex(@"^<< Awaiting: (?<address>[0-9a-fA-F]{16}) (?<mt>[0-9a-fA-F]{16}) .+ >>")]
    private static partial Regex SosAwaiting();

    [GeneratedRegex(@"^(?<indent>\s*)(?<address>[0-9a-fA-F]{16}) (?<mt>[0-9a-fA-F]{16}) \((?<state>[^)]*)\) (?<type>.+?)(?: \{.*\})?$")]
    private static partial Regex SosAsyncFrame();
}
