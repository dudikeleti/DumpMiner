// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>
/// Calls and threads of one method that wait for a process to end whose output nothing reads. The program asked to get the
/// output through a pipe, which holds only so much: a process that writes more stops until something reads it, and never ends.
/// </summary>
/// <param name="Method">The method that waits.</param>
/// <param name="Streams">What nothing reads.</param>
/// <param name="Calls">Its async calls that wait, each with the task it waits for.</param>
/// <param name="Threads">The threads that wait in it.</param>
/// <param name="Processes">The processes.</param>
internal sealed record UnreadChildren(
    string Method, string Streams, IReadOnlyList<(AsyncHangRule.Call Call, ClrObject Task)> Calls, IReadOnlyList<ThreadActivity> Threads, IReadOnlyList<ClrObject> Processes)
{
    // How many files that processes were started from the evidence names.
    private const int MaxFiles = 3;

    private const string Rest = "a process to end, but nothing reads the {2} that it writes to a pipe.";

    public static readonly CompositeFormat ManyCalls = CompositeFormat.Parse("{0} of {1} may wait forever: each awaits " + Rest);
    public static readonly CompositeFormat OneCall = CompositeFormat.Parse("{0} of {1} may wait forever: it awaits " + Rest);
    public static readonly CompositeFormat ManyThreads = CompositeFormat.Parse("{0} may wait forever in {1}: each waits for " + Rest);
    public static readonly CompositeFormat OneThread = CompositeFormat.Parse("{0} may wait forever in {1}: it waits for " + Rest);

    /// <summary>What waits for such processes, one group for each method, the one with the most waits first.</summary>
    /// <param name="context">The dump.</param>
    /// <param name="waits">What waits for each task of a completion source that code which can still run reaches.</param>
    public static List<UnreadChildren> Find(RuleContext context, IReadOnlyDictionary<ulong, (ClrObject Task, AsyncHangRule.WaitChain Chain)> waits)
    {
        Dictionary<ulong, (ClrObject Process, string Streams)> unread = [];
        foreach (ClrObject process in context.Instances.Of(InstanceKind.Process))
        {
            if (ClrProcesses.UnreadOutput(process) is { Count: > 0 } streams)
            {
                unread.Add(process.Address, (process, RuleSupport.List(streams)));
            }
        }

        if (unread.Count == 0)
        {
            return [];
        }

        List<Wait> found = [];
        foreach ((ClrObject process, string streams) in unread.Values)
        {
            foreach ((ClrObject task, AsyncHangRule.WaitChain chain) in ClrProcesses.TasksOfTheEnd(process).Distinct().Where(waits.ContainsKey).Select(t => waits[t]))
            {
                found.AddRange(chain.Calls.Select(call => new Wait(call.Method, streams, process, call, task, Thread: null)));
            }
        }

        foreach (ThreadActivity thread in context.Stacks.Activities.Where(static a => a.IsBlocked))
        {
            // The outermost frame of the wait: its object is the process.
            int last = -1;
            for (int i = 0; i < thread.Frames.Count && (last < 0 || i == last + 1); i++)
            {
                last = thread.Frames[i].Method is { Name: "WaitForExit" or "WaitForExitCore", Type.DisplayName: ClrProcesses.ProcessType } ? i : last;
            }

            if (last >= 0 && thread.Frames.Skip(last + 1).Select(static f => f.Method).OfType<ClrMethod>().Select(ClrMapping.MethodName).FirstOrDefault(ClrTasks.IsProgramMethod) is { } method &&
                thread.Roots().Where(r => r.Index <= last).Select(r => unread.GetValueOrDefault(r.Object.Address)).FirstOrDefault(static p => p.Streams is not null) is { Streams: { } name } waited)
            {
                found.Add(new Wait(method, name, waited.Process, default, default, thread));
            }
        }

        return
        [
            .. found
                .GroupBy(static w => (w.Method, w.Streams, OfThreads: w.Thread is not null))
                .Select(static g => new UnreadChildren(
                    g.Key.Method,
                    g.Key.Streams,
                    [.. g.Where(static w => w.Thread is null).DistinctBy(static w => w.Call.Address).Select(static w => (w.Call, w.Task))],
                    [.. g.Select(static w => w.Thread).OfType<ThreadActivity>()],
                    [.. g.Select(static w => w.Process).DistinctBy(static p => p.Address)]))
                .OrderByDescending(static g => g.Calls.Count + g.Threads.Count)
                .ThenBy(static g => g.Method, StringComparer.Ordinal),
        ];
    }

    /// <summary>
    /// The finding, with low confidence: the dump does not show how much the process has written. The evidence is what
    /// waits, and the processes.
    /// </summary>
    public Finding Report(RuleContext context, string[] caveatIds)
    {
        bool one = Calls.Count + Threads.Count == 1;
        string waiting = Calls.Count > 0
            ? RuleSupport.Count(Calls.Count, "call", "calls")
            : one ? $"Thread {RuleSupport.Id(Threads[0].Thread)}" : RuleSupport.Count(Threads.Count, "thread", "threads");
        string[] waitingIds = Calls.Count > 0
            ? [context.AddEvidence(AsyncHangRule.Calls(context, Method, Calls, $"{waiting} of {Method} that {(one ? "awaits" : "await")} the end of a process"))]
            : [.. context.AddStacksOf(Threads.Select(static t => t.Thread))];
        string files = string.Join(", ", Processes.Select(ClrProcesses.FileName).OfType<string>().Distinct(StringComparer.Ordinal).Take(MaxFiles));
        string processesId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{RuleSupport.Count(Processes.Count, "process that has", "processes that have")} not ended, as far as the program knows, "
                + $"and whose {Streams} the program redirected and has not asked for{(files.Length == 0 ? string.Empty : $": {files}")}",
            Name = "unread-processes",
            Value = Processes.Count,
            Unit = CounterUnit.Count,
            Objects = FirstObjects(context.Runtime.Heap, Processes.Select(static p => p.Address)),
        });
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.High,
            Confidence.Low,
            arguments:
            [
                new MessageArgument { Text = waiting, EvidenceId = waitingIds.FirstOrDefault() ?? processesId },
                new MessageArgument { Text = Method, EvidenceId = waitingIds.FirstOrDefault() ?? processesId },
                new MessageArgument { Text = Streams, EvidenceId = processesId },
            ],
            subjects: [Subject.Method(Method)],
            evidenceIds: [.. waitingIds, processesId, .. caveatIds],
            messageFormat: (Calls.Count > 0, one) switch
            {
                (true, true) => OneCall,
                (true, false) => ManyCalls,
                (false, true) => OneThread,
                (false, false) => ManyThreads,
            },
            doubt: "The process stops only once the pipe is full, after 64 KiB on Linux and often less elsewhere, and the dump does not show how much it wrote: until then it runs on, and can end.");
    }

    private readonly record struct Wait(string Method, string Streams, ClrObject Process, AsyncHangRule.Call Call, ClrObject Task, ThreadActivity? Thread);
}
