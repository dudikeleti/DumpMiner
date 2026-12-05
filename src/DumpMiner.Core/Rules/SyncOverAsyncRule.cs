// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;

namespace DumpMiner.Rules;

/// <summary>DM0006: thread-pool threads block until a task completes instead of awaiting it.</summary>
internal sealed class SyncOverAsyncRule : IRule
{
    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0006",
        Title = "Sync over async",
        Problem = "sync-over-async",
        Cost = RuleCost.Stacks,
        HeapAccess = HeapAccess.None,
        Description =
            "Reports thread-pool threads that block until a task completes, with Task.Wait, Task.Result or "
            + "GetAwaiter().GetResult(), instead of awaiting it. Each one is lost to the pool until its task completes, "
            + "and when the task needs a pool thread to complete, the pool starves. One finding per method that "
            + "blocks. A dedicated thread that blocks on a task, such as the main thread of a console app, is not "
            + "reported.",
        MessageFormat = CompositeFormat.Parse("{0} blocks on a task instead of awaiting it, on {1}."),
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        List<ThreadActivity> pool = context.ThreadPoolThreads();
        var blocking = pool
            .Where(a => a.WaitsForTask && a.Caller is not null)
            .GroupBy(a => ClrMapping.MethodName(a.Caller!), StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .ToList();
        if (blocking.Count == 0)
        {
            return new RuledOut(pool.Count == 0
                ? RuleSupport.NoThreadPoolThreads
                : string.Create(CultureInfo.InvariantCulture, $"None of the {pool.Count} thread-pool threads blocks on a task."));
        }

        List<Finding> findings = [];
        foreach (var group in blocking)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<string> stackIds = context.AddStacksOf(group.Select(a => a.Thread));
            int count = group.Count();
            findings.Add(context.CreateFinding(
                FindingRole.Cause,
                count > 1 ? Severity.High : Severity.Medium,
                Confidence.High,
                arguments:
                [
                    new MessageArgument { Text = group.Key, EvidenceId = stackIds[0] },
                    new MessageArgument
                    {
                        Text = (count, pool.Count) switch
                        {
                            (_, 1) => "the only thread-pool thread",
                            var (c, p) when c == p => string.Create(CultureInfo.InvariantCulture, $"all {p} thread-pool threads"),
                            var (c, p) => string.Create(CultureInfo.InvariantCulture, $"{c} of {p} thread-pool threads"),
                        },
                        EvidenceId = stackIds[0],
                    },
                ],
                subjects: [Subject.Method(group.Key)],
                evidenceIds: stackIds));
        }

        return new Detected(findings);
    }
}
