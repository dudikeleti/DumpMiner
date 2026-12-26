// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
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
    public const string RuntimeAsyncValueTaskContinuation = "System.Runtime.CompilerServices.AsyncHelpers+ValueTaskSourceContinuation";
    private const string RuntimeAsyncContinuation = "System.Runtime.CompilerServices.Continuation";

    // How a runtime-async call awaits a task: the task's continuation, which resumes the call's continuations.
    public const string RuntimeAsyncTaskContinuation = "System.Runtime.CompilerServices.RuntimeAsyncTaskContinuation";

    // A task that runs no code of its own and completes when its owner says so, as a TaskCompletionSource's does.
    public const int Promise = 0x400;

    public const int Started = 0x10000;
    private const int DelegateInvoked = 0x20000;
    public const int Faulted = 0x200000;
    public const int Canceled = 0x400000;
    private const int WaitingOnChildren = 0x800000;
    public const int RanToCompletion = 0x1000000;
    public const int Completed = RanToCompletion | Faulted | Canceled;

    // Set on the tasks that Task.Start never runs: promises, and continuations, which their antecedent starts.
    public const int WaitingForActivation = 0x2000000;

    public static bool IsTask(ClrType type) => type.DisplayName == TaskType || ClrMapping.DerivesFrom(type, TaskType);

    /// <summary>
    /// Whether a method, as a method subject names it, is the program's rather than .NET's own. A method that no module
    /// defines, such as the code of a compiled regular expression or a stub of the runtime, is not, whoever asked for it:
    /// stacks name it DynamicClass.Name, and ClrMD (dynamicClass).Name, or ILStubClass.Name in a dump that lacks the stub's
    /// own record.
    /// </summary>
    public static bool IsProgramMethod(string method) =>
        !method.StartsWith("System.", StringComparison.Ordinal) && !method.StartsWith("Microsoft.", StringComparison.Ordinal) &&
        !method.StartsWith("DynamicClass.", StringComparison.Ordinal) && !method.StartsWith("(dynamicClass).", StringComparison.Ordinal) &&
        !method.StartsWith("ILStubClass.", StringComparison.Ordinal) && !method.StartsWith("DomainBoundILStubClass.", StringComparison.Ordinal);

    /// <summary>
    /// Whether an object belongs to a call that runtime async runs, as .NET 11's own libraries are built: its task, or a
    /// continuation, which keeps the locals of one of its frames until it resumes. Such a call has no state machine box.
    /// </summary>
    public static bool IsRuntimeAsync(ClrType type) =>
        IsRuntimeAsyncTask(type) || IsRuntimeAsyncContinuation(type);

    /// <summary>Whether a type is the task of a call that runtime async runs, <c>AsyncHelpers+RuntimeAsyncTask&lt;T&gt;</c>.</summary>
    public static bool IsRuntimeAsyncTask(ClrType type) => type.DisplayName?.StartsWith(RuntimeAsyncTask, StringComparison.Ordinal) == true;

    /// <summary>Whether a type is a continuation of a runtime-async call, which keeps the locals of one of its methods.</summary>
    public static bool IsRuntimeAsyncContinuation(ClrType type) =>
        type.DisplayName is RuntimeAsyncContinuation or RuntimeAsyncValueTaskContinuation || ClrMapping.DerivesFrom(type, RuntimeAsyncContinuation);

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
        if (!type.IsArray && !(type.DisplayName?.StartsWith("System.Collections.Generic.List<", StringComparison.Ordinal) == true &&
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

    /// <summary>The first exception that a faulted task keeps; null when it did not fault, or keeps none.</summary>
    public static ClrException? Fault(ClrObject task) =>
        (State(task) & Faulted) is not (0 or null) &&
        task.TryReadObjectField("m_contingentProperties", out ClrObject contingent) && contingent.IsValid &&
        contingent.TryReadObjectField("m_exceptionsHolder", out ClrObject holder) && holder.IsValid
            ? FaultExceptions(holder).Select(static e => e.AsException()).FirstOrDefault()
            : null;

    /// <summary>
    /// The method a task runs, as a method subject names it: the async method of a state machine box, or the method of the
    /// delegate that <c>Task.Run</c>, <c>StartNew</c> or <c>ContinueWith</c> started. Null for a promise, such as the task of
    /// a <c>TaskCompletionSource</c>, which runs no code of its own, and for the task of a call that runtime async runs,
    /// whose delegate is the runtime's own: <see cref="RuntimeAsyncCalls"/> tells its methods.
    /// </summary>
    public static string? Origin(ClrObject task)
    {
        if (task.Type?.DisplayName is { } name && AsyncMethod(name) is { } asyncMethod)
        {
            return asyncMethod;
        }

        return task.Type is { } type && !IsRuntimeAsyncTask(type) && task.TryReadObjectField("m_action", out ClrObject action) && action.IsValid && action.IsDelegate &&
            ClrDelegates.Method(action) is { } method
            ? ClrMapping.MethodName(method)
            : null;
    }

    /// <summary>
    /// The async method a state machine box type runs, as a method subject names it; null for any other type. The box is
    /// <c>...AsyncStateMachineBox&lt;Namespace.Type+&lt;Method&gt;d__N&gt;</c> (or its debug variant), so the state machine
    /// type is the box's last generic argument. A method of a generic type has one name whatever its type arguments: it is
    /// one method of the program, and a call that runtime async runs does not tell which reference types it was made with.
    /// </summary>
    public static string? AsyncMethod(string boxTypeName) =>
        StateMachineType(boxTypeName) is { } stateMachine
            ? Subject.Method($"{WithoutTypeArguments(stateMachine)}.MoveNext").Id
            : null;

    /// <summary>
    /// A type's name without type arguments, its own and those of the types it is nested in:
    /// <c>Shop.Cache&lt;System.String&gt;+Entry</c> is <c>Shop.Cache+Entry</c>. What the compiler puts in angle brackets at
    /// the start of a name stays, as in <c>Shop.Cart+&lt;&gt;c</c>.
    /// </summary>
    internal static string WithoutTypeArguments(string type)
    {
        var name = new StringBuilder(type.Length);
        int next = 0;
        for (int i = 0; i < type.Length; i = next)
        {
            bool bracket = type[i] == '<';
            next = bracket ? AfterBrackets(type, i) : type.IndexOf('<', i) is > 0 and var open ? open : type.Length;
            bool typeArguments = bracket && i > 0 && type[i - 1] is not ('.' or '+');
            if (!typeArguments)
            {
                name.Append(type, i, next - i);
            }
        }

        return name.ToString();
    }

    // The index after the bracket that closes the one at start, or the length when none does.
    private static int AfterBrackets(string type, int start)
    {
        int depth = 0;
        for (int i = start; i < type.Length; i++)
        {
            depth += type[i] switch { '<' => 1, '>' => -1, _ => 0 };
            if (depth == 0)
            {
                return i + 1;
            }
        }

        return type.Length;
    }

    /// <summary>
    /// Full name of the state machine type a state machine box type runs, such as <c>App.Client+&lt;GetAsync&gt;d__5</c>, as
    /// SOS's <c>dumpasync</c> prints it; null for any other type.
    /// </summary>
    public static string? StateMachineType(string boxTypeName) =>
        BoxedStateMachine().Match(boxTypeName) is { Success: true } match ? match.Groups["stateMachine"].Value : null;

    /// <summary>
    /// The state of the state machine in a box (<c>&lt;&gt;1__state</c>): 0 or more while it awaits the await of that
    /// number, -1 before it starts or while it runs, -2 once it finished, and less in an async iterator that nothing asks
    /// for an item now; null when it cannot be read.
    /// </summary>
    public static int? StateMachineState(ClrObject box) =>
        StateMachineOf(box) is { } machine && machine.Type.GetFieldByName("<>1__state") is { ElementType: ClrElementType.Int32 } field
            ? field.Read<int>(machine.Address, machine.Interior)
            : null;

    /// <summary>
    /// The awaiter of the await that the state machine in a box is suspended at, chosen as SOS's <c>dumpasync</c> chooses
    /// it: <c>&lt;&gt;u__1</c> while it awaits the first await or has a single awaiter field, else the first awaiter field
    /// that is not all zeros, as the compiler clears an awaiter when the method resumes. Null while the method runs, once
    /// it finished, and when no awaiter field is in use.
    /// </summary>
    public static Awaiter? CurrentAwaiter(ClrObject box, int flags)
    {
        if ((flags & Completed) != 0 || StateMachineOf(box) is not { } machine ||
            machine.Type.GetFieldByName("<>1__state") is not { ElementType: ClrElementType.Int32 } stateField ||
            stateField.Read<int>(machine.Address, machine.Interior) is not (>= 0 and var state))
        {
            return null;
        }

        if (state == 0 || machine.Type.Fields.Count(f => f.Name is null || f.Name.StartsWith("<>u__", StringComparison.Ordinal)) == 1)
        {
            return machine.Type.GetFieldByName("<>u__1") is { } first ? AwaiterIn(machine, first) : null;
        }

        foreach (ClrInstanceField field in machine.Type.Fields)
        {
            if (field.Name?.StartsWith("<>u__", StringComparison.Ordinal) == true && InUse(machine, field) && AwaiterIn(machine, field) is { } awaiter)
            {
                return awaiter;
            }
        }

        return null;
    }

    private static bool InUse(StateMachine machine, ClrInstanceField field)
    {
        if (field.IsObjectReference)
        {
            return field.ReadObject(machine.Address, machine.Interior) is { IsNull: false };
        }

        if (field.Type is not { IsValueType: true } type || type.Heap.Runtime.DataTarget.DataReader is not { } reader)
        {
            return false;
        }

        byte[] bytes = new byte[Math.Max(0, Math.Min(type.StaticSize - (2 * reader.PointerSize), Room(machine.Type, field)))];
        return reader.Read(field.GetAddress(machine.Address, machine.Interior), bytes) == bytes.Length && bytes.AsSpan().ContainsAnyExcept((byte)0);
    }

    /// <summary>
    /// How many bytes a field has at most: up to the next field, or to the end of the type's fields. A generic struct can
    /// take fewer than its type here says: the data access library of .NET 10 for Windows gives no type for one over a
    /// primitive type, and the generic definition, which then stands for it, has the size it has over a reference type.
    /// </summary>
    internal static int Room(ClrType type, ClrInstanceField field)
    {
        int end = type.StaticSize - (2 * type.Heap.Runtime.DataTarget.DataReader.PointerSize);
        foreach (ClrInstanceField other in type.Fields)
        {
            if (other.Offset > field.Offset && other.Offset < end)
            {
                end = other.Offset;
            }
        }

        return end - field.Offset;
    }

    private static Awaiter? AwaiterIn(StateMachine machine, ClrInstanceField field)
    {
        if (field.Name is not { } name)
        {
            return null;
        }

        if (field.IsObjectReference)
        {
            return field.ReadObject(machine.Address, machine.Interior) is { IsValid: true, IsNull: false, Type: { } objectType } awaiter
                ? new Awaiter(name, awaiter.Address, objectType, AwaitedBy(objectType, awaiter.Address, interior: false))
                : null;
        }

        if (field.Type is not { IsValueType: true } type)
        {
            return null;
        }

        ulong address = field.GetAddress(machine.Address, machine.Interior);
        return new Awaiter(name, address, type, AwaitedBy(type, address, interior: true));
    }

    // TaskAwaiter and ConfiguredTaskAwaiter hold their task in m_task; ValueTaskAwaiter and ConfiguredValueTaskAwaiter hold
    // a ValueTask, whose _obj is its task or IValueTaskSource.
    private static ClrObject AwaitedBy(ClrType awaiter, ulong address, bool interior)
    {
        if (awaiter.GetFieldByName("m_task") is { IsObjectReference: true } task)
        {
            return task.ReadObject(address, interior);
        }

        return awaiter.GetFieldByName("_value") is { Type: { IsValueType: true } valueTask } value &&
            valueTask.GetFieldByName("_obj") is { IsObjectReference: true } obj
            ? obj.ReadObject(value.GetAddress(address, interior), interior: true)
            : default;
    }

    /// <summary>The state machine of a call of an async method: the one in the runtime's box, or the object itself when it is one.</summary>
    internal static StateMachine? StateMachineIn(ClrObject call) =>
        StateMachineOf(call) ?? (call.Type?.GetFieldByName("<>1__state") is not null ? new StateMachine(call.Type, call.Address, Interior: false) : null);

    // A box's StateMachine field holds the state machine: a struct in a release build, an object in a debug one.
    private static StateMachine? StateMachineOf(ClrObject box)
    {
        if (box.Type?.GetFieldByName("StateMachine") is not { } field)
        {
            return null;
        }

        if (field.IsObjectReference)
        {
            return field.ReadObject(box.Address, interior: false) is { IsValid: true, IsNull: false, Type: { } type } machine
                ? new StateMachine(type, machine.Address, Interior: false)
                : null;
        }

        return field.Type is { IsValueType: true } structType ? new StateMachine(structType, field.GetAddress(box.Address), Interior: true) : null;
    }

    /// <summary>The status of a task, as <c>Task.Status</c> derives it from its state flags.</summary>
    public static AsyncTaskStatus Status(int flags) =>
        (flags & Faulted) != 0 ? AsyncTaskStatus.Faulted :
        (flags & Canceled) != 0 ? AsyncTaskStatus.Canceled :
        (flags & RanToCompletion) != 0 ? AsyncTaskStatus.RanToCompletion :
        (flags & WaitingOnChildren) != 0 ? AsyncTaskStatus.WaitingForChildrenToComplete :
        (flags & DelegateInvoked) != 0 ? AsyncTaskStatus.Running :
        (flags & Started) != 0 ? AsyncTaskStatus.WaitingToRun :
        (flags & WaitingForActivation) != 0 ? AsyncTaskStatus.WaitingForActivation :
        AsyncTaskStatus.Created;

    /// <summary>The flags set in a task's state flags, lowest bit first; <paramref name="other"/> gets the bits no flag names.</summary>
    public static IReadOnlyList<TaskStateBit> Flags(int flags, out int other)
    {
        List<TaskStateBit> set = [];
        other = flags;
        foreach ((int bit, TaskStateBit flag) in FlagBits)
        {
            if ((flags & bit) != 0)
            {
                set.Add(flag);
                other &= ~bit;
            }
        }

        return set;
    }

    private static readonly (int Bit, TaskStateBit Flag)[] FlagBits =
    [
        (0x1, TaskStateBit.PreferFairness),
        (0x2, TaskStateBit.LongRunning),
        (0x4, TaskStateBit.AttachedToParent),
        (0x8, TaskStateBit.DenyChildAttach),
        (0x10, TaskStateBit.HideScheduler),
        (0x40, TaskStateBit.RunContinuationsAsynchronously),
        (0x200, TaskStateBit.ContinuationTask),
        (Promise, TaskStateBit.PromiseTask),
        (0x1000, TaskStateBit.LazyCancellation),
        (0x2000, TaskStateBit.QueuedByRuntime),
        (0x4000, TaskStateBit.DoNotDispose),
        (Started, TaskStateBit.Started),
        (DelegateInvoked, TaskStateBit.DelegateInvoked),
        (0x40000, TaskStateBit.Disposed),
        (0x80000, TaskStateBit.ExceptionObservedByParent),
        (0x100000, TaskStateBit.CancellationAcknowledged),
        (Faulted, TaskStateBit.Faulted),
        (Canceled, TaskStateBit.Canceled),
        (WaitingOnChildren, TaskStateBit.WaitingOnChildren),
        (RanToCompletion, TaskStateBit.RanToCompletion),
        (WaitingForActivation, TaskStateBit.WaitingForActivation),
        (0x4000000, TaskStateBit.CompletionReserved),
        (0x10000000, TaskStateBit.WaitCompletionNotification),
        (0x20000000, TaskStateBit.ExecutionContextIsNull),
        (0x40000000, TaskStateBit.TaskScheduledWasFired),
    ];

    internal readonly record struct StateMachine(ClrType Type, ulong Address, bool Interior);

    /// <summary>The awaiter a state machine is suspended at.</summary>
    /// <param name="Field">The state machine's field that holds it, such as <c>&lt;&gt;u__1</c>.</param>
    /// <param name="Address">Where it is: inside the box for a struct, as SOS's <c>dumpasync</c> prints it, else the object.</param>
    /// <param name="Type">Its type.</param>
    /// <param name="Awaited">The task or value task source it holds.</param>
    internal readonly record struct Awaiter(string Field, ulong Address, ClrType Type, ClrObject Awaited);

    [GeneratedRegex(@"\+(?:DebugFinalizable)?AsyncStateMachineBox<(?<stateMachine>.+)>$", RegexOptions.ExplicitCapture)]
    private static partial Regex BoxedStateMachine();
}
