// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0009: tasks that faulted while no code awaited them or read their exception.</summary>
internal sealed class UnobservedTaskExceptionRule : IRule
{
    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0009",
        Title = "Unobserved task exception",
        Problem = "unobserved-task-exception",
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports tasks that faulted and whose exception no code observed: nothing awaited them, waited for them, "
            + "or read their Exception property. The work they did failed without anyone knowing, as with a "
            + "fire-and-forget call to an async method. Tasks are grouped by the async method or delegate that "
            + "faulted and by the exception, and counted whether they are still referenced or unreachable but not yet "
            + "collected. A faulted task that a pending task references, directly or in an array or list of tasks as "
            + "Task.WhenAll keeps them, is not counted, because that task may still observe it when it resumes.",
        MessageFormat = CompositeFormat.Parse("{0} of {1} faulted with {2}, and no code observed the exception."),
        OtherMessageFormats = [WithoutMethod],
    };

    // A task with no method of its own, such as a promise that Task.Run returns for an async delegate.
    private static readonly CompositeFormat WithoutMethod = CompositeFormat.Parse("{0} faulted with {1}, and no code observed the exception.");

    // Task.WhenAll keeps every task it waits for; this many of them are checked.
    private const int MaxHeldTasks = 1_000_000;

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        // Counts of faulted tasks over part of the heap would understate the problem.
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        HeapInstances instances = context.Instances;
        Dictionary<ulong, Unobserved> unobserved = [];
        int observed = 0;
        int unreadable = 0;
        foreach (ClrObject holder in instances.Of(InstanceKind.TaskExceptionHolder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!holder.TryReadObjectField("m_task", out ClrObject task) || !task.IsValid || ClrTasks.State(task) is not { } state)
            {
                unreadable++;
                continue;
            }

            // A canceled task's holder keeps the cancellation, which is not a fault.
            if ((state & ClrTasks.Faulted) == 0)
            {
                continue;
            }

            if (ClrTasks.FaultExceptions(holder).FirstOrDefault() is not { IsValid: true } first || first.AsException() is not { } exception ||
                !holder.TryReadField("m_isHandled", out bool handled))
            {
                unreadable++;
            }
            else if (handled)
            {
                observed++;
            }
            else
            {
                unobserved.TryAdd(task.Address, new Unobserved(task, holder.Address, exception));
            }
        }

        int awaited = RemoveHeldByPendingTasks(instances, context.RuntimeAsync, unobserved, cancellationToken);
        if (unobserved.Count == 0)
        {
            string reason = (observed, awaited) switch
            {
                (0, 0) => "No task in the heap has faulted with an exception that could be read.",
                (_, 0) => $"Every faulted task had its exception observed: {Tasks(observed)}.",
                _ => $"No faulted task has an unobserved exception that nothing can still observe: {Tasks(observed)} observed, {Tasks(awaited)} held by pending tasks that may still observe them.",
            };
            return new RuledOut(unreadable == 0 ? reason : $"{reason} The task or exceptions of {Count(unreadable)} exception {(unreadable == 1 ? "holder" : "holders")} could not be read.");
        }

        HeapGraph heap = context.Heap;
        HashSet<ulong> finalizable = [.. context.Runtime.Heap.EnumerateFinalizerRoots().Select(static r => r.Object.Address)];
        return new Detected([.. unobserved.Values
            .GroupBy(u => FaultOf(context, u))
            .OrderByDescending(static g => g.Count())
            .ThenBy(static g => g.Key.Origin, StringComparer.Ordinal)
            .Take(MaxFindings)
            .Select(g => Report(context, heap, finalizable, g.Key, [.. g]))]);
    }

    /// <summary>
    /// Leaves out the faulted tasks that a pending task references, such as the task an async method awaits, whose
    /// continuation has not run yet: that method observes the exception when it resumes. A pending <c>Task.WhenAll</c>
    /// keeps its tasks in an array, or its faulted ones in a list, and observes them when it completes. Returns how many
    /// were left out.
    /// </summary>
    private static int RemoveHeldByPendingTasks(HeapInstances instances, RuntimeAsyncCalls runtimeAsync, Dictionary<ulong, Unobserved> faulted, CancellationToken cancellationToken)
    {
        int removed = 0;
        foreach (ClrObject task in instances.Of(InstanceKind.Task))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (faulted.Count == 0)
            {
                break;
            }

            if (ClrTasks.State(task) is { } state && (state & ClrTasks.Completed) == 0)
            {
                removed += RemoveReferenced(task, faulted);

                // In a debug build the state machine is a class of its own, which holds the awaiter.
                if (task.TryReadObjectField("StateMachine", out ClrObject stateMachine) && stateMachine.IsValid)
                {
                    removed += RemoveReferenced(stateMachine, faulted);
                }

                // A call that runtime async runs keeps what it awaits, and the locals of its methods, in objects of their own.
                if (runtimeAsync.Of(task) is { } call)
                {
                    removed += call.Methods.Select(static m => m.Continuation).Concat(call.Leaf is { } leaf ? [leaf] : []).Sum(c => RemoveReferenced(c, faulted));
                }
            }
        }

        return removed;
    }

    private static int RemoveReferenced(ClrObject referrer, Dictionary<ulong, Unobserved> faulted)
    {
        int removed = 0;
        foreach (ClrObject reference in referrer.EnumerateReferences(carefully: true))
        {
            foreach (ClrObject task in ClrTasks.Held(reference, MaxHeldTasks))
            {
                if (faulted.Remove(task.Address))
                {
                    removed++;
                }
            }
        }

        return removed;
    }

    private static Fault FaultOf(RuleContext context, Unobserved faulted)
    {
        ClrException exception = faulted.Exception;
        string type = exception.Type?.DisplayName ?? HeapGraph.UnknownType;
        string? throwing = RuleSupport.ThrowingMethod(exception, context.Session?.Dac);
        if (faulted.Task.Type is not { } task || !ClrTasks.IsRuntimeAsyncTask(task))
        {
            return new Fault(ClrTasks.Origin(faulted.Task), type, throwing);
        }

        // A call that runtime async ran names no method once it completed; its exception's stack does.
        string? origin = context.RuntimeAsync.Faulted(exception);
        return new Fault(origin, type, RuleSupport.Thrower(exception, context.Session?.Dac) is { Frame.Method: { } thrower } && RuntimeAsyncCalls.NameOf(thrower) == origin ? origin : throwing);
    }

    /// <summary>
    /// The report of one group. A task is unreachable when the marking did not reach it, or reached it only through its
    /// exception holder in the finalization queue, which the runtime is about to finalize.
    /// </summary>
    private static Finding Report(RuleContext context, HeapGraph heap, HashSet<ulong> finalizable, Fault fault, List<Unobserved> tasks)
    {
        List<ulong> unreachableTasks = [.. tasks.Where(t => !heap.IsLive(t.Task.Address) || finalizable.Contains(t.Holder)).Select(static t => t.Task.Address)];
        int unreachable = unreachableTasks.Count;
        string count = Tasks(tasks.Count);
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{(fault.Origin is null ? count : $"{count} of {fault.Origin}")} faulted with {fault.ExceptionType} and no code observed the exception",
            Name = "unobserved-faulted-tasks",
            Value = tasks.Count,
            Unit = CounterUnit.Count,
            Objects = FirstObjects(context.Runtime.Heap, tasks.Select(static t => t.Task.Address)),
        });
        string unreachableId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{Count(unreachable)} of them {(unreachable == 1 ? "is" : "are")} unreachable: the runtime reports {(unreachable == 1 ? "its exception" : "their exceptions")} to TaskScheduler.UnobservedTaskException when {(unreachable == 1 ? "it is" : "they are")} collected",
            Name = "unreachable-unobserved-faulted-tasks",
            Value = unreachable,
            Unit = CounterUnit.Count,
            Objects = FirstObjects(context.Runtime.Heap, unreachableTasks),
        });

        ExceptionDetail detail = ClrMapping.Exception(tasks[0].Exception, context.Session?.Dac);
        string exceptionId = context.AddEvidence(new ExceptionEvidence
        {
            Title = $"{detail.Type} of a faulted task{(fault.Origin is null ? "" : $" of {fault.Origin}")}",
            Exception = detail,
        });

        List<Subject> subjects = [];
        if (fault.Origin is not null)
        {
            subjects.Add(Subject.Method(fault.Origin));
        }

        subjects.Add(Subject.Type(fault.ExceptionType));
        if (fault.ThrowingMethod is not null && fault.ThrowingMethod != fault.Origin)
        {
            subjects.Add(Subject.Method(fault.ThrowingMethod));
        }

        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            Confidence.High,
            arguments:
            [
                new MessageArgument { Text = count, EvidenceId = countId },
                .. fault.Origin is null ? Array.Empty<MessageArgument>() : [new MessageArgument { Text = fault.Origin, EvidenceId = exceptionId }],
                new MessageArgument { Text = fault.ExceptionType, EvidenceId = exceptionId },
            ],
            subjects: subjects,
            evidenceIds: [countId, unreachableId, exceptionId, .. StackGapEvidence(context, heap)],
            messageFormat: fault.Origin is null ? WithoutMethod : null);
    }

    private static string Tasks(int count) => count == 1 ? "1 task" : $"{Count(count)} tasks";

    /// <param name="Task">The faulted task.</param>
    /// <param name="Holder">Address of its exception holder.</param>
    /// <param name="Exception">The first exception it holds.</param>
    private readonly record struct Unobserved(ClrObject Task, ulong Holder, ClrException Exception);

    /// <param name="Origin">The async method or delegate the tasks ran; null for promises, which run no code of their own.</param>
    /// <param name="ExceptionType">The type of the first exception each task holds.</param>
    /// <param name="ThrowingMethod">The first method outside the core library on that exception's stack; null when there is none.</param>
    private readonly record struct Fault(string? Origin, string ExceptionType, string? ThrowingMethod);
}
