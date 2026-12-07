// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Reads <c>System.Threading.Tasks.Task</c> objects: their state, the exceptions they hold, and the code they run. The
/// state bits are those of the runtime's <c>Task.m_stateFlags</c>, unchanged from .NET Framework 4.5 to .NET 11.
/// </summary>
internal static partial class ClrTasks
{
    public const string TaskType = "System.Threading.Tasks.Task";

    // Runtime async: the task of a call, the continuation that resumes a call awaiting a ValueTask, and the base type of
    // the continuations the runtime generates for each frame (named such as Continuation_48_0_6, with no namespace).
    private const string RuntimeAsyncTask = "System.Runtime.CompilerServices.AsyncHelpers+RuntimeAsyncTask";
    private const string RuntimeAsyncValueTaskContinuation = "System.Runtime.CompilerServices.AsyncHelpers+ValueTaskSourceContinuation";
    private const string RuntimeAsyncContinuation = "System.Runtime.CompilerServices.Continuation";

    // A task that runs no code of its own and completes when its owner says so, as a TaskCompletionSource's does.
    public const int Promise = 0x400;

    public const int Started = 0x10000;
    public const int Faulted = 0x200000;
    public const int Canceled = 0x400000;
    public const int RanToCompletion = 0x1000000;
    public const int Completed = RanToCompletion | Faulted | Canceled;

    // Set on the tasks that Task.Start never runs: promises, and continuations, which their antecedent starts.
    public const int WaitingForActivation = 0x2000000;

    public static bool IsTask(ClrType type) => type.Name == TaskType || ClrMapping.DerivesFrom(type, TaskType);

    /// <summary>Whether a method, as a method subject names it, is the program's rather than .NET's own.</summary>
    public static bool IsProgramMethod(string method) =>
        !method.StartsWith("System.", StringComparison.Ordinal) && !method.StartsWith("Microsoft.", StringComparison.Ordinal);

    /// <summary>
    /// Whether an object belongs to a call that runtime async runs, as .NET 11's own libraries are built: its task, or a
    /// continuation, which keeps the locals of one of its frames until it resumes. Such a call has no state machine box.
    /// </summary>
    public static bool IsRuntimeAsync(ClrType type) =>
        type.Name?.StartsWith(RuntimeAsyncTask, StringComparison.Ordinal) == true || type.Name == RuntimeAsyncValueTaskContinuation ||
        ClrMapping.DerivesFrom(type, RuntimeAsyncContinuation);

    /// <summary>
    /// The tasks <paramref name="obj"/> stands for: itself when it is a task, else the tasks in it when it is an array of
    /// tasks, as <c>Task.WhenAll</c> and <c>Task.WaitAll</c> keep them, or a <c>List&lt;T&gt;</c> of tasks; up to
    /// <paramref name="max"/> of them.
    /// </summary>
    public static IEnumerable<ClrObject> Held(ClrObject obj, int max)
    {
        if (obj.Type is not { } type)
        {
            return [];
        }

        if (IsTask(type))
        {
            return [obj];
        }

        ClrObject items = obj;
        if (!type.IsArray && !(type.Name?.StartsWith("System.Collections.Generic.List<", StringComparison.Ordinal) == true &&
            obj.TryReadObjectField("_items", out items)))
        {
            return [];
        }

        return items.Type?.ComponentType is { } component && IsTask(component) ? ClrCollections.Elements(items, max) ?? [] : [];
    }

    /// <summary>The task's state bits; null when they cannot be read.</summary>
    public static int? State(ClrObject task) => task.TryReadField("m_stateFlags", out int state) ? state : null;

    /// <summary>
    /// The exceptions a faulted task holds, from its <c>TaskExceptionHolder</c>: each one the task's code threw, in the
    /// order they were added. Each is kept in an <c>ExceptionDispatchInfo</c>: <c>_exception</c> on .NET,
    /// <c>m_Exception</c> on .NET Framework.
    /// </summary>
    public static IEnumerable<ClrObject> FaultExceptions(ClrObject holder)
    {
        if (!holder.TryReadObjectField("m_faultExceptions", out ClrObject list) || !list.IsValid ||
            !list.TryReadObjectField("_items", out ClrObject items) || items is not { IsValid: true, IsArray: true } ||
            !list.TryReadField("_size", out int size))
        {
            yield break;
        }

        ClrArray array = items.AsArray();
        for (int i = 0; i < Math.Min(size, array.Length); i++)
        {
            if (array.GetObjectValue(i) is { IsValid: true } info &&
                (info.TryReadObjectField("_exception", out ClrObject exception) || info.TryReadObjectField("m_Exception", out exception)) &&
                exception is { IsValid: true, IsException: true })
            {
                yield return exception;
            }
        }
    }

    /// <summary>
    /// The method a task runs, as a method subject names it: the async method of a state machine box, or the method of the
    /// delegate that <c>Task.Run</c>, <c>StartNew</c> or <c>ContinueWith</c> started. Null for a promise, such as the task of
    /// a <c>TaskCompletionSource</c>, which runs no code of its own.
    /// </summary>
    public static string? Origin(ClrObject task)
    {
        if (task.Type?.Name is { } name && AsyncMethod(name) is { } asyncMethod)
        {
            return asyncMethod;
        }

        return task.TryReadObjectField("m_action", out ClrObject action) && action.IsValid && action.IsDelegate &&
            action.AsDelegate().GetDelegateTarget()?.Method is { } method
            ? ClrMapping.MethodName(method)
            : null;
    }

    /// <summary>
    /// The async method a state machine box type runs, as a method subject names it; null for any other type. The box is
    /// <c>...AsyncStateMachineBox&lt;Namespace.Type+&lt;Method&gt;d__N&gt;</c> (or its debug variant), so the state machine
    /// type is the box's last generic argument, named as a stack names its <c>MoveNext</c>.
    /// </summary>
    public static string? AsyncMethod(string boxTypeName) =>
        BoxedStateMachine().Match(boxTypeName) is { Success: true } match
            ? Subject.Method($"{match.Groups["stateMachine"].Value}.MoveNext").Id
            : null;

    [GeneratedRegex(@"\+(?:DebugFinalizable)?AsyncStateMachineBox<(?<stateMachine>.+)>$", RegexOptions.ExplicitCapture)]
    private static partial Regex BoxedStateMachine();
}
