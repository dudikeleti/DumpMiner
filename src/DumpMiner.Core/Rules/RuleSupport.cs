// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Native;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>Wording and evidence that several built-in rules share, so they cite and name things the same way.</summary>
internal static class RuleSupport
{
    public const string NoThreadPoolThreads = "The process has no thread-pool threads.";

    /// <summary>The most threads that a sentence names all of.</summary>
    private const int MostThreadsNamed = 10;

    /// <summary>The threads that a sentence names when there are more than <see cref="MostThreadsNamed"/>.</summary>
    private const int FirstThreadsNamed = 5;

    // The exceptions that the search for what was null or zero looks into.
    private static readonly FrozenSet<string> ThrownForValues =
        FrozenSet.Create("System.NullReferenceException", "System.DivideByZeroException", "System.ArgumentNullException", "System.InvalidOperationException");

    /// <summary>The thread-pool worker and I/O completion threads.</summary>
    public static List<ThreadActivity> ThreadPoolThreads(this RuleContext context) =>
        [.. context.Stacks.Activities.Where(a => a.IsThreadPoolThread)];

    /// <summary>The methods that made the blocking calls of <paramref name="threads"/>, each once.</summary>
    public static IEnumerable<Subject> CallerSubjects(this RuleContext context, IEnumerable<ClrThread> threads) =>
        threads.Select(t => context.Stacks.ActivityOf(t)?.CallerName()).OfType<string>().Select(Subject.Method).Distinct();

    /// <summary>Links each of <paramref name="causes"/> to the finding it causes.</summary>
    public static IEnumerable<CausalLink> LinkTo(this IEnumerable<Finding> causes, Finding effect) =>
        causes.Select(c => new CausalLink { From = c.Id, To = effect.Id, Relation = CausalRelation.Causes });

    /// <summary>Adds the stack group of a live thread and returns its evidence ID; null for a thread that is not alive.</summary>
    public static string? AddStackOf(this RuleContext context, ClrThread thread) =>
        context.Stacks.GroupOf(thread) is { } group ? context.AddEvidence(group) : null;

    /// <summary>Adds the stack groups of threads, each once, in the order of the threads.</summary>
    public static List<string> AddStacksOf(this RuleContext context, IEnumerable<ClrThread> threads) =>
        [.. threads.Select(context.AddStackOf).OfType<string>().Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// The template <paramref name="format"/> with what the exception comes down to at its end: the exception that caused
    /// it, when it holds one, and what was null or zero, when that is known. It has an argument more for each, last, which
    /// <see cref="ReasonArguments"/> gives.
    /// </summary>
    public static CompositeFormat WithReason(CompositeFormat format, Reason reason) => WithReason(format, reason.Cause is not null, reason.Value?.Missing);

    /// <summary>Every template that <see cref="WithReason(CompositeFormat, Reason)"/> can make of these, but the templates themselves.</summary>
    public static IEnumerable<CompositeFormat> EachWithReason(params IEnumerable<CompositeFormat> formats) =>
        formats.SelectMany(static f => (CompositeFormat[])
        [
            WithReason(f, caused: false, MissingValue.Null),
            WithReason(f, caused: false, MissingValue.Zero),
            WithReason(f, caused: true, missing: null),
            WithReason(f, caused: true, MissingValue.Null),
            WithReason(f, caused: true, MissingValue.Zero),
        ]);

    /// <summary>The last arguments of a template that <see cref="WithReason(CompositeFormat, Reason)"/> made.</summary>
    public static MessageArgument[] ReasonArguments(Reason reason, string evidenceId) =>
    [
        .. reason.Cause is { } cause ? [new MessageArgument { Text = cause, EvidenceId = evidenceId }] : Array.Empty<MessageArgument>(),
        .. reason.Value is { } value ? [new MessageArgument { Text = value.Expression, EvidenceId = evidenceId }] : Array.Empty<MessageArgument>(),
    ];

    private static CompositeFormat WithReason(CompositeFormat format, bool caused, MissingValue? missing)
    {
        if (!caused && missing is null)
        {
            return format;
        }

        int next = format.MinimumArgumentCount;
        string cause = caused ? string.Create(CultureInfo.InvariantCulture, $", caused by {{{next++}}}") : "";
        string value = missing is { } what ? string.Create(CultureInfo.InvariantCulture, $": {{{next}}} was {(what == MissingValue.Zero ? "zero" : "null")}") : "";
        return CompositeFormat.Parse($"{format.Format.TrimEnd('.')}{cause}{value}.");
    }

    /// <summary>
    /// The frame that threw: the first managed frame outside the core library, so that a throw helper such as
    /// <c>ThrowHelper.ThrowArgumentException</c> does not hide the code that failed; the first managed frame when all are
    /// in the core library. Null when the dump has nothing of the name of that method.
    /// </summary>
    public static Frame? ThrowingFrame(ExceptionDetail exception) =>
        Thrower(exception.Frames.Where(static f => f.Kind == FrameKind.Managed), static f => ClrMapping.IsCoreLibrary(f.Module)) is { Name: not ExceptionFrame.Unnamed } frame ? frame : null;

    /// <summary>
    /// The method that threw, chosen as <see cref="ThrowingFrame"/> chooses its frame, read straight from the exception
    /// object for rules that look at many exceptions; named as a method subject names it.
    /// </summary>
    public static string? ThrowingMethod(ClrException exception, DacProcess? dac) => Thrower(exception, dac)?.Mapped is { } frame ? Subject.Method(frame.Name).Id : null;

    /// <summary>The frame of the method that <see cref="ThrowingMethod"/> names.</summary>
    public static ExceptionFrame? Thrower(ClrException exception, DacProcess? dac)
    {
        ExceptionFrame? first = null;
        foreach (ExceptionFrame frame in ExceptionStack.Read(exception, dac))
        {
            if (frame is { Frame.Method: null, Name: null })
            {
                continue;
            }

            if (!frame.InCoreLibrary)
            {
                return frame;
            }

            first ??= frame;
        }

        return first;
    }

    private static T? Thrower<T>(IEnumerable<T> frames, Func<T, bool> inCoreLibrary)
        where T : class
    {
        T? first = null;
        foreach (T frame in frames)
        {
            if (!inCoreLibrary(frame))
            {
                return frame;
            }

            first ??= frame;
        }

        return first;
    }

    /// <summary>The exceptions that threads are throwing because a value was null or zero, with the value.</summary>
    public static IEnumerable<(ExceptionEvidence Exception, FaultingValue Value)> MissingValues(RuleContext context) =>
        context.Runtime.Threads
            .Where(t => t.IsAlive && !context.EndedByFatalError(t))
            .Select(context.ExceptionOf)
            .OfType<ExceptionEvidence>()
            .Select(static e => (Exception: e, Reason.Of(e.Exception).Value))
            .Where(static e => e.Value is not null)
            .Select(static e => (e.Exception, e.Value!));

    /// <summary>
    /// Evidence that what was null or zero for the exceptions of a finding was not looked for, as neither the dump nor this
    /// machine has the code that would show it, or that the search ended with an error of DumpMiner; none when it was.
    /// </summary>
    public static IEnumerable<string> ValueNotSearched(RuleContext context, params IReadOnlyList<ExceptionDetail> exceptions)
    {
        ExceptionDetail[] thrown = [.. exceptions.Select(static e => e.Chain().Last())];
        string value = thrown[0].Type == "System.DivideByZeroException" ? "zero" : "null";
        if (context.MissingFileOf(thrown[0]) is { } file)
        {
            yield return context.AddEvidence(new CounterEvidence
            {
                Title = $"What was {value} was not looked for: neither the dump nor this machine has the code of {file}, which would show it",
                Name = "values-not-looked-for",
                Value = 1,
                Unit = CounterUnit.Count,
            });
        }

        string[] errors = [.. thrown.Select(context.SearchErrorOf).OfType<string>()];
        if (errors is [var error, ..])
        {
            yield return context.AddEvidence(new CounterEvidence
            {
                Title = string.Create(CultureInfo.InvariantCulture, $"What was {value} was not found{(thrown.Length > 1 ? $" for {errors.Length} of {thrown.Length} exceptions" : "")}: the search ended with an error in DumpMiner itself ({error})"),
                Name = CounterEvidence.FailedSearches,
                Value = errors.Length,
                Unit = CounterUnit.Count,
            });
        }
    }

    /// <summary>
    /// What to say when threads throw exceptions for a null or a zero and nothing was found out about it, as a damaged dump
    /// lacks a part of the exception, or neither the dump nor this machine has the code that would show which value it was;
    /// null when there is no such exception.
    /// </summary>
    public static Inconclusive? ValuesNotSearched(RuleContext context)
    {
        // A dump whose fields are in files that this machine lacks is not damaged.
        ClrThread[] lost = context.Session is { LacksFields: true } ? [] : [.. ThrowingForValues(context, LacksWhatFailed)];
        if (lost.Length > 0)
        {
            return new Inconclusive(
                OutcomeReason.DumpDamaged,
                $"The dump is damaged: it lacks the stack or the cause of the exception that {(lost is [var one] ? $"thread {Id(one)} throws" : $"{lost.Length} threads throw")}, so whether a null or a zero is behind it is not known.");
        }

        (ClrThread Thread, string File)[] throwing =
        [
            .. context.Runtime.Threads
                .Where(t => t.IsAlive && !context.EndedByFatalError(t))
                .Select(t => (Thread: t, File: context.ExceptionOf(t) is { } exception ? context.MissingFileOf(exception.Exception.Chain().Last()) : null))
                .Where(static t => t.File is not null)
                .Select(static t => (t.Thread, t.File!)),
        ];
        return throwing.Length == 0 ? null : new Inconclusive(
            OutcomeReason.ImageNotFound,
            (throwing is [var only] ? $"Thread {Id(only.Thread)} throws an exception for a null or a zero" : $"{Count(throwing.Length, "thread", "threads")} throw exceptions for a null or a zero")
            + $", but neither the dump nor this machine has the code of {List([.. throwing.Select(static t => t.File).Distinct()])}, which would show which value it was.");
    }

    /// <summary>Whether a thread throws an exception that can be of a null or a zero, or that lost what caused it.</summary>
    public static bool MayThrowForValue(RuleContext context) => ThrowingForValues(context, static _ => true).Any();

    private static IEnumerable<ClrThread> ThrowingForValues(RuleContext context, Func<ClrException, bool> which) => context.Runtime.Threads
        .Where(t => t.IsAlive && !context.EndedByFatalError(t) && t.LastThrown is { } thrown && CauseOf(thrown) is var cause
            && (cause.LostItsCause || ThrownForValues.Contains(cause.Type.DisplayName ?? "")) && which(cause));

    // Whether a damaged dump lost where the exception was thrown, or what caused it.
    private static bool LacksWhatFailed(ClrException exception) => exception.LostItsCause || ExceptionStack.IsLost(exception);

    private static ClrException CauseOf(ClrException exception)
    {
        for (int depth = 0; depth < ClrMapping.MaxInnerExceptionDepth && exception.Held is { } cause; depth++)
        {
            exception = cause;
        }

        return exception;
    }

    /// <summary>
    /// Whether a frame's method, named as <see cref="ClrMapping.MethodName"/> names it, is the program's: outside .NET's
    /// namespaces and modules, which also hold methods outside those namespaces, such as System.Net.Sockets' Interop+Sys.
    /// A method the dump cannot name, its type or its own name being "?", may be anyone's, and stacks that differ only in
    /// such methods look the same, so it is not.
    /// </summary>
    public static bool IsProgramFrame(string method, string? module) =>
        ClrTasks.IsProgramMethod(method) && !method.StartsWith("?.", StringComparison.Ordinal) && !method.EndsWith(".?", StringComparison.Ordinal) &&
        (module is null || !IsDotNetModule(module));

    /// <summary>Whether a file, by its name, is a part of .NET or one of Microsoft's libraries for it.</summary>
    public static bool IsDotNetModule(string module) =>
        module.StartsWith("System.", StringComparison.OrdinalIgnoreCase) || module.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
        module.Equals("mscorlib.dll", StringComparison.OrdinalIgnoreCase) || module.Equals("netstandard.dll", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// What other code must do before the thread goes on, as a sentence says it after "waits for"; null when the thread
    /// waits for no other code that the dump shows.
    /// </summary>
    public static string? WaitsForOther(ThreadActivity? activity) => activity?.WaitsFor switch
    {
        WaitTarget.Task => "a task",
        WaitTarget.Signal => "a signal",
        WaitTarget.Thread => "another thread to end",
        _ => null,
    };

    /// <summary>The managed thread ID as message text.</summary>
    public static string Id(ClrThread thread) => thread.ManagedThreadId.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The managed thread IDs of <paramref name="threads"/> as a sentence names them: all when they are few, as in
    /// "4, 5 and 6", and otherwise the first ones and how many more there are, as in "4, 5, 6, 7, 8 and 395 others".
    /// </summary>
    public static string Threads(IEnumerable<ClrThread> threads) => Threads([.. threads.Select(static t => t.ManagedThreadId)]);

    /// <inheritdoc cref="Threads(IEnumerable{ClrThread})"/>
    public static string Threads(IReadOnlyCollection<int> ids)
    {
        IEnumerable<int> named = ids.Count > MostThreadsNamed ? ids.Take(FirstThreadsNamed) : ids;
        string[] items = [.. named.Select(static id => id.ToString(CultureInfo.InvariantCulture))];
        return List(ids.Count > MostThreadsNamed ? [.. items, string.Create(CultureInfo.InvariantCulture, $"{ids.Count - FirstThreadsNamed} others")] : items);
    }

    /// <summary>Joins items as a sentence does: "4", "4 and 5", "4, 5 and 6".</summary>
    public static string List(IReadOnlyList<string> items) => items switch
    {
        [] => "",
        [var only] => only,
        _ => $"{string.Join(", ", items.Take(items.Count - 1))} and {items[^1]}",
    };

    /// <summary>
    /// The sentence, with a leading space, that counts the threads blocked on a lock that could not be identified;
    /// empty when there are none. <paramref name="more"/> says that other waiting threads were counted before.
    /// </summary>
    public static string UnidentifiedLockWaits(LockTable locks, bool more) => locks.UnknownWaiters.Count == 0
        ? ""
        : $" The lock that {Count(locks.UnknownWaiters.Count, more ? "more thread waits" : "thread waits", more ? "more threads wait" : "threads wait")} for could not be identified.";

    /// <summary>
    /// Whether the thread runs managed code, or native code that managed code called, that its stack does not show: it may (see
    /// <see cref="ThreadActivity.MayRunUnseenCode"/>), and its native frames do not show that it runs none.
    /// </summary>
    public static bool RunsUnseenCode(RuleContext context, ThreadActivity activity, CancellationToken cancellationToken) =>
        activity.MayRunUnseenCode
        && !(context.Session is { } session && NativeStack.RunsNativeCodeOnly(session.NativeModules, session.Target.DataReader, context.Runtime, activity.Thread.OSThreadId, cancellationToken));

    /// <summary>
    /// The outcome of a rule that did not see what a thread runs (see <see cref="RunsUnseenCode"/>):
    /// <paramref name="which"/> says which thread, with its verb, and <paramref name="unchecked"/> what the rule did not
    /// check for that.
    /// </summary>
    public static Inconclusive UnseenCode(RuleContext context, string which, string @unchecked)
    {
        OutcomeReason reason = !NativeStack.Supports(context.Runtime.DataTarget.DataReader)
            ? OutcomeReason.PlatformNotSupported
            : context.HeapState.Shortfall(HeapAccess.Objects) ?? OutcomeReason.ImageNotFound;
        string why = reason == OutcomeReason.ImageNotFound
            ? "The dump lacks what names that code, as a dump with the heap that .NET 10 or an earlier version writes on Windows can; a full dump holds it."
            : "DumpMiner finds such code from native frames, in x64 dumps of Windows and Linux that hold the heap.";
        return new(reason, $"{which} managed code, or native code that managed code called, that the runtime's walk of the stack does not show, so {@unchecked} was not checked. {why}");
    }

    /// <summary>A count with its noun: "1 thread", "3 threads".</summary>
    public static string Count(long count, string singular, string plural) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {(count == 1 ? singular : plural)}");
}
