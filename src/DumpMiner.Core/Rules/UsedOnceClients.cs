// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>
/// HttpClient handlers made for each use that something still holds, such as the service provider that made them, a
/// factory, or finished work: each opened a connection of its own, used it for a moment, and has left it idle since. A
/// handler that is shared, or kept for a customer who comes back, uses its connection again.
/// </summary>
internal static class UsedOnceClients
{
    public static readonly CompositeFormat Message = CompositeFormat.Parse(
        "{0} HttpClient handlers in use each opened a connection of their own to {1}, used it for a moment and left it idle since: a handler made for each use, whose connection no other request reuses.");

    public static readonly CompositeFormat ChannelsMessage = CompositeFormat.Parse(
        "{0} GrpcChannel objects in use each opened a connection of their own to {1}, used it for a moment and left it idle since: a channel made for each use, whose connection no other call reuses.");

    // As many handlers to one origin as a program would not make for a few users or settings. Pools close the connections
    // that stay idle, a minute by default, so of handlers that are kept for long only the last ones still have one.
    private const int MinHandlers = 20;
    private const int MinWithIdle = 50;

    // A handler that ended its last request less than this many milliseconds before may well get another.
    private const long MinIdle = 1_000;

    // A connection has been idle for longer than this many times the time from its opening to its last use.
    private const int IdlePerUse = 2;

    // Of the handlers to an origin that were idle long enough to tell, this share, in percent, used theirs once.
    private const int MinPercent = 80;

    /// <summary>The findings on them, the origin with the most handlers first.</summary>
    /// <param name="context">The dump.</param>
    /// <param name="pools">All the connection pools.</param>
    /// <param name="groups">The pool managers of the handlers in use, by the origin, and whether they belong to gRPC channels.</param>
    /// <param name="stages">The last stages of the handlers.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public static IEnumerable<Finding> Find(
        RuleContext context, IReadOnlyList<HttpPool> pools, IEnumerable<(string Origin, bool OfChannels, HashSet<ulong> InUse)> groups, HttpStages stages, CancellationToken cancellationToken)
    {
        ILookup<ulong, HttpPool> byManager = pools.ToLookup(static p => p.Manager.Address);
        // The clock at the dump: no connection was opened or used later.
        long now = pools.Select(static p => ClrHttp.IdleTimes(p.Pool)?.LastUsed ?? 0).DefaultIfEmpty().Max();
        int withoutPool = stages.ByManager.Count(s => !byManager.Contains(s.Key) && s.Value.Exists(stage => context.Heap.IsLive(stage.Address)));
        List<Finding> findings = [];
        foreach ((string origin, bool ofChannels, HashSet<ulong> inUse) in groups.Where(static g => g.InUse.Count >= MinHandlers).OrderByDescending(static g => g.InUse.Count).ThenBy(static g => g.Origin, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Dictionary<ulong, long> once = [];
            int again = 0;
            foreach (ulong manager in inUse)
            {
                switch (UsedFor(context.Runtime.Heap, [.. byManager[manager]], now))
                {
                    case (true, var milliseconds): once.Add(manager, milliseconds); break;
                    case (false, _): again++; break;
                }
            }

            if (once.Count < MinHandlers || once.Count * 100L < (once.Count + again) * (long)MinPercent || once.Count + withoutPool < MinWithIdle)
            {
                continue;
            }

            foreach (ulong manager in WithKeyOfTheirOwn(context, origin, once.Keys, stages, cancellationToken))
            {
                once.Remove(manager);
            }

            if (once.Count >= MinHandlers && once.Count + withoutPool >= MinWithIdle)
            {
                findings.Add(Report(context, origin, ofChannels, once, inUse.Count, withoutPool, stages, cancellationToken));
            }
        }

        return findings;
    }

    // Whether a handler used its connections only right after it opened them, and for how long; null when it was used too
    // recently to tell, or doesn't say. The pool closes a connection that stays idle and is made again for the next
    // request, so a handler older than its pool has served requests before.
    private static (bool Once, long Milliseconds)? UsedFor(ClrHeap heap, HttpPool[] pools, long now)
    {
        long opened = long.MaxValue;
        long lastUsed = 0;
        foreach (HttpPool pool in pools)
        {
            if (ClrHttp.Use(pool.Pool) is ConnectionUse.None)
            {
                continue;
            }

            if (ClrHttp.IdleTimes(pool.Pool) is not var (first, last))
            {
                return null;
            }

            if (GenerationOf(pool.Manager) > GenerationOf(pool.Pool))
            {
                return (false, 0);
            }

            opened = Math.Min(opened, first);
            lastUsed = Math.Max(lastUsed, last);
        }

        long used = lastUsed - opened;
        long idle = now - lastUsed;
        return used < 0 || idle < MinIdle ? null : (used * IdlePerUse <= idle, used);

        int GenerationOf(ClrObject obj) => heap.GetSegmentByAddress(obj.Address)?.GetGeneration(obj.Address) switch
        {
            Generation.Generation0 => 0,
            Generation.Generation1 => 1,
            _ => 2,
        };
    }

    // A table that gives each customer a client of its own finds the client again when the customer comes back: that most
    // came once so far does not show that a client is made for each use.
    private static HashSet<ulong> WithKeyOfTheirOwn(RuleContext context, string origin, IEnumerable<ulong> managers, HttpStages stages, CancellationToken cancellationToken)
    {
        Dictionary<ulong, ulong> managerOf = managers
            .SelectMany(m => (stages.ByManager.GetValueOrDefault(m) ?? []).Select(s => (Stage: s.Address, Manager: m)))
            .ToDictionary(static s => s.Stage, static s => s.Manager);
        return
        [
            .. LostClients.InTables(context, managerOf.Keys.Select(stage => (origin, stage)), cancellationToken)
                .Where(static t => !ClrHttp.IsOfClientFactory(t.Table))
                .GroupBy(static t => t.Table.Address)
                .Where(static t => t.DistinctBy(static h => h.Entry).Count() >= MinHandlers)
                .SelectMany(static t => t)
                .Select(t => managerOf[t.Handler.Stage]),
        ];
    }

    private static Finding Report(
        RuleContext context, string origin, bool ofChannels, Dictionary<ulong, long> once, int inUse, int withoutPool, HttpStages stages, CancellationToken cancellationToken)
    {
        HeapGraph heap = context.Heap;
        string count = Count(once.Count);
        string many = ofChannels ? "GrpcChannel objects" : "HttpClient handlers";
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{count} of the {Count(inUse)} {many} in use with a connection pool to {origin} used their connection only right after they opened it",
            Name = "handlers-used-once",
            Value = once.Count,
            Unit = CounterUnit.Count,
            Objects = FirstObjects(context.Runtime.Heap, once.Keys),
        });
        long[] times = [.. once.Values.Order()];
        List<string> evidenceIds =
        [
            countId,
            context.AddEvidence(new CounterEvidence
            {
                Title = "Median time from the opening of such a connection to the end of its last request",
                Name = "median-connection-use",
                Value = times[times.Length / 2],
                Unit = CounterUnit.Milliseconds,
            }),
        ];
        if (withoutPool > 0)
        {
            evidenceIds.Add(context.AddEvidence(new CounterEvidence
            {
                Title = $"{Count(withoutPool)} more {(withoutPool == 1 ? "handler that was used is" : "handlers that were used are")} still referenced, without any connection left",
                Name = "handlers-without-connection",
                Value = withoutPool,
                Unit = CounterUnit.Count,
            }));
        }

        using var holders = new HeapHolders(heap, context.Dominators, cancellationToken);
        (RootChain? chain, ProgramPlace? place) = once.Keys
            .SelectMany(m => stages.ByManager.GetValueOrDefault(m) ?? [])
            .Where(s => heap.IsLive(s.Address))
            .Take(MaxSampled)
            .Select(s => holders.ChainTo(s.Address)).OfType<RootChain>()
            .Select(c => (Chain: (RootChain?)c, Place: ProgramPlace.On(heap, c)))
            .GroupBy(static c => c.Place).OrderByDescending(static g => g.Count()).ThenBy(static g => g.Key?.Name, StringComparer.Ordinal)
            .Select(static g => g.First())
            .FirstOrDefault();
        if (chain is not null)
        {
            evidenceIds.Add(context.AddEvidence(heap.DescribePath(chain.Root, chain.Path, $"How {chain.Root.Name} reaches one of the {many}")));
        }

        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            GivenStackGaps(Confidence.Medium, heap.UnscannedStacks),
            arguments: [new MessageArgument { Text = count, EvidenceId = countId }, new MessageArgument { Text = origin, EvidenceId = countId }],
            subjects: [Subject.Type(ofChannels ? ClrHttp.GrpcChannelType : ClrHttp.HttpClientType), .. place is null ? [] : new[] { place.Subject }],
            evidenceIds: [.. evidenceIds, .. StackGapEvidence(context, heap)],
            messageFormat: ofChannels ? ChannelsMessage : Message,
            doubt: DoubtGivenStackGaps("A client for each of many customers, each of whom has called only once so far, looks the same in one dump.", heap.UnscannedStacks));
    }

    // The handlers, at most, whose places in the program are looked up to name the one that holds the most.
    private const int MaxSampled = 20;
}
