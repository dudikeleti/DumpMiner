// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>DM0001: a thread was throwing a managed exception when the dump was taken.</summary>
internal sealed class ExceptionInFlightRule : IRule
{
    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0001",
        Title = "Exception in flight",
        Problem = "exception-in-flight",
        Cost = RuleCost.Stacks,
        Description =
            "Reports managed exceptions that a thread was throwing when the dump was taken. In a crash dump this is "
            + "usually the exception that ended the process. In a dump taken while the process was running, the "
            + "exception may still have been caught, so the finding has medium confidence.",
        MessageFormat = CompositeFormat.Parse("Thread {0} was throwing {1} in {2} when the dump was taken."),
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        List<Finding> findings = [];
        int checkedThreads = 0;
        foreach (ClrThread thread in context.Runtime.Threads)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!thread.IsAlive)
            {
                continue;
            }

            checkedThreads++;
            if (thread.CurrentException is not { } exception)
            {
                continue;
            }

            ExceptionDetail detail = ClrMapping.Exception(exception);
            ThreadRef threadRef = ClrMapping.Thread(thread);
            string threadId = threadRef.ManagedThreadId.ToString(CultureInfo.InvariantCulture);
            string exceptionId = context.AddEvidence(new ExceptionEvidence
            {
                Title = $"{detail.Type} on thread {threadId}",
                Thread = threadRef,
                Exception = detail,
            });
            string? stackId = context.Stacks.GroupOf(thread) is { } group ? context.AddEvidence(group) : null;
            Subject? thrower = detail.Frames.FirstOrDefault(f => f.Kind == FrameKind.Managed) is { } frame ? Subject.Method(frame.Name) : null;

            findings.Add(context.CreateFinding(
                FindingRole.Cause,
                Severity.High,
                Confidence.Medium,
                arguments:
                [
                    new MessageArgument { Text = threadId, EvidenceId = stackId ?? exceptionId },
                    new MessageArgument { Text = detail.Type, EvidenceId = exceptionId },
                    new MessageArgument { Text = thrower?.Id ?? "unknown code", EvidenceId = exceptionId },
                ],
                subjects: thrower is null
                    ? [Subject.Thread(threadRef.ManagedThreadId), Subject.Type(detail.Type)]
                    : [Subject.Thread(threadRef.ManagedThreadId), Subject.Type(detail.Type), thrower],
                evidenceIds: stackId is null ? [exceptionId] : [exceptionId, stackId]));
        }

        return findings.Count > 0
            ? new Detected(findings)
            : new RuledOut(string.Create(CultureInfo.InvariantCulture, $"None of the {checkedThreads} live managed threads was throwing an exception."));
    }
}
