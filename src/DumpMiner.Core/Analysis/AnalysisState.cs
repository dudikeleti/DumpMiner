// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Code;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// What completed rules have reported so far in one analysis, and the indexes they share. Dispose it to release the
/// dominator tree's memory-mapped arrays, unless they are an engine's (<see cref="AnalysisState(DumpSummary, ClrRuntime, HeapMeasurements, CancellationToken)"/>).
/// </summary>
internal sealed class AnalysisState : IDisposable
{
    // A failure to build an index is cached too, so every rule that needs it fails the same way, once.
    private readonly Lazy<ThreadStacks> _stacks;
    private readonly Lazy<LockTable> _locks;
    private readonly Lazy<ThreadWaits> _waits;
    private readonly Lazy<CrashRecord> _crash;
    private readonly Lazy<IReadOnlyDictionary<ulong, DispatchedException>?> _dispatched;
    private readonly Lazy<IReadOnlyList<FatalError>> _fatalErrors;
    private readonly Lazy<HeapGraph> _heap;
    private readonly Lazy<HeapInstances> _instances;
    private readonly Lazy<HeapState> _walkedHeapState;
    private readonly Lazy<RuntimeAsyncCalls> _runtimeAsync;
    private readonly Lazy<ValueTaskWaits> _valueTaskWaits;
    private readonly Lazy<HeapDominators> _dominators;
    private readonly Lazy<IReadOnlyDictionary<ulong, ClrObject>> _threadObjects;
    private readonly Lazy<SynchronizationContexts> _synchronizationContexts;
    private readonly Lazy<ThreadTraces> _traces;
    private readonly Lazy<(MemoryReport Report, IReadOnlyList<NativeBlock>? Unclaimed)> _memory;
    private readonly Lazy<DumpMemoryMap?> _memoryMap;
    private readonly Lazy<string?> _lostOfRuntime;
    private readonly Lazy<string?> _lostOfWaits;
    private readonly Dictionary<ulong, ExceptionEvidence> _exceptions = [];
    private readonly HeapMeasurements? _shared;
    private SourceLines? _sources;
    private FaultingValues? _faultingValues;

    public AnalysisState(DumpSummary dump, ClrRuntime runtime, CancellationToken cancellationToken)
        : this(dump, runtime, synchronizationContexts: null, cancellationToken)
    {
    }

    /// <summary>
    /// An analysis that takes the marked heap and its dominators from <paramref name="heap"/>, which keeps them for the
    /// requests that follow, and builds them there if no request has.
    /// </summary>
    public AnalysisState(DumpSummary dump, ClrRuntime runtime, HeapMeasurements heap, CancellationToken cancellationToken)
        : this(dump, runtime, synchronizationContexts: null, cancellationToken, shared: heap)
    {
    }

    /// <summary>
    /// A test seam: <paramref name="synchronizationContexts"/> can create an index that reads less of the dump, and
    /// <paramref name="traces"/> can supply activities without reading the dump.
    /// </summary>
    internal AnalysisState(DumpSummary dump, ClrRuntime runtime, Func<SynchronizationContexts>? synchronizationContexts, CancellationToken cancellationToken, Func<ThreadTraces>? traces = null, HeapMeasurements? shared = null)
    {
        _shared = shared;
        Dump = dump;
        HeapState = HeapState.Of(dump);
        Runtime = runtime;
        _stacks = new(() => new ThreadStacks(runtime, Session?.Dac, cancellationToken, hasHeap: HeapState.Walkable == true), LazyThreadSafetyMode.None);
        _locks = new(() => new LockTable(runtime, Session?.Dac, _stacks.Value.Activities, cancellationToken), LazyThreadSafetyMode.None);
        _crash = new(() => CrashRecord.Read(dump.Path), LazyThreadSafetyMode.None);
        _dispatched = new(() => ExceptionTracker.TryRead(runtime), LazyThreadSafetyMode.None);
        _fatalErrors = new(() => Analysis.FatalErrors.Find(Crash, Stacks, ExceptionOf, cancellationToken, new CrashSite(Session, HeapState)), LazyThreadSafetyMode.None);
        _heap = new(() => shared?.Heap(cancellationToken) ?? new HeapGraph(runtime, cancellationToken, session: Session), LazyThreadSafetyMode.None);
        _instances = new(() => new HeapInstances(runtime.Heap, pastFailures: true, cancellationToken), LazyThreadSafetyMode.None);
        _walkedHeapState = new(
            () => Session is not null && HeapState.Walkable == true ? HeapState with { Damage = HeapDamage.Of(runtime.Heap, Instances, HeapDamage.StacksLost(runtime, Session.Dac), () => Heap) } : HeapState,
            LazyThreadSafetyMode.None);
        _runtimeAsync = new(() => new RuntimeAsyncCalls(runtime, Session), LazyThreadSafetyMode.None);
        _valueTaskWaits = new(
            () => new ValueTaskWaits(Instances.Of(InstanceKind.Task).Where(task => Heap.IsLive(task.Address)), RuntimeAsync, cancellationToken),
            LazyThreadSafetyMode.None);
        _dominators = new(() => shared?.Dominators(cancellationToken) ?? HeapDominators.Compute(_heap.Value, cancellationToken), LazyThreadSafetyMode.None);
        _threadObjects = new(() => ThreadObjects.Read(runtime, runtime.EnumerateHandles(), onlyRunning: true, cancellationToken), LazyThreadSafetyMode.None);
        _synchronizationContexts = new(
            synchronizationContexts ?? (() => new SynchronizationContexts(runtime, _threadObjects.Value, SynchronizationContexts.Waiters, cancellationToken)),
            LazyThreadSafetyMode.None);
        _waits = new(
            () => new ThreadWaits(runtime, Session, _stacks.Value.Activities, _locks.Value, () => _synchronizationContexts.Value, () => _threadObjects.Value, cancellationToken),
            LazyThreadSafetyMode.None);
        _traces = new(traces ?? (() => ThreadTraces.Read(runtime, () => _threadObjects.Value, cancellationToken)), LazyThreadSafetyMode.None);

        _memoryMap = new(() => DumpMemoryMap.Read(dump.Path), LazyThreadSafetyMode.None);
        _lostOfRuntime = new(LostOfRuntime, LazyThreadSafetyMode.None);
        _lostOfWaits = new(LostOfWaits, LazyThreadSafetyMode.None);

        // Rules read sizes only, so free space between objects, which takes a heap walk, is left unmeasured.
        _memory = new(() => MemoryComposition.Measure(dump, MemoryMap, runtime.DataTarget, runtime, Session?.Dac, new MemoryOptions { MeasureFreeSpace = false }, cancellationToken), LazyThreadSafetyMode.None);
    }

    public DumpSummary Dump { get; }

    /// <summary>The dump's memory map, null when the file has none: as the caller read it, or read when a rule needs it.</summary>
    internal DumpMemoryMap? MemoryMap { get => _memoryMap.Value; init => _memoryMap = new(value); }

    /// <summary>The open dump, for what a rule reads through it, such as a method's IL; null where a test builds the state from a runtime alone.</summary>
    internal DumpSession? Session { get; init; }

    /// <summary>The most a rule of this analysis may cost; a rule of a lower cost reads the marked heap only when this allows it.</summary>
    internal RuleCost MaxCost { get; init; } = RuleCost.Heap;

    public HeapState HeapState { get; }

    /// <summary>
    /// The heap state as <paramref name="rule"/> has to take it: for a rule that walks the heap, with what a walk finds lost, and
    /// for a cheaper one without it, since that takes a walk.
    /// </summary>
    public HeapState HeapStateFor(RuleDescriptor rule) => rule.Cost == RuleCost.Heap ? _walkedHeapState.Value : HeapState;

    /// <summary>Why <paramref name="rule"/>, which found nothing, cannot rule its problem out, with a clause that fits after "because"; null when it can.</summary>
    /// <param name="rule">The rule.</param>
    /// <param name="restsOnObjects">
    /// <see cref="RuledOut.RestsOnObjects"/>. The heap is then walked for a cheaper rule too, when the analysis allows it.
    /// </param>
    public (OutcomeReason Code, string Why)? Shortfall(RuleDescriptor rule, bool restsOnObjects = false)
    {
        HeapState heap = restsOnObjects && MaxCost == RuleCost.Heap ? _walkedHeapState.Value : HeapStateFor(rule);
        return heap.Shortfall(rule.HeapAccess) is { } code ? (code, heap.Explain(code))
            : heap.Damage is { } damage ? (OutcomeReason.DumpDamaged, damage.ToString())
            : Session is not null && (_lostOfRuntime.Value ?? (rule.ReadsWaits ? _lostOfWaits.Value : null)) is { } lost
                ? (OutcomeReason.DumpDamaged, $"the dump is damaged: {lost}")
            : FilesOfNames(rule) is { Length: > 0 } files
                ? (OutcomeReason.ImageNotFound, $"neither the dump nor this machine has the code of {RuleSupport.List(files)}, so a check that looks for a type or a method by its name can miss {(files.Length == 1 ? "those of that file" : "those of these files")}")
            : null;
    }

    // The missing files that would name types and methods that a rule looks for, among those of the objects and on the
    // stacks. Without the fields of its types, no rule can go without any other file either.
    private string[] FilesOfNames(RuleDescriptor rule) => Session is null ? [] :
    [
        .. (rule.Cost == RuleCost.Heap && HeapState.Walkable == true ? Stacks.FilesOfNames.Union(Instances.FilesOfNames, StringComparer.OrdinalIgnoreCase) : Stacks.FilesOfNames)
            .Where(f => Session.LacksFields || KnownLibraries.Has(rule, f)).Order(StringComparer.OrdinalIgnoreCase),
    ];

    // What every rule reads: the threads, the methods on their stacks, the names of types and methods, and the fields of the
    // runtime library's objects.
    private string? LostOfRuntime() => BasicTypeTable.LacksLibrary(Runtime)
        ? "it lacks the runtime's record of its own library, so the fields of that library's objects, such as locks, cannot be read"
        : Stacks switch
        {
            { LostExceptions: > 0 and var threads } => string.Create(CultureInfo.InvariantCulture, $"the last exception of {threads:N0} {(threads == 1 ? "thread" : "threads")} cannot be read"),
            { LostThreads: > 0 } when Runtime.Threads.IsEmpty => "it lacks the runtime's list of its managed threads",
            { LostThreads: 1 } => "it lacks 1 of the managed threads that the runtime counts",
            { LostThreads: > 1 and var threads } => string.Create(CultureInfo.InvariantCulture, $"it lacks {threads:N0} of the managed threads that the runtime counts"),
            { LostStacks: > 0 and var stacks } => string.Create(CultureInfo.InvariantCulture, $"some or all of the methods that {stacks:N0} {(stacks == 1 ? "thread runs" : "threads run")} cannot be found"),
            _ when FieldRecords.LostModules(Runtime) is > 0 and var modules => string.Create(CultureInfo.InvariantCulture, $"it lacks the runtime's record of {modules:N0} of its modules, so types and methods that checks look for by name have none"),
            // A dump without the heap, such as a minidump, does not have all lists of the runtime.
            _ when HeapState.Walkable == true && DacProcess.LacksLoaderHeaps(Runtime) => "it lacks a part of the runtime's lists of its types and stubs, so some of the methods that delegates call cannot be found",
            _ when HeapState.Walkable == true && Runtime.CoreLibrary is { } library && FieldRecords.LacksTypes(library) => "it lacks the runtime's record of some of the types of its own library, which checks look for by name",
            _ => null,
        };

    // What threads wait for, which some rules read. A dump without the heap, such as a minidump, has the locks of no thread.
    private string? LostOfWaits() => HeapState.Walkable != true ? null
        : Locks.MissesWaits(Stacks) ? string.Create(CultureInfo.InvariantCulture, $"the lock that {Locks.LostLocks:N0} {(Locks.LostLocks == 1 ? "thread waits" : "threads wait")} for cannot be read")
        : Waits.LostWaits is > 0 and var waits ? string.Create(CultureInfo.InvariantCulture, $"what {waits:N0} {(waits == 1 ? "thread waits" : "threads wait")} for cannot be read")
        : null;

    public ClrRuntime Runtime { get; }

    public ThreadStacks Stacks => _stacks.Value;

    public LockTable Locks => _locks.Value;

    public ThreadWaits Waits => _waits.Value;

    /// <summary>What the dump records of a crash: as the dump's file says, or, in a test, as the test says.</summary>
    public CrashRecord Crash { get => _crash.Value; internal init => _crash = new(value); }

    public IReadOnlyDictionary<ulong, DispatchedException>? Dispatched => _dispatched.Value;

    /// <summary>The threads on which the runtime ended the process without an exception that code threw; in a test, as the test says.</summary>
    public IReadOnlyList<FatalError> FatalErrors { get => _fatalErrors.Value; internal init => _fatalErrors = new(value); }

    /// <summary>
    /// The exception a live thread is throwing, as one evidence instance however many rules cite it: the one the runtime
    /// marked unhandled, else the thread's last thrown exception, which a handler that ran after the mark may have replaced.
    /// It says where the thread caught the exception, or which finally block it runs before that, when the dump shows it.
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
        if ((marked ?? thread.LastThrown) is not { } exception)
        {
            return null;
        }

        ExceptionDetail detail = Describe(exception, thread);
        ThreadRef threadRef = ClrMapping.Thread(thread);
        (CaughtBy? caughtBy, FinallyRun? runsFinally, string? handlerFile) = Session is { } session ? CaughtExceptions.Find(session, Dispatched, thread, detail, Sources(session)) : default;
        evidence = new ExceptionEvidence
        {
            Title = string.Create(CultureInfo.InvariantCulture, $"{detail.Type} on thread {threadRef.ManagedThreadId}"),
            Thread = threadRef,
            Exception = detail,
            CaughtBy = caughtBy,
            RunsFinally = runsFinally,
            HandlerFile = handlerFile,
        };
        _exceptions.Add(thread.Address, evidence);
        return evidence;
    }

    /// <summary>An exception as evidence shows it, with what was null or zero where it was thrown.</summary>
    /// <param name="exception">The exception.</param>
    /// <param name="thread">The thread that is throwing it; null when none is.</param>
    public ExceptionDetail Describe(ClrException exception, ClrThread? thread) =>
        ClrMapping.Exception(exception, Session?.Dac, Session is { } session ? e => (_faultingValues ??= new FaultingValues(session, Runtime, Sources(session))).Of(e, thread) : null);

    /// <summary>Where on the heap the null or the zero of an exception came from; null when it is no field of an object and no element, or the dump does not show which.</summary>
    public MissingPlace? PlaceOf(FaultingValue value) => _faultingValues?.PlaceOf(value);

    /// <summary>The file with the code that would show what was null or zero for an exception, when neither the dump nor this machine has it; null otherwise.</summary>
    public string? MissingFileOf(ExceptionDetail exception) => exception is { FaultingValue: null, Address: { } address } ? _faultingValues?.MissingFileOf(address) : null;

    /// <summary>The type of the error in DumpMiner that ended the search for what was null or zero for an exception; null when none did.</summary>
    public string? SearchErrorOf(ExceptionDetail exception) => exception is { FaultingValue: null, Address: { } address } ? _faultingValues?.ErrorOf(address) : null;

    /// <summary>The field that the null or the zero of an exception came from, or the method that returned it; null for any other place.</summary>
    public MissingOrigin? OriginOf(FaultingValue value) => _faultingValues?.OriginOf(value);

    /// <summary>What the code of the dump does with a member that <see cref="OriginOf"/> gave; null when that cannot be read.</summary>
    /// <param name="member">The member.</param>
    /// <param name="top">The most places listed of each kind.</param>
    /// <param name="except">The code that failed already, whose uses are not told again.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public MemberUsage? UsagesOf(CodeMember member, int top, IReadOnlyList<CodePart> except, CancellationToken cancellationToken) => _faultingValues?.UsagesOf(member, top, except, cancellationToken);

    private SourceLines Sources(DumpSession session) => _sources ??= new SourceLines(session);

    public HeapGraph Heap { get => _heap.Value; internal init => _heap = new(value); }

    public HeapInstances Instances { get => _instances.Value; internal init => _instances = new(value); }

    /// <summary>Reads the calls that .NET 11's runtime async runs.</summary>
    public RuntimeAsyncCalls RuntimeAsync { get => _runtimeAsync.Value; internal init => _runtimeAsync = new(value); }

    /// <summary>The live calls that await a <c>ValueTask</c> that no task stands behind, by its source.</summary>
    public ValueTaskWaits ValueTaskWaits => _valueTaskWaits.Value;

    public HeapDominators Dominators => _dominators.Value;

    public SynchronizationContexts SynchronizationContexts => _synchronizationContexts.Value;

    /// <summary>The activity current on each thread, which the runner adds to the findings that name the thread.</summary>
    public ThreadTraces Traces => _traces.Value;

    /// <summary>Where the process's committed memory goes, and the native memory nothing claims.</summary>
    public (MemoryReport Report, IReadOnlyList<NativeBlock>? Unclaimed) Memory => _memory.Value;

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
        _sources?.Dispose();
        if (_shared is null && _dominators.IsValueCreated)
        {
            _dominators.Value.Dispose();
        }
    }
}
