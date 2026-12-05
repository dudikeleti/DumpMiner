// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;

namespace DumpMiner.Rules;

/// <summary>DM0003: threads wait for each other's locks in a cycle.</summary>
internal sealed class DeadlockRule : IRule
{
    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0003",
        Title = "Deadlock",
        Problem = "deadlock",
        Cost = RuleCost.Stacks,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports threads that wait for each other's locks in a cycle, so that none of them can continue. It covers "
            + "Monitor, which the C# lock statement uses, and System.Threading.Lock: owners come from the sync block "
            + "table up to .NET 10 and on .NET Framework, and from the lock's owner field and the runtime's data "
            + "descriptor from .NET 11. Events, semaphores, tasks and reader-writer locks do not record an owner, so a cycle that "
            + "passes through one of them is not found.",
        MessageFormat = CompositeFormat.Parse("Threads {0} wait for each other's locks on {1} in a cycle, so none of them can continue."),
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        LockTable locks = context.Locks;
        if (locks.Deadlocks.Count == 0)
        {
            return RuleOut(context, locks);
        }

        List<Finding> findings = [];
        foreach (Deadlock deadlock in locks.Deadlocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<string> types = [.. deadlock.Locks.Select(l => l.LockObject.Type).Distinct(StringComparer.Ordinal)];
            string threads = RuleSupport.List([.. deadlock.Threads.Select(RuleSupport.Id)]);
            string tableId = context.AddEvidence(new LockTableEvidence
            {
                Title = $"Locks in the cycle of threads {threads}",
                Locks = [.. deadlock.Locks.Select(l => l.ToEntry())],
            });

            List<Subject> subjects =
            [
                .. deadlock.Threads.Select(t => Subject.Thread(t.ManagedThreadId)),
                .. types.Select(Subject.Type),
                .. context.CallerSubjects(deadlock.Threads),
            ];

            findings.Add(context.CreateFinding(
                FindingRole.Cause,
                Severity.Critical,
                Confidence.High,
                arguments:
                [
                    new MessageArgument { Text = threads, EvidenceId = tableId },
                    new MessageArgument { Text = RuleSupport.List(types), EvidenceId = tableId },
                ],
                subjects: subjects,
                evidenceIds: [tableId, .. context.AddStacksOf(deadlock.Threads)]));
        }

        return new Detected(findings);
    }

    private static RuledOut RuleOut(RuleContext context, LockTable locks)
    {
        int waiters = locks.Locks.Sum(l => l.Waiters.Count);
        string reason = waiters == 0 && locks.UnknownWaiters.Count == 0
            ? "No thread is blocked acquiring a lock."
            : $"{RuleSupport.Count(waiters, "thread waits", "threads wait")} for a lock, and no waits form a cycle.";
        if (locks.UnknownWaiters.Count > 0)
        {
            reason += string.Create(CultureInfo.InvariantCulture, $" The lock that {RuleSupport.Count(locks.UnknownWaiters.Count, "more thread waits", "more threads wait")} for could not be identified.");
        }

        if (locks.Locks.Count == 0)
        {
            return new RuledOut(reason);
        }

        string tableId = context.AddEvidence(new LockTableEvidence
        {
            Title = RuleSupport.Count(locks.Locks.Count, "lock that threads wait for", "locks that threads wait for"),
            Locks = [.. locks.Locks.Select(l => l.ToEntry())],
        });
        return new RuledOut(reason) { EvidenceIds = [tableId] };
    }
}
