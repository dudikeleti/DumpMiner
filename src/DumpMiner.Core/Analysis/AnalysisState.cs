// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// What completed rules have reported so far in one analysis, and the indexes they share. Dispose it to release the
/// dominator tree's memory-mapped arrays.
/// </summary>
internal sealed class AnalysisState : IDisposable
{
    // A failure to build an index is cached too, so every rule that needs it fails the same way, once.
    private readonly Lazy<ThreadStacks> _stacks;
    private readonly Lazy<LockTable> _locks;
    private readonly Lazy<CrashRecord> _crash;
    private readonly Lazy<IReadOnlyDictionary<ulong, DispatchedException>?> _dispatched;
    private readonly Lazy<HeapGraph> _heap;
    private readonly Lazy<HeapInstances> _instances;
    private readonly Lazy<HeapDominators> _dominators;
    private readonly Lazy<SynchronizationContexts> _synchronizationContexts;
    private readonly Dictionary<ulong, ExceptionEvidence> _exceptions = [];

    public AnalysisState(DumpSummary dump, ClrRuntime runtime, CancellationToken cancellationToken)
        : this(dump, runtime, () => new SynchronizationContexts(runtime, cancellationToken), cancellationToken)
    {
    }

    /// <summary>A test seam: <paramref name="synchronizationContexts"/> can create an index that reads less of the dump.</summary>
    internal AnalysisState(DumpSummary dump, ClrRuntime runtime, Func<SynchronizationContexts> synchronizationContexts, CancellationToken cancellationToken)
    {
        Dump = dump;
        HeapState = HeapState.Of(dump);
        Runtime = runtime;
        _stacks = new(() => new ThreadStacks(runtime, cancellationToken), LazyThreadSafetyMode.None);
        _locks = new(() => new LockTable(runtime, _stacks.Value.Activities, cancellationToken), LazyThreadSafetyMode.None);
        _crash = new(() => CrashRecord.Read(dump.Path), LazyThreadSafetyMode.None);
        _dispatched = new(() => ExceptionTracker.TryRead(runtime), LazyThreadSafetyMode.None);
        _heap = new(() => new HeapGraph(runtime, cancellationToken), LazyThreadSafetyMode.None);
        _instances = new(() => new HeapInstances(runtime.Heap, cancellationToken), LazyThreadSafetyMode.None);
        _dominators = new(() => HeapDominators.Compute(_heap.Value, cancellationToken), LazyThreadSafetyMode.None);
        _synchronizationContexts = new(synchronizationContexts, LazyThreadSafetyMode.None);
    }

    public DumpSummary Dump { get; }

    public HeapState HeapState { get; }

    public ClrRuntime Runtime { get; }

    public ThreadStacks Stacks => _stacks.Value;

    public LockTable Locks => _locks.Value;

    public CrashRecord Crash => _crash.Value;

    public IReadOnlyDictionary<ulong, DispatchedException>? Dispatched => _dispatched.Value;

    /// <summary>
    /// The exception a live thread is throwing, as one evidence instance however many rules cite it: the one the runtime
    /// marked unhandled, else the thread's last thrown exception, which a handler that ran after the mark may have replaced.
    /// </summary>
    public ExceptionEvidence? ExceptionOf(ClrThread thread)
    {
        if (_exceptions.TryGetValue(thread.Address, out ExceptionEvidence? evidence))
        {
            return evidence;
        }

        ClrException? marked = Dispatched?.GetValueOrDefault(thread.Address) is { Unhandled: true, Object: not 0 and var address } &&
            Runtime.Heap.GetObject(address) is { IsValid: true, IsException: true } thrown
            ? thrown.AsException()
            : null;
        if ((marked ?? thread.CurrentException) is not { } exception)
        {
            return null;
        }

        ExceptionDetail detail = ClrMapping.Exception(exception);
        ThreadRef threadRef = ClrMapping.Thread(thread);
        evidence = new ExceptionEvidence
        {
            Title = string.Create(CultureInfo.InvariantCulture, $"{detail.Type} on thread {threadRef.ManagedThreadId}"),
            Thread = threadRef,
            Exception = detail,
        };
        _exceptions.Add(thread.Address, evidence);
        return evidence;
    }

    public HeapGraph Heap => _heap.Value;

    public HeapInstances Instances => _instances.Value;

    public HeapDominators Dominators => _dominators.Value;

    public SynchronizationContexts SynchronizationContexts => _synchronizationContexts.Value;

    public List<Finding> Findings { get; } = [];

    public List<CausalLink> Links { get; } = [];

    public OrderedDictionary<string, Evidence> Evidence { get; } = new(StringComparer.Ordinal);

    public Dictionary<Evidence, string> EvidenceIds { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>Adds a completed rule's evidence and findings, whose IDs were issued in sequence from these lists.</summary>
    public void Commit(RuleContext context, IReadOnlyList<CausalLink> links)
    {
        foreach ((string id, Evidence evidence) in context.AddedEvidence)
        {
            Evidence.Add(id, evidence);
            EvidenceIds.Add(evidence, id);
        }

        Findings.AddRange(context.CreatedFindings);
        Links.AddRange(links);
    }

    public void Dispose()
    {
        if (_dominators.IsValueCreated)
        {
            _dominators.Value.Dispose();
        }
    }
}
