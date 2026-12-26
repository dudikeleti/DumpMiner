// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Rules;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The async calls of a dump, as <c>dumpminer async --json</c> writes it and SOS's <c>dumpasync</c> prints them: every
/// task on the heap that has not completed, the boxes of async methods' state machines among them, joined into chains
/// from the task each chain waits for up to the call that awaits it, and so on to the outermost. A call that .NET 11's
/// runtime async runs has no such box: the chains list each of its methods by the object that keeps the method's locals.
/// </summary>
public sealed record AsyncReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the heap was read and every runtime in the dump was opened; partial when another runtime could not
    /// be opened, or a damaged dump lost part of the heap, so calls can be missing; failed when the heap was not read.
    /// <see cref="ReasonCode"/> says why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not read, such as <c>heap-not-in-dump</c>, or <c>dump-damaged</c> when a damaged dump lost part of it; null when all of it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The tasks on the heap that have not completed, live or garbage, by kind.</summary>
    public required AsyncCounts Counts { get; init; }

    /// <summary>
    /// The async methods with calls that have not completed, most calls first: each call is one state machine box, or one
    /// method that runtime async suspended, which a chain lists.
    /// </summary>
    public required IReadOnlyList<AsyncMethodGroup> Methods { get; init; }

    /// <summary>The chains that pass the filters, those of the most frames first; null when the heap was not read.</summary>
    public required AsyncChainList? Chains { get; init; }

    /// <summary>What the report lacks and why.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>Reads the async calls of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="options">Which chains to list.</param>
    /// <param name="cancellationToken">Cancels the walks of the heap.</param>
    /// <exception cref="ArgumentException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static AsyncReport Read(DumpSession session, AsyncOptions options, CancellationToken cancellationToken = default) =>
        AsyncSnapshot.Take(session, cancellationToken).Report(options);
}

/// <summary>The tasks on the heap that have not completed, live or garbage.</summary>
/// <param name="Tasks">All of them, state machine boxes included.</param>
/// <param name="StateMachines">The boxes of async methods' state machines: calls of async methods that have not completed.</param>
/// <param name="Live">Those that a root reaches.</param>
/// <param name="Chains">The chains they form: each starts at a task that continues no other.</param>
/// <param name="TaskOnlyChains">The chains with no call of an async method, which <see cref="AsyncOptions.IncludeTaskOnlyChains"/> lists.</param>
/// <param name="RuntimeAsyncTasks">The tasks of calls that .NET 11's runtime async runs, as its own libraries are built.</param>
/// <param name="RuntimeAsyncContinuations">
/// The continuations of runtime-async calls on the heap, finished or not: one for each method that was suspended, which
/// keeps its locals until it resumes, and one for how the innermost of a call awaits.
/// </param>
public sealed record AsyncCounts(int Tasks, int StateMachines, int Live, int Chains, int TaskOnlyChains, int RuntimeAsyncTasks, int RuntimeAsyncContinuations)
{
    /// <summary>
    /// The async methods that runtime async suspended in calls that have not completed, which the chains list; null in a
    /// report of an earlier version, whose chains do not list them. A method that is not async, which a chain can list
    /// between two that are, is not counted (<see cref="AsyncFrameKind.RuntimeAsyncMethod"/>).
    /// </summary>
    public int? RuntimeAsyncMethods { get; init; }
}

/// <summary>The calls of one async method that have not completed.</summary>
/// <param name="Method">The method, as a stack names it: <c>Namespace.Type.Method</c>.</param>
/// <param name="StateMachineType">
/// Full name of its state machine type, such as <c>App.Client+&lt;GetAsync&gt;d__5</c>; empty for a method that runtime
/// async runs, which has none.
/// </param>
/// <param name="Count">The calls: one state machine box each, or one object that keeps the locals of the suspended method.</param>
/// <param name="Live">Those that a root reaches; the others are garbage, which nothing can resume.</param>
/// <param name="States">The calls by the state they are in (<see cref="AsyncFrame.State"/>), lowest first.</param>
/// <param name="Waits">
/// The live calls by whether they can still go on, as <see cref="AsyncFrame.Wait"/> says of each; null when the waits
/// were not checked (<see cref="AsyncReport.Notes"/> says why).
/// </param>
public sealed record AsyncMethodGroup(string Method, string StateMachineType, int Count, int Live, IReadOnlyList<AsyncStateCount> States, AsyncWaitCounts? Waits);

/// <summary>Live calls of an async method by <see cref="AsyncWaitVerdict"/>; they add up to the calls a root reaches.</summary>
/// <param name="Hung">Calls that wait forever: nothing but calls that wait can reach what they wait for, or they await each other in a circle.</param>
/// <param name="UnheldLock">Calls that wait for a <c>SemaphoreSlim</c> used as a lock that no call or thread that can still run holds.</param>
/// <param name="OnlyStaticFields">Calls that wait, with many others, for the task of a <c>TaskCompletionSource</c> that only the program's static fields reach.</param>
/// <param name="NotChecked">Calls the checks do not decide, as <see cref="AsyncWaitVerdict.NotChecked"/> says.</param>
/// <param name="CanEnd">Calls whose wait can still end: code that does not wait reaches what they wait for.</param>
/// <param name="UnreadChannel">Calls that wait to write to a full channel that nothing which can still run reads; 0 in a document of a version before 1.3.</param>
public sealed record AsyncWaitCounts(int Hung, int UnheldLock, int OnlyStaticFields, int NotChecked, int CanEnd, int UnreadChannel = 0);

/// <summary>
/// Whether a call of an async method can still go on, by the checks of rule DM0010 (async hang), with no limit on how
/// many methods it names. Gravest first: a call that waits for several tasks, as through <c>Task.WhenAll</c>, takes the
/// gravest of theirs.
/// </summary>
[JsonConverter(typeof(KebabCaseEnumConverter<AsyncWaitVerdict>))]
public enum AsyncWaitVerdict
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>
    /// It waits forever: it waits for the task of a <c>TaskCompletionSource</c>, a <c>SemaphoreSlim</c> wait or a task
    /// that was never started, which nothing but calls that wait can reach, so no code can complete it; for calls that
    /// await each other in a circle; or for the application to have started, which its host signals only once they return.
    /// </summary>
    Hung,

    /// <summary>
    /// It waits for a <c>SemaphoreSlim</c> that callers took whole, that an object it uses holds in a field and that its
    /// code releases through that field, as a lock is used, and that no call or thread that can still run holds: it waits
    /// forever unless code that reaches the lock through a static field releases it.
    /// </summary>
    UnheldLock,

    /// <summary>
    /// It waits to write to a full channel that no async call, thread or timer that can still run reads: it waits forever
    /// unless code that did not run when the dump was taken reads the channel.
    /// </summary>
    UnreadChannel,

    /// <summary>
    /// It waits for the task of a <c>TaskCompletionSource</c> that at least 10 calls share, as calls share a gate, and
    /// that, besides calls that wait, only the program's static fields reach, and threads that run no code of the program
    /// or sleep for good: it waits forever unless code that reads such a field completes it. A call's own source that a
    /// static table holds, such as a reply still expected, is <see cref="CanEnd"/>, reached from that field.
    /// </summary>
    OnlyStaticFields,

    /// <summary>
    /// The checks do not decide: it waits for something they do not follow, such as a timer, <c>Task.WhenAny</c>,
    /// <c>WaitAsync</c> or a cancellation token, which end a wait on their own, a <c>ValueTask</c> whose source nothing
    /// else reaches but does not say whether it completed, or more than the checks follow; only methods of .NET wait with
    /// it, none of the program; it waits for a lock whose code could not be read; or it is not waiting.
    /// </summary>
    NotChecked,

    /// <summary>Code that does not wait reaches what it waits for, so it can still end the wait.</summary>
    CanEnd,
}

/// <summary>What an async chain waits for, as the checks of <see cref="AsyncWaitVerdict"/> follow it.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<AsyncWaitKind>))]
public enum AsyncWaitKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The task of a <c>TaskCompletionSource</c>: its owner completes it.</summary>
    CompletionSource,

    /// <summary>A <c>SemaphoreSlim.WaitAsync</c> wait: a release of the semaphore completes it.</summary>
    Semaphore,

    /// <summary>A task with code to run that was created and never started.</summary>
    NeverStarted,

    /// <summary>
    /// The source of a <c>ValueTask</c> that no task stands behind (<c>IValueTaskSource</c>), such as a read of a channel
    /// or of a socket: whoever ends the operation completes it.
    /// </summary>
    ValueTaskSource,

    /// <summary>
    /// The task of a call that waits, itself or through others, for the call that awaits it: the calls await each other in a
    /// circle, so none can complete.
    /// </summary>
    Circle,

    /// <summary>
    /// What a callback of <c>IHostApplicationLifetime.ApplicationStarted</c> completes, or that token itself ends, for a call
    /// that the host waits for before it signals that the application has started, as in <c>StartAsync</c> of a hosted
    /// service: the two wait for each other.
    /// </summary>
    ApplicationStart,
}

/// <summary>
/// What an async chain waits for, as a wait that only one party can complete, and whether code that does not wait can still
/// complete it: the task the chain starts at, or the source of the <c>ValueTask</c> that the call it starts at awaits.
/// </summary>
public sealed record AsyncChainWait
{
    /// <summary>What the task or the source is.</summary>
    public required AsyncWaitKind Kind { get; init; }

    /// <summary>Whether code that does not wait can still complete it; never <see cref="AsyncWaitVerdict.Unknown"/>.</summary>
    public required AsyncWaitVerdict Verdict { get; init; }

    /// <summary>
    /// The root from which code that does not wait first reaches the task, such as a thread's stack, a handle or a
    /// static field: what can still complete it. For <see cref="AsyncWaitVerdict.OnlyStaticFields"/>, the static field, when
    /// one is the first root that reaches it. Null when the task is hung, is a lock's wait, or is reached only through a
    /// weak or dependent handle or an object that waits for its finalizer.
    /// </summary>
    public required PathRoot? ReachedFrom { get; init; }

    /// <summary>
    /// The field that holds the lock, or the full channel that nothing reads, as <c>Namespace.Type.Field</c>; null for other
    /// waits, and for a channel that no field of the program holds.
    /// </summary>
    public required string? Field { get; init; }
}

/// <summary>
/// What the checks of <see cref="AsyncWaitVerdict"/> make of a dump's waits: by task that calls wait for, and by object
/// that waits, among them each call's state machine box or suspended method; how many calls wait for them whose methods
/// have no name; and how many tasks they did not follow.
/// </summary>
internal sealed record AsyncWaitVerdicts(
    IReadOnlyDictionary<ulong, AsyncChainWait> Tasks, IReadOnlyDictionary<ulong, AsyncWaitVerdict> Waiting, int Unnamed, int PastLimit);

/// <summary>How many calls of an async method are in one state.</summary>
/// <param name="State">
/// The value of the state machine's <c>&lt;&gt;1__state</c>: 0 or more while it awaits the await of that number,
/// counted from 0 in the method's source order; -1 before it starts or while it runs; -2 once it finished. For a method
/// that runtime async runs, the number the runtime gave the await.
/// </param>
/// <param name="Count">The calls in it.</param>
public sealed record AsyncStateCount(int State, int Count);

/// <summary>Chains of async calls.</summary>
/// <param name="Total">Number of chains that pass the filters.</param>
/// <param name="Skip">Number of chains before <see cref="Items"/>; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether chains follow <see cref="Items"/>.</param>
/// <param name="Items">The chains.</param>
public sealed record AsyncChainList(int Total, int Skip, bool Truncated, IReadOnlyList<AsyncChain> Items);

/// <summary>
/// One async "stack", as SOS's <c>dumpasync</c> prints it: the task it starts at, which continues no other, then what
/// continues it, and so on; a task that several continue leads to each of them. A call that awaits the source of a
/// <c>ValueTask</c> starts its own chain. Through a call that runtime async runs the chain goes on, method by method, to
/// the call's task and what awaits it, where SOS ends the chain and starts another at that task.
/// </summary>
public sealed record AsyncChain
{
    /// <summary>
    /// The chain's number, from 1, in the order SOS's <c>dumpasync --tasks</c> lists it: by the address of the frame it
    /// starts at, among all chains, those of tasks alone included, whatever the filters. SOS's own numbers differ in a dump
    /// with calls that runtime async runs, whose chains it splits.
    /// </summary>
    public required int Number { get; init; }

    /// <summary>The frames of the chain: tasks, state machine boxes and methods that runtime async suspended.</summary>
    public required int FrameCount { get; init; }

    /// <summary>
    /// The first <see cref="AsyncOptions.MaxFrames"/> frames, the one the chain starts at first, then each that continues
    /// one before it, depth first: a frame continues the nearest frame before it with a <see cref="AsyncFrame.Depth"/>
    /// one lower.
    /// </summary>
    public required IReadOnlyList<AsyncFrame> Frames { get; init; }

    /// <summary>Whether a root reaches a frame of the chain; when none does, the chain is garbage and nothing can resume it.</summary>
    public required bool Rooted { get; init; }

    /// <summary>The root that first reached the chain's first live frame, nearest the one it starts at; null when the chain is garbage.</summary>
    public required PathRoot? Root { get; init; }

    /// <summary>
    /// What the chain waits for, as a wait that only one party can complete, and whether code that does not wait can still
    /// complete it: the task it starts at, or the source of a <c>ValueTask</c> that its first frame awaits. Null when it is
    /// another kind of task, is garbage, or the waits were not checked.
    /// </summary>
    public required AsyncChainWait? Wait { get; init; }
}

/// <summary>What a frame of an async chain is.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<AsyncFrameKind>))]
public enum AsyncFrameKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The box of an async method's state machine: one call of the method.</summary>
    StateMachine,

    /// <summary>The task of a <c>TaskCompletionSource</c>, or another promise that its owner completes.</summary>
    Promise,

    /// <summary>A task that runs a delegate: <c>Task.Run</c>, <c>Task.Factory.StartNew</c> or a <c>ContinueWith</c> continuation.</summary>
    Delegate,

    /// <summary>The task of <c>Task.WhenAll</c>, which completes when all its tasks have.</summary>
    WhenAll,

    /// <summary>The task of <c>Task.WhenAny</c>, which completes when one of its tasks has.</summary>
    WhenAny,

    /// <summary>The task of <c>Task.Delay</c>, which a timer completes.</summary>
    Delay,

    /// <summary>A <c>SemaphoreSlim.WaitAsync</c> that waits for the semaphore.</summary>
    SemaphoreWait,

    /// <summary>
    /// The task of a call that .NET 11's runtime async runs: while the call waits, the frames before it are its methods
    /// (<see cref="RuntimeAsyncMethod"/>), and <see cref="AsyncFrame.Method"/> names the outermost, whose task it is.
    /// </summary>
    RuntimeAsync,

    /// <summary>
    /// Not a task: the event a thread blocks on in <c>Task.Wait</c>, <c>Task.WaitAll</c>, <c>.Result</c> or
    /// <c>GetAwaiter().GetResult()</c> until the task before it completes (<c>Task+SetOnInvokeMres</c>,
    /// <c>Task+SetOnCountdownMres</c>).
    /// </summary>
    BlockingWait,

    /// <summary>
    /// Not a task: how a call that .NET 11's runtime async runs awaits the task before it
    /// (<c>RuntimeAsyncTaskContinuation</c>), or the source of a <c>ValueTask</c>, at the start of a chain
    /// (<c>AsyncHelpers.ValueTaskSourceContinuation</c>): <see cref="AsyncFrame.Awaits"/> names what it awaits, and
    /// <see cref="AsyncFrame.Resumes"/> the task of the call.
    /// </summary>
    RuntimeAsyncContinuation,

    /// <summary>
    /// Not a task: one call of an async method that .NET 11's runtime async runs, suspended at an await: the object that
    /// keeps its locals until it resumes. The first of a call's methods waits for what the call awaits, and each other for
    /// the one before it to return. The runtime also suspends a method that is not async where one that is awaits it, such
    /// as a method that returns another call's <c>Task&lt;T&gt;</c> as a <c>Task</c>: the chain lists it, and
    /// <see cref="AsyncReport.Methods"/>, which lists async methods, does not.
    /// </summary>
    RuntimeAsyncMethod,

    /// <summary>
    /// Any other task; or not a task: another object a continuation of the task before it ends at, as SOS's
    /// <c>dumpasync</c> prints it, such as the box of an async method that returns a pooled <c>ValueTask</c>
    /// (<c>PoolingAsyncValueTaskMethodBuilder</c>) or the target of a delegate.
    /// </summary>
    Other,
}

/// <summary>The status of a task, as <c>Task.Status</c> derives it from the task's state flags.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<AsyncTaskStatus>))]
public enum AsyncTaskStatus
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Created, not started.</summary>
    Created,

    /// <summary>Waiting for the runtime to complete it: a promise, an async method's task, or a continuation.</summary>
    WaitingForActivation,

    /// <summary>Started and waiting for its scheduler to run it.</summary>
    WaitingToRun,

    /// <summary>Running its delegate.</summary>
    Running,

    /// <summary>Done with its delegate, and waiting for child tasks attached to it.</summary>
    WaitingForChildrenToComplete,

    /// <summary>Completed.</summary>
    RanToCompletion,

    /// <summary>Canceled.</summary>
    Canceled,

    /// <summary>Faulted with an exception.</summary>
    Faulted,
}

/// <summary>A flag of a task's state (<c>Task.m_stateFlags</c>), from the task library's <c>TaskStateFlags</c>, <c>TaskCreationOptions</c> and <c>InternalTaskOptions</c>.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<TaskStateBit>))]
public enum TaskStateBit
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>0x1, <c>TaskCreationOptions.PreferFairness</c>.</summary>
    PreferFairness,

    /// <summary>0x2, <c>TaskCreationOptions.LongRunning</c>.</summary>
    LongRunning,

    /// <summary>0x4, <c>TaskCreationOptions.AttachedToParent</c>.</summary>
    AttachedToParent,

    /// <summary>0x8, <c>TaskCreationOptions.DenyChildAttach</c>.</summary>
    DenyChildAttach,

    /// <summary>0x10, <c>TaskCreationOptions.HideScheduler</c>.</summary>
    HideScheduler,

    /// <summary>0x40, <c>TaskCreationOptions.RunContinuationsAsynchronously</c>.</summary>
    RunContinuationsAsynchronously,

    /// <summary>0x200, <c>InternalTaskOptions.ContinuationTask</c>: the task of a <c>ContinueWith</c>.</summary>
    ContinuationTask,

    /// <summary>0x400, <c>InternalTaskOptions.PromiseTask</c>: a task with no delegate, which its owner completes.</summary>
    PromiseTask,

    /// <summary>0x1000, <c>InternalTaskOptions.LazyCancellation</c>.</summary>
    LazyCancellation,

    /// <summary>0x2000, <c>InternalTaskOptions.QueuedByRuntime</c>.</summary>
    QueuedByRuntime,

    /// <summary>0x4000, <c>InternalTaskOptions.DoNotDispose</c>.</summary>
    DoNotDispose,

    /// <summary>0x10000, <c>Started</c>.</summary>
    Started,

    /// <summary>0x20000, <c>DelegateInvoked</c>.</summary>
    DelegateInvoked,

    /// <summary>0x40000, <c>Disposed</c>.</summary>
    Disposed,

    /// <summary>0x80000, <c>ExceptionObservedByParent</c>.</summary>
    ExceptionObservedByParent,

    /// <summary>0x100000, <c>CancellationAcknowledged</c>.</summary>
    CancellationAcknowledged,

    /// <summary>0x200000, <c>Faulted</c>.</summary>
    Faulted,

    /// <summary>0x400000, <c>Canceled</c>.</summary>
    Canceled,

    /// <summary>0x800000, <c>WaitingOnChildren</c>.</summary>
    WaitingOnChildren,

    /// <summary>0x1000000, <c>RanToCompletion</c>.</summary>
    RanToCompletion,

    /// <summary>0x2000000, <c>WaitingForActivation</c>.</summary>
    WaitingForActivation,

    /// <summary>0x4000000, <c>CompletionReserved</c>.</summary>
    CompletionReserved,

    /// <summary>0x10000000, <c>WaitCompletionNotification</c>.</summary>
    WaitCompletionNotification,

    /// <summary>0x20000000, <c>ExecutionContextIsNull</c>.</summary>
    ExecutionContextIsNull,

    /// <summary>0x40000000, <c>TaskScheduledWasFired</c>.</summary>
    TaskScheduledWasFired,
}

/// <summary>One frame of an async chain: a task, the box of an async method's state machine, or a method that runtime async suspended.</summary>
public sealed record AsyncFrame
{
    /// <summary>How far from the frame the chain starts at: 0 for that one, 1 for what continues it, and so on.</summary>
    public required int Depth { get; init; }

    /// <summary>Address of the task, box or other object.</summary>
    public required string Address { get; init; }

    /// <summary>Full name of its type.</summary>
    public required string Type { get; init; }

    /// <summary>Address of its type's method table, as SOS's <c>dumpasync</c> prints it.</summary>
    public required string MethodTable { get; init; }

    /// <summary>What the frame is.</summary>
    public required AsyncFrameKind Kind { get; init; }

    /// <summary>
    /// The method it runs: the async method of a state machine box or of a runtime-async call, as a stack names it, or the
    /// method of a task's delegate; null for a task that runs no code of its own, and for a runtime-async method that
    /// neither the dump nor this machine tells the name of.
    /// </summary>
    public required string? Method { get; init; }

    /// <summary>Full name of the state machine type of a box, as SOS's <c>dumpasync</c> prints it; null for any other task.</summary>
    public required string? StateMachineType { get; init; }

    /// <summary>
    /// The state machine's <c>&lt;&gt;1__state</c> (SOS: the number in parentheses): 0 or more while it awaits the await
    /// of that number, counted from 0 in source order; -1 before it starts or while it runs; -2 once it finished. For a
    /// method that runtime async suspended, the number the runtime gave the await. Null for any other frame.
    /// </summary>
    public required int? State { get; init; }

    /// <summary>The task's state flags as stored (<c>m_stateFlags</c>); null for a frame that is not a task.</summary>
    public required int? StateFlags { get; init; }

    /// <summary>The task's status, as <c>Task.Status</c> derives it from <see cref="StateFlags"/>; null for a frame that is not a task.</summary>
    public required AsyncTaskStatus? Status { get; init; }

    /// <summary>The flags set in <see cref="StateFlags"/>, lowest bit first.</summary>
    public required IReadOnlyList<TaskStateBit> Flags { get; init; }

    /// <summary>Bits set in <see cref="StateFlags"/> that no known flag names, as <c>0x…</c>; null when there are none.</summary>
    public required string? OtherFlags { get; init; }

    /// <summary>
    /// The awaiter a state machine is suspended at (SOS: <c>&lt;&lt; Awaiting: … &gt;&gt;</c> above a chain's first
    /// frame), chosen as SOS chooses it; null for any other task, and when no awaiter field is in use.
    /// </summary>
    public required AsyncAwaiter? Awaiter { get; init; }

    /// <summary>
    /// The task or value task source that a state machine awaits, which its awaiter holds; null when <see cref="Awaiter"/>
    /// is, and when the awaiter holds neither, as <c>Task.Yield</c>'s does. For a runtime-async continuation, the task or
    /// source that its call awaits. Null for any other frame.
    /// </summary>
    public required ObjectRef? Awaits { get; init; }

    /// <summary>Whether a root reaches it.</summary>
    public required bool Live { get; init; }

    /// <summary>
    /// For a live call of an async method, its state machine box or the method that runtime async suspended, whether it can
    /// still go on; null for any other frame, for a call that is garbage, and when the waits were not checked.
    /// </summary>
    public required AsyncWaitVerdict? Wait { get; init; }

    /// <summary>For a runtime-async continuation, the task of the call it resumes; null for any other frame.</summary>
    public required ObjectRef? Resumes { get; init; }

    /// <summary>
    /// For a runtime-async continuation, the methods of the call that wait, which are the frames after it
    /// (<see cref="AsyncFrameKind.RuntimeAsyncMethod"/>). Null for any other frame.
    /// </summary>
    public required int? SuspendedMethods { get; init; }

    /// <summary>For a blocking wait, the thread whose stack holds it: the thread that waits; null otherwise, and when no stack holds it.</summary>
    public required ThreadRef? WaitingThread { get; init; }

    /// <summary>
    /// Whether the frame was listed before in the chain, as it continues several frames, such as the task of
    /// <c>Task.WhenAll</c>: SOS's <c>dumpasync</c> lists it under each, and the frames that continue it follow its first listing only.
    /// </summary>
    public required bool Repeated { get; init; }
}

/// <summary>The awaiter a state machine is suspended at, as SOS's <c>dumpasync</c> prints it.</summary>
/// <param name="Field">The state machine's field that holds it, such as <c>&lt;&gt;u__1</c>.</param>
/// <param name="Address">Where it is: inside the box for a struct awaiter, else the awaiter object.</param>
/// <param name="MethodTable">Address of its type's method table.</param>
/// <param name="Type">Full name of its type, such as <c>System.Runtime.CompilerServices.TaskAwaiter&lt;System.Int32&gt;</c>.</param>
public sealed record AsyncAwaiter(string Field, string Address, string MethodTable, string Type);

/// <summary>Which chains an <see cref="AsyncReport"/> lists.</summary>
public sealed record AsyncOptions
{
    /// <summary>Default <see cref="Top"/>.</summary>
    public const int DefaultTop = 50;

    /// <summary>Only chains with a call of this async method, as <c>Namespace.Type.Method</c>; any when null.</summary>
    public string? Method { get; init; }

    /// <summary>Only the chain with the object at this address, as <c>0x…</c>; any when null.</summary>
    public string? Address { get; init; }

    /// <summary>Also chains with no call of an async method, as SOS's <c>dumpasync --tasks</c> lists them.</summary>
    public bool IncludeTaskOnlyChains { get; init; }

    /// <summary>Only chains that no root reaches, whose calls nothing can resume.</summary>
    public bool GarbageOnly { get; init; }

    /// <summary>Only chains with a call whose wait has this verdict (<see cref="AsyncFrame.Wait"/>); any when null.</summary>
    public AsyncWaitVerdict? Wait { get; init; }

    /// <summary>Number of chains to leave out first.</summary>
    public int Skip { get; init; }

    /// <summary>Most chains listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    /// <summary>Default <see cref="MaxFrames"/>.</summary>
    public const int DefaultMaxFrames = 100;

    /// <summary>Most frames listed of each chain; 0 for all. A task that thousands of calls await leads to each of them.</summary>
    public int MaxFrames { get; init; } = DefaultMaxFrames;

    internal static void Validate(AsyncOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxFrames);
        if (options.Wait == AsyncWaitVerdict.Unknown)
        {
            throw new ArgumentException("The wait verdict must be one the report writes.", nameof(options));
        }

        if (options.Address is { } address && !ObjectReport.TryParseAddress(address, out _))
        {
            throw new ArgumentException($"The address must be {ObjectReport.AddressFormat}, not '{address}'.", nameof(options));
        }
    }
}

/// <summary>
/// The async calls of a dump, read once, from which reports with different filters and pages are listed: an engine keeps
/// it while its dump is open.
/// </summary>
public sealed class AsyncSnapshot
{
    // Continuations a task leads to through lists, delegates and wrappers before the walk stops: more is damage.
    private const int MaxContinuationObjects = 1 << 20;

    // Frames of one chain: a task that thousands of calls await leads to each of them.
    private const int MaxFrames = 100_000;

    private const int CancellationInterval = 4096;

    private readonly DumpSummary _dump;
    private readonly OutcomeReason? _reason;
    private readonly AsyncCounts _counts;
    private readonly IReadOnlyList<AsyncMethodGroup> _methods;
    private readonly List<(AsyncChain Chain, bool HasAsyncMethod)> _chains;
    private readonly List<string> _notes;

    private AsyncSnapshot(DumpSummary dump, OutcomeReason? reason, AsyncCounts counts, IReadOnlyList<AsyncMethodGroup> methods, List<(AsyncChain, bool)> chains, List<string> notes) =>
        (_dump, _reason, _counts, _methods, _chains, _notes) = (dump, reason, counts, methods, chains, notes);

    /// <summary>Finds the tasks of an open dump's heap that have not completed and joins them into chains.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="cancellationToken">Cancels the walks of the heap.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static AsyncSnapshot Take(DumpSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return new AsyncSnapshot(dump, shortfall, new AsyncCounts(0, 0, 0, 0, 0, 0, 0), [], [], []);
        }

        ClrRuntime runtime = session.Runtime!;
        var instances = new HeapInstances(runtime.Heap, pastFailures: true, cancellationToken);
        Dictionary<ulong, HeapRoot> roots = [];
        var graph = new HeapGraph(
            runtime, cancellationToken, collect: static type => ClrTasks.IsTask(type) || ClrTasks.IsRuntimeAsyncContinuation(type),
            collected: (address, _, _, root) => roots.TryAdd(address, root), session: session);

        // The nodes: tasks that have not completed, as SOS's dumpasync takes them without --completed.
        Dictionary<ulong, ClrObject> pending = [];
        foreach (ClrObject task in instances.Of(InstanceKind.Task))
        {
            if (ClrTasks.State(task) is { } state && (state & ClrTasks.Completed) == 0)
            {
                pending.TryAdd(task.Address, task);
            }
        }

        // The edges: from each task to the tasks that continue it, and to the objects at the ends of its continuations: the
        // events of threads that block until it completes, and the runtime-async calls that await it. In such a call, from
        // how it awaits to the method that does, and from each method to the one that called it, up to the call's task.
        Dictionary<ulong, List<ulong>> continuations = [];
        Dictionary<ulong, ClrObject> leaves = [];
        HashSet<ulong> continuing = [];
        var runtimeAsync = new RuntimeAsyncCalls(runtime, session);
        Dictionary<ulong, RuntimeAsyncCall> calls = [];
        Dictionary<ulong, SuspendedMethod> suspended = [];
        int runtimeAsyncTasks = 0;
        foreach (ClrObject task in pending.Values.Where(static t => t.Type is { } type && ClrTasks.IsRuntimeAsyncTask(type)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            runtimeAsyncTasks++;
            if (runtimeAsync.Of(task) is { } call)
            {
                calls.Add(task.Address, call);
                Join(call);
            }
        }

        long steps = 0;
        foreach (ClrObject task in pending.Values)
        {
            if (++steps % CancellationInterval == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            // The tasks in the order the task keeps them, then the other objects, as SOS takes them.
            List<ulong> next = [];
            List<ulong> ends = [];
            foreach (ClrObject obj in Continuations(task))
            {
                if (pending.ContainsKey(obj.Address))
                {
                    // A runtime-async call that awaits through an awaiter of another type is continued by its task's
                    // delegate, which resumes the call at its innermost method.
                    next.Add(calls.TryGetValue(obj.Address, out RuntimeAsyncCall? call) && call is { Leaf: null, Methods: [var innermost, ..] }
                        ? innermost.Continuation.Address
                        : obj.Address);
                }
                else if (obj.Type is { } type && !ClrTasks.IsTask(type))
                {
                    ends.Add(obj.Address);
                    leaves.TryAdd(obj.Address, obj);
                }
            }

            // SOS prints the other objects at once, in the task's order, and walks the tasks after them, the last first;
            // the walk pops the last added first.
            ends.Reverse();
            next.AddRange(ends);

            if (next.Count > 0)
            {
                continuations[task.Address] = next;
                continuing.UnionWith(next);
            }
        }

        void Join(RuntimeAsyncCall call)
        {
            ulong last = 0;
            if (call.Leaf is { } leaf)
            {
                leaves[leaf.Address] = leaf;
                calls.TryAdd(leaf.Address, call);
                last = leaf.Address;
            }

            foreach (SuspendedMethod method in call.Methods)
            {
                suspended.TryAdd(method.Continuation.Address, method);
                Continue(method.Continuation.Address);
            }

            Continue(call.Task.Address);

            void Continue(ulong next)
            {
                if (last != 0)
                {
                    continuations.TryAdd(last, [next]);
                    continuing.Add(next);
                }

                last = next;
            }
        }

        ulong[] waits = [.. leaves.Values.Where(static l => LeafKind(l) == AsyncFrameKind.BlockingWait).Select(static l => l.Address)];
        Dictionary<ulong, ClrThread> waiters = waits.Length > 0 ? Waiters(runtime, waits, cancellationToken) : [];
        List<string> notes = [];
        HeapDamage? damage = HeapDamage.Of(runtime.Heap, instances, graph.LostStacks, () => graph);
        AsyncWaitVerdicts? verdicts = Verdicts(session, dump, runtime, graph, instances, damage, runtimeAsync, notes, cancellationToken);
        var frames = new Dictionary<ulong, AsyncFrame>();
        AsyncFrame FrameOf(ulong address, int depth, bool repeated = false)
        {
            if (!frames.TryGetValue(address, out AsyncFrame? frame))
            {
                bool live = graph.IsLive(address);
                RuntimeAsyncCall? call = calls.GetValueOrDefault(address);
                frame = pending.TryGetValue(address, out ClrObject task) ? Frame(task, call, live)
                    : suspended.TryGetValue(address, out SuspendedMethod method) ? MethodFrame(method, live)
                    : LeafFrame(leaves[address], call, live, waiters.GetValueOrDefault(address));
                frames[address] = frame = live && verdicts is not null && IsAsyncMethod(frame)
                    ? frame with { Wait = verdicts.Waiting.GetValueOrDefault(address, AsyncWaitVerdict.NotChecked) }
                    : frame;
            }

            return frame with { Depth = depth, Repeated = repeated };
        }

        List<(AsyncChain, bool)> chains = [];
        bool cut = false;
        List<List<ulong>> circles = Circles.Find(continuations.Keys, address => continuations.TryGetValue(address, out List<ulong>? next) ? next : [], cancellationToken);
        HashSet<ulong>? listed = circles.Count > 0 ? [] : null;
        foreach (ulong start in pending.Keys.Concat(leaves.Keys).Concat(suspended.Keys).Where(a => !continuing.Contains(a)).Order())
        {
            AddChain(start);
        }

        // Tasks that continue each other in a circle have none that starts their chain, so it starts at the call with the
        // lowest address, unless another chain led to them. SOS lists no such chain, so these come last, and the others
        // keep the numbers SOS gives them.
        foreach (List<ulong> circle in circles)
        {
            if (!circle.Exists(listed!.Contains))
            {
                AddChain(circle.Where(IsCall).DefaultIfEmpty(circle[0]).Min());
            }
        }

        bool IsCall(ulong address) => pending.TryGetValue(address, out ClrObject task) && task.Type is { DisplayName: { } name } type &&
            (ClrTasks.IsRuntimeAsyncTask(type) || ClrTasks.StateMachineType(name) is not null);

        void AddChain(ulong start)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<AsyncFrame> chain = [];
            HashSet<ulong> seen = [];
            Stack<(ulong Address, int Depth)> walk = new([(start, 0)]);
            while (walk.TryPop(out (ulong Address, int Depth) at))
            {
                if (chain.Count == MaxFrames)
                {
                    cut = true;
                    break;
                }

                if (!seen.Add(at.Address))
                {
                    chain.Add(FrameOf(at.Address, at.Depth, repeated: true));
                    continue;
                }

                chain.Add(FrameOf(at.Address, at.Depth));
                // The last continuation first, as SOS lists them.
                if (continuations.TryGetValue(at.Address, out List<ulong>? next))
                {
                    foreach (ulong address in next)
                    {
                        walk.Push((address, at.Depth + 1));
                    }
                }
            }

            AsyncFrame? firstLive = chain.Find(static f => f.Live);
            PathRoot? root = firstLive is not null && roots.TryGetValue(Convert.ToUInt64(firstLive.Address, 16), out HeapRoot? heapRoot)
                ? new PathRoot { Kind = heapRoot.Kind, Name = heapRoot.Name }
                : null;
            // The first frame is the task that the chain waits for, or a call that awaits the source of a ValueTask.
            AsyncChainWait? wait = !chain[0].Live || verdicts is null ? null
                : verdicts.Tasks.GetValueOrDefault(start) ?? (chain[0].Awaits is { } awaits ? verdicts.Tasks.GetValueOrDefault(Convert.ToUInt64(awaits.Address, 16)) : null);
            chains.Add((
                new AsyncChain { Number = chains.Count + 1, FrameCount = chain.Count, Frames = chain, Rooted = firstLive is not null, Root = root, Wait = wait },
                chain.Any(IsAsyncMethod)));
            listed?.UnionWith(seen);
        }

        if (cut)
        {
            notes.Add($"A chain longer than {MaxFrames:N0} frames lists its first {MaxFrames:N0}.");
        }

        int unnamed = suspended.Values.Count(static m => m.Name is null);
        if (unnamed > 0)
        {
            notes.Add(
                $"{unnamed:N0} {(unnamed == 1 ? "method" : "methods")} of calls that runtime async runs {(unnamed == 1 ? "has" : "have")} no name: neither the dump nor this machine has "
                + "the precompiled code that says which method waits.");
        }

        int running = pending.Values.Count(t => t.Type is { } type && ClrTasks.IsRuntimeAsyncTask(type) && !calls.ContainsKey(t.Address));
        if (running > 0)
        {
            notes.Add(
                $"{running:N0} {(running == 1 ? "call" : "calls")} that runtime async runs {(running == 1 ? "was" : "were")} running, not waiting: {(running == 1 ? "its methods are" : "their methods are")} "
                + "on a thread's stack, so the chains list only the call's task.");
        }

        AsyncFrame[] machines = [.. pending.Values.Where(static t => t.Type?.DisplayName is { } name && ClrTasks.AsyncMethod(name) is not null).Select(t => FrameOf(t.Address, 0))];
        AsyncFrame[] runtimeMethods = [.. suspended.Values.Where(static m => m is { Name: not null, IsAsync: true }).Select(m => FrameOf(m.Continuation.Address, 0))];
        AsyncMethodGroup[] methods =
        [
            .. machines.Concat(runtimeMethods).GroupBy(static f => (f.Method!, f.StateMachineType ?? string.Empty))
                .Select(g => new AsyncMethodGroup(
                    g.Key.Item1, g.Key.Item2, g.Count(), g.Count(static f => f.Live),
                    [.. g.GroupBy(static f => f.State ?? int.MinValue).OrderBy(static s => s.Key).Select(static s => new AsyncStateCount(s.Key, s.Count()))],
                    verdicts is null ? null : WaitCounts(g)))
                .OrderByDescending(static g => g.Count).ThenBy(static g => g.Method, StringComparer.Ordinal),
        ];
        var counts = new AsyncCounts(
            pending.Count, machines.Length, pending.Keys.Count(graph.IsLive), chains.Count(static c => c.Item2), chains.Count(static c => !c.Item2),
            runtimeAsyncTasks, instances.Of(InstanceKind.AsyncContinuation).Count)
        {
            RuntimeAsyncMethods = suspended.Values.Count(static m => m.IsAsync),
        };
        return new AsyncSnapshot(dump, damage is null ? null : OutcomeReason.DumpDamaged, counts, methods, chains, notes);
    }

    // Whether each wait can still end, by the checks of DM0010 on the heap graph and instances already read.
    private static AsyncWaitVerdicts? Verdicts(
        DumpSession session, DumpSummary dump, ClrRuntime runtime, HeapGraph graph, HeapInstances instances, HeapDamage? damage, RuntimeAsyncCalls runtimeAsync,
        List<string> notes, CancellationToken cancellationToken)
    {
        if (damage is not null)
        {
            notes.Add($"Whether each call can still go on was not checked, because {damage}: one of them can be what would end a wait.");
            return null;
        }

        using var state = new AnalysisState(dump, runtime, cancellationToken) { Session = session, Heap = graph, Instances = instances, RuntimeAsync = runtimeAsync };
        var rule = new AsyncHangRule();
        var context = new RuleContext(state, rule.Descriptor);
        if (AsyncHangRule.Classify(context, cancellationToken) is not { } verdicts)
        {
            notes.Add(context.IsNetFramework
                ? "Whether each call can still go on was not checked: .NET Framework resumes async methods through MoveNextRunner objects, which the checks do not follow."
                : "Whether each call can still go on was not checked: the dump lacks objects through which code could reach what a call waits for.");
            return null;
        }

        if (verdicts.PastLimit > 0)
        {
            notes.Add(
                $"{verdicts.PastLimit:N0} {(verdicts.PastLimit == 1 ? "task" : "tasks")} that calls wait for {(verdicts.PastLimit == 1 ? "was" : "were")} not followed: the objects that wait for all tasks together "
                + "went past what the checks follow, so their calls count as not checked.");
        }

        return verdicts;
    }

    private static AsyncWaitCounts WaitCounts(IEnumerable<AsyncFrame> calls)
    {
        Span<int> counts = stackalloc int[6];
        foreach (AsyncFrame call in calls)
        {
            if (call.Wait is { } wait and >= AsyncWaitVerdict.Hung)
            {
                counts[(int)wait]++;
            }
        }

        return new AsyncWaitCounts(counts[(int)AsyncWaitVerdict.Hung], counts[(int)AsyncWaitVerdict.UnheldLock], counts[(int)AsyncWaitVerdict.OnlyStaticFields],
            counts[(int)AsyncWaitVerdict.NotChecked], counts[(int)AsyncWaitVerdict.CanEnd], counts[(int)AsyncWaitVerdict.UnreadChannel]);
    }

    /// <summary>The report of these chains with <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentException">A limit or the address in <paramref name="options"/> is not valid.</exception>
    public AsyncReport Report(AsyncOptions options)
    {
        AsyncOptions.Validate(options);
        string? address = ObjectReport.TryParseAddress(options.Address, out ulong given) ? Hex.Address(given) : null;
        List<AsyncChain> kept =
        [
            .. _chains.Where(c => (c.HasAsyncMethod || options.IncludeTaskOnlyChains || address is not null) &&
                    (!options.GarbageOnly || !c.Chain.Rooted) &&
                    (options.Wait is not { } verdict || c.Chain.Frames.Any(f => f.Wait == verdict)) &&
                    (options.Method is null || c.Chain.Frames.Any(f => IsAsyncMethod(f) && string.Equals(f.Method, options.Method, StringComparison.Ordinal))) &&
                    (address is null || c.Chain.Frames.Any(f => f.Address == address)))
                .Select(static c => c.Chain)
                .OrderByDescending(static c => c.FrameCount).ThenBy(static c => c.Number),
        ];
        int skip = Math.Min(options.Skip, kept.Count);
        int count = options.Top == 0 ? kept.Count - skip : Math.Min(options.Top, kept.Count - skip);
        bool read = RetainedAnalysis.IsMeasured(_reason);
        return new AsyncReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = _dump,
            Status = RetainedAnalysis.StatusOf(_dump, _reason),
            ReasonCode = _reason,
            Counts = _counts,
            Methods = _methods,
            Chains = read
                ? new AsyncChainList(
                    kept.Count, skip, skip + count < kept.Count,
                    [.. kept.GetRange(skip, count).Select(c => options.MaxFrames == 0 || c.FrameCount <= options.MaxFrames ? c : c with { Frames = [.. c.Frames.Take(options.MaxFrames)] })])
                : null,
            Notes = _notes,
        };
    }

    /// <summary>
    /// The objects that continue <paramref name="task"/>, as SOS's <c>dumpasync</c> follows them: the tasks its
    /// continuations lead to through lists of continuations, delegates, wrappers and the task library's continuation
    /// objects, and the other objects at the ends of those, such as the event of a thread that waits for the task, the box
    /// of an async method that returns a pooled <c>ValueTask</c>, or the target of a delegate.
    /// </summary>
    internal static IEnumerable<ClrObject> Continuations(ClrObject task)
    {
        // Depth first, each object's links in the order it keeps them, so the continuations come in the task's order.
        HashSet<ulong> seen = [task.Address];
        Stack<(ClrObject Object, bool Expand)> pending = new([(task, true)]);
        while (pending.TryPop(out (ClrObject Object, bool Expand) current))
        {
            if (!current.Expand)
            {
                yield return current.Object;
                continue;
            }

            if (seen.Count >= MaxContinuationObjects)
            {
                continue;
            }

            ChainLink[] links = [.. SynchronizationContexts.Resumes(current.Object, MaxContinuationObjects)];
            if (links.Length == 0 && current.Object.Address != task.Address && EndOf(current.Object) is { } end)
            {
                yield return end;
                continue;
            }

            for (int i = links.Length - 1; i >= 0; i--)
            {
                if (links[i].Object.Type is { } type && seen.Add(links[i].Object.Address))
                {
                    pending.Push((links[i].Object, Expand: !ClrTasks.IsTask(type) && LeafKind(links[i].Object) is null));
                }
            }
        }
    }

    // Where a continuation that leads to no task ends, as SOS's dumpasync resolves it: at a delegate's target, or at the
    // object itself; a list of continuations that holds none ends nowhere.
    private static ClrObject? EndOf(ClrObject obj) => obj.Type switch
    {
        null or { DisplayName: "System.Collections.Generic.List<System.Object>" or "System.Object[]" } => null,
        { } type when ClrDelegates.IsDelegate(type) => ClrDelegates.Target(obj) is { IsNull: false, IsValid: true } target ? target : obj,
        _ => obj,
    };

    private static AsyncFrameKind? LeafKind(ClrObject obj) => obj.Type?.DisplayName switch
    {
        "System.Threading.Tasks.Task+SetOnInvokeMres" or "System.Threading.Tasks.Task+SetOnCountdownMres" => AsyncFrameKind.BlockingWait,
        ClrTasks.RuntimeAsyncTaskContinuation or ClrTasks.RuntimeAsyncValueTaskContinuation => AsyncFrameKind.RuntimeAsyncContinuation,
        _ => null,
    };

    // A call of an async method, in either form.
    private static bool IsAsyncMethod(AsyncFrame frame) => frame.Kind is AsyncFrameKind.StateMachine or AsyncFrameKind.RuntimeAsyncMethod;

    // The threads whose stacks hold the events they block on.
    private static Dictionary<ulong, ClrThread> Waiters(ClrRuntime runtime, IEnumerable<ulong> events, CancellationToken cancellationToken)
    {
        HashSet<ulong> wanted = [.. events];
        Dictionary<ulong, ClrThread> waiters = [];
        foreach (ClrThread thread in runtime.Threads)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!thread.IsAlive)
            {
                continue;
            }

            foreach (ClrStackRoot root in ThreadWalk.Roots(thread))
            {
                if (wanted.Contains(root.Object.Address))
                {
                    waiters.TryAdd(root.Object.Address, thread);
                }
            }
        }

        return waiters;
    }

    private static AsyncFrame LeafFrame(ClrObject leaf, RuntimeAsyncCall? call, bool live, ClrThread? thread) => ObjectFrame(leaf, LeafKind(leaf) ?? AsyncFrameKind.Other, live) with
    {
        Awaits = call?.Awaited is { IsNull: false, IsValid: true } awaited ? ClrMapping.Reference(awaited) : null,
        Resumes = call is not null ? ClrMapping.Reference(call.Task)
            : LeafKind(leaf) == AsyncFrameKind.RuntimeAsyncContinuation && leaf.TryReadObjectField("RuntimeAsyncTask", out ClrObject resumed) ? ClrMapping.Reference(resumed)
            : null,
        SuspendedMethods = call?.Methods.Count,
        WaitingThread = thread is null ? null : ClrMapping.Thread(thread),
    };

    private static AsyncFrame MethodFrame(SuspendedMethod method, bool live) => ObjectFrame(method.Continuation, AsyncFrameKind.RuntimeAsyncMethod, live) with
    {
        Method = method.Name,
        State = method.State,
    };

    // A frame that is not a task.
    private static AsyncFrame ObjectFrame(ClrObject obj, AsyncFrameKind kind, bool live) => new()
    {
        Depth = 0,
        Address = Hex.Address(obj.Address),
        Type = obj.Type?.DisplayName ?? HeapGraph.UnknownType,
        MethodTable = Hex.Address(obj.Type?.MethodTable ?? 0),
        Kind = kind,
        Method = null,
        StateMachineType = null,
        State = null,
        StateFlags = null,
        Status = null,
        Flags = [],
        OtherFlags = null,
        Awaiter = null,
        Awaits = null,
        Resumes = null,
        SuspendedMethods = null,
        Live = live,
        Wait = null,
        WaitingThread = null,
        Repeated = false,
    };

    private static AsyncFrame Frame(ClrObject task, RuntimeAsyncCall? call, bool live)
    {
        string name = task.Type?.DisplayName ?? HeapGraph.UnknownType;
        int flags = ClrTasks.State(task) ?? 0;
        ClrTasks.Awaiter? awaiter = ClrTasks.CurrentAwaiter(task, flags);
        string? stateMachineType = ClrTasks.StateMachineType(name);
        AsyncFrameKind kind = KindOf(task, name, flags, stateMachineType is not null);
        return new AsyncFrame
        {
            Depth = 0,
            Address = Hex.Address(task.Address),
            Type = name,
            MethodTable = Hex.Address(task.Type?.MethodTable ?? 0),
            Kind = kind,
            Method = stateMachineType is not null ? ClrTasks.AsyncMethod(name) : call is { Methods: [.., var outermost] } ? outermost.Name : ClrTasks.Origin(task),
            StateMachineType = stateMachineType,
            State = stateMachineType is not null ? ClrTasks.StateMachineState(task) : null,
            StateFlags = flags,
            Status = ClrTasks.Status(flags),
            Flags = ClrTasks.Flags(flags, out int other),
            OtherFlags = other == 0 ? null : Hex.Address((uint)other),
            Awaiter = awaiter is { } a ? new AsyncAwaiter(a.Field, Hex.Address(a.Address), Hex.Address(a.Type.MethodTable), a.Type.DisplayName ?? HeapGraph.UnknownType) : null,
            Awaits = awaiter is { Awaited: { IsNull: false } awaited } ? ClrMapping.Reference(awaited) : null,
            Resumes = null,
            SuspendedMethods = null,
            Live = live,
            Wait = null,
            WaitingThread = null,
            Repeated = false,
        };
    }

    private static AsyncFrameKind KindOf(ClrObject task, string name, int flags, bool stateMachine) => name switch
    {
        _ when stateMachine => AsyncFrameKind.StateMachine,
        _ when task.Type is { } type && ClrTasks.IsRuntimeAsyncTask(type) => AsyncFrameKind.RuntimeAsync,
        "System.Threading.SemaphoreSlim+TaskNode" => AsyncFrameKind.SemaphoreWait,
        _ when name.StartsWith("System.Threading.Tasks.Task+WhenAllPromise", StringComparison.Ordinal) => AsyncFrameKind.WhenAll,
        _ when name.StartsWith("System.Threading.Tasks.Task+WhenAnyPromise", StringComparison.Ordinal) ||
            name.StartsWith("System.Threading.Tasks.Task+TwoTaskWhenAnyPromise", StringComparison.Ordinal) => AsyncFrameKind.WhenAny,
        _ when name.StartsWith("System.Threading.Tasks.Task+DelayPromise", StringComparison.Ordinal) => AsyncFrameKind.Delay,
        _ when task.TryReadObjectField("m_action", out ClrObject action) && action.IsValid => AsyncFrameKind.Delegate,
        _ when (flags & ClrTasks.Promise) != 0 && (name == ClrTasks.TaskType || name.StartsWith($"{ClrTasks.TaskType}<", StringComparison.Ordinal)) => AsyncFrameKind.Promise,
        _ => AsyncFrameKind.Other,
    };
}
