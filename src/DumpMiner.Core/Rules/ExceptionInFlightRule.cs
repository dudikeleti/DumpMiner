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
        HeapAccess = HeapAccess.None,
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
        List<ClrThread> endedByFatalError = [];
        foreach (ClrThread thread in context.Runtime.Threads)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!thread.IsAlive)
            {
                continue;
            }

            checkedThreads++;
            if (context.ExceptionOf(thread) is not { } exception)
            {
                continue;
            }

            // The runtime's own exception for a stack overflow, a fail-fast or a native crash was never thrown: DM0013 reports the error.
            if (context.EndedByFatalError(thread))
            {
                endedByFatalError.Add(thread);
                continue;
            }

            ExceptionDetail detail = exception.Exception;
            string exceptionId = context.AddEvidence(exception);
            string? stackId = context.AddStackOf(thread);
            Subject? thrower = RuleSupport.ThrowingFrame(detail) is { } frame ? Subject.Method(frame.Name) : null;

            findings.Add(context.CreateFinding(
                FindingRole.Cause,
                Severity.High,
                Confidence.Medium,
                arguments:
                [
                    new MessageArgument { Text = RuleSupport.Id(thread), EvidenceId = stackId ?? exceptionId },
                    new MessageArgument { Text = detail.Type, EvidenceId = exceptionId },
                    new MessageArgument { Text = thrower?.Id ?? "unknown code", EvidenceId = exceptionId },
                ],
                subjects: thrower is null
                    ? [Subject.Thread(thread.ManagedThreadId), Subject.Type(detail.Type)]
                    : [Subject.Thread(thread.ManagedThreadId), Subject.Type(detail.Type), thrower],
                evidenceIds: stackId is null ? [exceptionId] : [exceptionId, stackId],
                doubt: "One dump cannot show whether the exception was about to be caught."));
        }

        return findings.Count > 0 ? new Detected(findings)
            : endedByFatalError.Count > 0 ? new RuledOut(string.Create(CultureInfo.InvariantCulture, $"None of the {checkedThreads} live managed threads was throwing an exception that code threw: {RuntimesOwn(endedByFatalError)} the runtime's own, made for the fatal error that ended the process."))
            : new RuledOut(string.Create(CultureInfo.InvariantCulture, $"None of the {checkedThreads} live managed threads was throwing an exception."));
    }

    private static string RuntimesOwn(List<ClrThread> threads) => threads is [var only]
        ? $"the exception that thread {RuleSupport.Id(only)} holds is"
        : $"the exceptions that threads {RuleSupport.List([.. threads.Select(RuleSupport.Id)])} hold are";
}
