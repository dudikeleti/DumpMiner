// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>
/// The connections of an HTTP handler to one origin, as many as it allows, when each serves a response that no async call,
/// thread or timer which can still run reads or disposes, and requests of the program wait for one. A connection goes back
/// to its handler once its response is read to the end or disposed.
/// </summary>
internal sealed class HeldConnections : BlockedResource
{
    private const string Rest = "awaits a connection to {2}, but {3} which no async call, thread or timer that can still run reads or disposes.";

    public static readonly CompositeFormat Calls = CompositeFormat.Parse("{0} of {1} may wait forever: each " + Rest);
    public static readonly CompositeFormat OneCall = CompositeFormat.Parse("{0} of {1} may wait forever: it " + Rest);
    public static readonly CompositeFormat TimedCalls = CompositeFormat.Parse("{0} of {1} wait until they time out: each " + Rest);
    public static readonly CompositeFormat OneTimedCall = CompositeFormat.Parse("{0} of {1} waits until it times out: it " + Rest);

    // Of how many connections of a pool the rule looks for the place in the program that keeps the response.
    private const int MaxPaths = 20;

    private HeldConnections(HttpPool pool, int count, IReadOnlyList<ulong> connections, IReadOnlyList<(ClrObject Task, AsyncHangRule.WaitChain Chain)> waits, bool timed)
    {
        Pool = pool;
        Count = count;
        Connections = connections;
        Waits = waits;
        IsTimed = timed;
        Waiting = new HashSet<ulong>([.. waits.SelectMany(static w => w.Chain.Objects), .. waits.Select(static w => w.Task.Address)]);
    }

    public HttpPool Pool { get; }

    /// <summary>The waits for a connection that calls of the program wait for, each with what waits for it.</summary>
    public IReadOnlyList<(ClrObject Task, AsyncHangRule.WaitChain Chain)> Waits { get; }

    public override IReadOnlySet<ulong> Waiting { get; }

    // How many connections the pool has, which is as many as it may have.
    private int Count { get; }

    // Those of them that something still references: the others give up their place when they are finalized.
    private IReadOnlyList<ulong> Connections { get; }

    // Whether each request gives up after a time, as HttpClient.Timeout sets.
    private bool IsTimed { get; }

    /// <summary>The pools whose connections nothing gives back.</summary>
    /// <param name="context">The dump.</param>
    /// <param name="waits">What waits for each task of a completion source that code which can still run reaches.</param>
    /// <param name="cannotRun">Objects that wait forever for something else.</param>
    /// <param name="quietStacks">The stacks of threads that run no code of the program, or sleep for good.</param>
    /// <param name="references">Who references each object of the heap.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public static List<HeldConnections> Find(
        RuleContext context, IReadOnlyDictionary<ulong, (ClrObject Task, AsyncHangRule.WaitChain Chain)> waits, IReadOnlySet<ulong> cannotRun, Func<HashSet<string>> quietStacks, Func<HeapHolders> references, CancellationToken cancellationToken)
    {
        if (!waits.Values.Any(static w => ClrHttp.IsWaitForConnection(w.Task)))
        {
            return [];
        }

        List<HeldConnections> held = [];
        foreach (HttpPool pool in ClrHttp.Pools(context.Instances).Pools)
        {
            if (ClrHttp.AllTaken(pool.Pool) is not { } count)
            {
                continue;
            }

            (ClrObject, AsyncHangRule.WaitChain)[] waiting = [.. ClrHttp.WaitsForConnection(pool.Pool).Where(waits.ContainsKey).Select(w => waits[w])];
            if (waiting.Length > 0)
            {
                ulong[] connections =
                [
                    .. references().ReferrersOf(pool.Pool.Address).Select(static r => r.Object).Distinct()
                        .Where(o => context.Runtime.Heap.GetObject(o).Type?.DisplayName == ClrHttp.ConnectionType).Order(),
                ];
                held.Add(new HeldConnections(pool, count, connections, waiting, waiting.All(w => ClrHttp.TimesOut(context.Runtime.Heap, w.Item2.Objects))));
            }
        }

        if (held.Count > 0)
        {
            Search(context, references(), [.. held.Select(static h => (h, h.Connections))], cannotRun, quietStacks, cancellationToken);
        }

        return [.. held.Where(static h => !h.IsServed)];
    }

    /// <summary>The calls of each method that wait for a connection to one origin, the method with the most calls first.</summary>
    public static List<HeldConnectionCalls> Groups(IEnumerable<HeldConnections> held) =>
        [
            .. held
                .SelectMany(static h => h.Waits.SelectMany(w => w.Chain.Calls.Select(call => (Call: call, w.Task, Held: h))))
                .GroupBy(static c => (c.Call.Method, c.Held))
                .Select(static g => new HeldConnectionCalls(g.Key.Method, g.Key.Held, [.. g.DistinctBy(static c => c.Call.Address).Select(static c => (c.Call, c.Task))]))
                .OrderByDescending(static g => g.Calls.Count)
                .ThenBy(static g => g.Method, StringComparer.Ordinal)
                .ThenBy(static g => g.Held.Pool.Origin, StringComparer.Ordinal),
        ];

    /// <summary>
    /// The finding on calls of one method that wait for a connection to one origin, with medium confidence: code that has
    /// not run yet may dispose the responses. The evidence is the calls, the connections, and what keeps one of them.
    /// </summary>
    public static Finding Report(RuleContext context, HeldConnectionCalls group, HeapHolders holders, string[] caveatIds)
    {
        HeldConnections held = group.Held;
        bool one = group.Calls.Count == 1;
        string count = RuleSupport.Count(group.Calls.Count, "call", "calls");
        string countId = context.AddEvidence(AsyncHangRule.Calls(
            context, group.Method, group.Calls, $"{count} of {group.Method} that {(one ? "awaits" : "await")} a connection to {held.Pool.Origin}"));

        int dropped = held.Count - held.Connections.Count;
        string connections = held.Count == 1
            ? "the only connection that the handler allows is held by a response"
            : string.Create(CultureInfo.InvariantCulture, $"all {held.Count} connections that the handler allows are held by responses");
        string heldId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{RuleSupport.Count(held.Count, "connection", "connections")} to {held.Pool.Origin}, the most that the handler allows, {(held.Count == 1 ? "serves a response" : "serve responses")} which no async call, thread or timer that can still run reads or disposes"
                + (dropped > 0 ? $"; {Count(dropped)} of them only until a garbage collection, since nothing references {(dropped == 1 ? "its response" : "their responses")}" : string.Empty),
            Name = "held-connections",
            Value = held.Count,
            Unit = CounterUnit.Count,
            Objects = FirstObjects(context.Runtime.Heap, held.Connections),
        });

        // The pool also leads to a connection, by the request that got it, but it is the response that keeps the connection.
        (RootChain Chain, ProgramPlace? Place)[] kept =
        [
            .. held.Connections.Take(MaxPaths)
                .Select(c => holders.ChainTo(c, around: ClrHttp.PoolType))
                .OfType<RootChain>()
                .Where(c => !c.Path.Contains(held.Pool.Pool.Address))
                .Select(c => (c, ProgramPlace.On(context.Heap, c))),
        ];
        (RootChain Chain, ProgramPlace? Place)? first = kept.GroupBy(static k => k.Place).OrderByDescending(static g => g.Key is not null).ThenByDescending(static g => g.Count()).FirstOrDefault()?.First();
        string? pathId = first is var (chain, _) ? context.AddEvidence(context.Heap.DescribePath(chain.Root, chain.Path, "What keeps one of the connections, through its response")) : null;
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.High,
            GivenStackGaps(Confidence.Medium, context.Heap.UnscannedThreads.Count),
            arguments:
            [
                new MessageArgument { Text = count, EvidenceId = countId },
                new MessageArgument { Text = group.Method, EvidenceId = countId },
                new MessageArgument { Text = held.Pool.Origin, EvidenceId = heldId },
                new MessageArgument { Text = connections, EvidenceId = heldId },
            ],
            subjects: [.. new[] { Subject.Method(group.Method), first?.Place?.Subject }.OfType<Subject>().Distinct()],
            evidenceIds: [countId, heldId, .. new[] { pathId }.OfType<string>(), .. caveatIds],
            messageFormat: (one, held.IsTimed) switch
            {
                (true, false) => OneCall,
                (true, true) => OneTimedCall,
                (false, false) => Calls,
                (false, true) => TimedCalls,
            },
            doubt: DoubtGivenStackGaps(
                "Code that did not run when the dump was taken may still read or dispose the responses, such as the handler of an event or of a later request; the dump cannot show such code.",
                context.Heap.UnscannedThreads.Count));
    }
}

/// <summary>The calls of one method that wait for a connection of one pool, each with the task it waits for.</summary>
internal sealed record HeldConnectionCalls(string Method, HeldConnections Held, IReadOnlyList<(AsyncHangRule.Call Call, ClrObject Task)> Calls);
