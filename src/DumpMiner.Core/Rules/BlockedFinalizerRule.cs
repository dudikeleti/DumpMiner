// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>DM0005: the finalizer thread is blocked inside a finalizer.</summary>
internal sealed class BlockedFinalizerRule : IRule
{
    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0005",
        Title = "Blocked finalizer",
        Problem = "blocked-finalizer",
        Cost = RuleCost.Stacks,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports a finalizer thread that is blocked in a finalizer, waiting for a lock, an event, a task or another "
            + "thread. The runtime runs all finalizers on that one thread, so while it waits no other finalizer runs, "
            + "and every object queued for finalization stays in memory with everything it references. A finalizer "
            + "that calls Thread.Sleep with no timeout, as its code shows, is reported too; one that is only slow, such "
            + "as one that sleeps for a while, is not.",
        MessageFormat = CompositeFormat.Parse("The finalizer thread is blocked in {0}, waiting for {1}, so no other finalizer can run."),
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.Stacks.Activities.FirstOrDefault(a => a.Thread.IsFinalizer) is not { } finalizer)
        {
            return new NotApplicable("The dump has no live finalizer thread.");
        }

        Subject finalizerThread = Subject.Thread(finalizer.Thread.ManagedThreadId);
        SleepCheck? sleep = context.Session is { } session ? finalizer.CheckSleep(session) : null;
        if (sleep is { ForGood: null })
        {
            return new Inconclusive(
                OutcomeReason.ImageNotFound,
                $"The finalizer thread sleeps in Thread.Sleep, called from {ClrMapping.MethodName(sleep.Caller)}, and neither the dump nor this machine "
                + $"has the code of {SleepEvidence.FileName(sleep.Caller)}, so whether it sleeps for good, which blocks every other finalizer, was not checked.");
        }

        if (sleep is not { ForGood: true } && (!finalizer.IsBlocked || finalizer.Caller is null))
        {
            string reason = finalizer switch
            {
                { Caller: { } running, Blocking: Blocking.Sleep } when sleep is not null =>
                    $"The finalizer thread is running {ClrMapping.MethodName(running)}, which sleeps, not blocked: nowhere does its code pass Thread.Sleep the infinite timeout as a constant.",
                { Caller: { } running } => $"The finalizer thread is running {ClrMapping.MethodName(running)}{(finalizer.Blocking == Blocking.Sleep ? ", which sleeps" : "")}, not blocked.",
                _ when finalizer.Frames.Any(f => f.Method is not null) => "The finalizer thread is in the core library, not in a finalizer of the application.",
                _ => "The finalizer thread is idle, waiting for objects to finalize.",
            };
            return new RuledOut(reason) { Subjects = [finalizerThread] };
        }

        string stackId = context.AddStackOf(finalizer.Thread) ?? throw new InvalidOperationException("A live thread has no stack group.");
        string method = ClrMapping.MethodName(FinalizeMethod(finalizer) ?? finalizer.Caller!);
        List<Subject> subjects = [Subject.Method(method), finalizerThread];
        List<string> evidenceIds = [stackId];
        string waitsFor;
        string waitEvidenceId = stackId;
        ClrThread? lockOwner = null;
        if (context.Locks.WaitedBy(finalizer.Thread) is { } waited)
        {
            waitEvidenceId = context.AddEvidence(new LockTableEvidence { Title = "Lock the finalizer thread waits for", Locks = [waited.ToEntry()] });
            evidenceIds.Add(waitEvidenceId);
            subjects.Add(Subject.Type(waited.LockObject.Type));
            lockOwner = waited.Owner;
            waitsFor = $"a lock on {waited.LockObject.Type}";
            if (lockOwner is not null)
            {
                waitsFor += $" held by thread {RuleSupport.Id(lockOwner)}";
                subjects.Add(Subject.Thread(lockOwner.ManagedThreadId));
                evidenceIds.AddRange(context.AddStacksOf([lockOwner]).Except(evidenceIds));
            }
        }
        else if (sleep is { ForGood: true })
        {
            waitsFor = "a sleep with no timeout to end";
            evidenceIds.AddRange(SleepEvidence.ReadOutsideTheDump(context, [sleep]));
        }
        else
        {
            waitsFor = finalizer switch
            {
                { WaitsForTask: true } => "a task",
                { Blocking: Blocking.Lock } => "a lock",
                { Blocking: Blocking.Join } => "another thread to end",
                _ => "a signal",
            };
        }

        Finding finding = context.CreateFinding(
            FindingRole.Cause,
            Severity.High,
            Confidence.High,
            arguments:
            [
                new MessageArgument { Text = method, EvidenceId = stackId },
                new MessageArgument { Text = waitsFor, EvidenceId = waitEvidenceId },
            ],
            subjects: subjects,
            evidenceIds: evidenceIds);

        // A deadlock that holds the lock the finalizer waits for is why the finalizer is blocked.
        Subject? owner = lockOwner is null ? null : Subject.Thread(lockOwner.ManagedThreadId);
        return new Detected([finding])
        {
            Links =
            [
                .. context.PriorFindings
                    .Where(f => owner is not null && f.Problem == "deadlock" && f.Subjects.Contains(owner))
                    .LinkTo(finding),
            ],
        };
    }

    /// <summary>The finalizer on the stack: the outermost <c>Finalize</c> above the runtime's call into finalizers.</summary>
    private static ClrMethod? FinalizeMethod(ThreadActivity finalizer) =>
        finalizer.Frames.Select(f => f.Method).LastOrDefault(m => m is { Name: "Finalize" } && !ClrMapping.IsCoreLibrary(m));
}
