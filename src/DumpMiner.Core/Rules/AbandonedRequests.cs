// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>
/// Web requests that go on in a loop, such as one that sends an event now and then, although their clients have gone: the
/// loop never looks at the request's cancellation, so it keeps the request and all that belongs to it.
/// </summary>
internal static class AbandonedRequests
{
    public static readonly CompositeFormat Message = CompositeFormat.Parse(
        "{0} web requests whose clients have gone are still served by {1}, which awaits {2} in a loop and doesn't end when the request is aborted.");

    // Clients leave all the time, and their requests end at the next look at the cancellation: so many at once don't.
    public const int MinRequests = 50;

    /// <summary>The findings on them, the method with the most requests first.</summary>
    /// <param name="context">The dump.</param>
    /// <param name="requests">The requests.</param>
    /// <param name="gapIds">Evidence that stacks are missing.</param>
    public static IEnumerable<Finding> Find(RuleContext context, IReadOnlyList<AbandonedRequest> requests, string[] gapIds) =>
        requests.GroupBy(static r => (r.Method, r.IsDelay))
            .Select(static g => (g.Key.Method, g.Key.IsDelay, Requests: g.DistinctBy(static r => r.Request.Address).ToArray()))
            .Where(static g => g.Requests.Length >= MinRequests)
            .OrderByDescending(static g => g.Requests.Length).ThenBy(static g => g.Method, StringComparer.Ordinal)
            .Select(g => Report(context, g.Method, g.IsDelay, g.Requests, gapIds));

    private static Finding Report(RuleContext context, string method, bool isDelay, AbandonedRequest[] requests, string[] gapIds)
    {
        string count = Count(requests.Length);
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{count} requests that {method} still serves, though the web server has seen their connections close",
            Name = "requests-without-client",
            Value = requests.Length,
            Unit = CounterUnit.Count,
            Objects = FirstObjects(context.Runtime.Heap, requests.Select(static r => r.Request.Address)),
        });
        string callsId = context.AddEvidence(new CounterEvidence
        {
            Title = $"Running calls of {method} for them",
            Name = "calls-without-client",
            Value = requests.DistinctBy(static r => r.Call.Address).Count(),
            Unit = CounterUnit.Count,
            Objects = FirstObjects(context.Runtime.Heap, requests.Select(static r => r.Call.Address).Distinct()),
        });
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            GivenStackGaps(Confidence.Medium, context.Heap.UnscannedStacks),
            arguments:
            [
                new MessageArgument { Text = count, EvidenceId = countId },
                new MessageArgument { Text = method, EvidenceId = callsId },
                new MessageArgument { Text = isDelay ? "a delay" : "a periodic timer", EvidenceId = callsId },
            ],
            subjects: [Subject.Method(method)],
            evidenceIds: [countId, callsId, .. gapIds],
            messageFormat: Message,
            doubt: DoubtGivenStackGaps("One dump cannot show whether the loops end soon by themselves.", context.Heap.UnscannedStacks));
    }
}
