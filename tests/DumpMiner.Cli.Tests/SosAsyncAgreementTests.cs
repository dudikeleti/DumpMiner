// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using DumpMiner.Analysis;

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
        AssertSameChains(calls, outputs[2]);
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
    private static void AssertSameChains(AsyncReport calls, string output)
    {
        List<(ulong Address, ulong MethodTable)?> awaiting = [];
        List<List<(int, ulong, ulong, string, string)>> stacks = [];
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

        AsyncChain[] chains = [.. Assert.IsType<AsyncChainList>(calls.Chains).Items.OrderBy(c => c.Number)];
        Assert.True(
            stacks.Count == chains.Length,
            $"dumpasync printed {stacks.Count} stacks, DumpMiner listed {chains.Length} chains:\n" +
            string.Join('\n', chains.Select(c => string.Join(" < ", c.Frames.Select(f => $"{f.Address} {f.StateMachineType ?? f.Type}")))) +
            $"\n{output}");
        for (int i = 0; i < chains.Length; i++)
        {
            Assert.Equal(
                stacks[i],
                chains[i].Frames.Select(f => (f.Depth, Address(f.Address), Address(f.MethodTable), f.State?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? SosTaskFlags(f.StateFlags), f.StateMachineType ?? f.Type)));
            if (awaiting[i] is { } awaited)
            {
                AsyncAwaiter awaiter = Assert.IsType<AsyncAwaiter>(chains[i].Frames[0].Awaiter);
                Assert.Equal(awaited, (Address(awaiter.Address), Address(awaiter.MethodTable)));
            }
        }
    }

    [GeneratedRegex(@"^\[Global[^\]]*\]\s+(?<address>[0-9a-fA-F]+)\s+(?<type>\S+)", RegexOptions.Multiline)]
    private static partial Regex SosWorkItem();

    [GeneratedRegex(@"^\((?<list>[SL])\) 0x(?<timer>[0-9A-Fa-f]+) @\s+(?<due>\d+) ms every\s+(?<period>\S+) ms \|\s+(?<state>[0-9A-Fa-f]+) \((?<stateType>[^)]*)\) -> ?(?<callback>.*?)\s*$", RegexOptions.Multiline)]
    private static partial Regex SosTimer();

    [GeneratedRegex(@"^<< Awaiting: (?<address>[0-9a-fA-F]{16}) (?<mt>[0-9a-fA-F]{16}) .+ >>")]
    private static partial Regex SosAwaiting();

    [GeneratedRegex(@"^(?<indent>\s*)(?<address>[0-9a-fA-F]{16}) (?<mt>[0-9a-fA-F]{16}) \((?<state>[^)]*)\) (?<type>.+?)(?: \{.*\})?$")]
    private static partial Regex SosAsyncFrame();
}
