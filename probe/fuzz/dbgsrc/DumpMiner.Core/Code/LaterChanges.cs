// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection.Emit;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>What can have been put into a field or an element since the code read it.</summary>
internal enum LaterChange
{
    /// <summary>Nothing.</summary>
    None,

    /// <summary>Something, but only when it was null, as where code makes an object the first time that it is asked for: what is null now was null then.</summary>
    WhenNull,

    /// <summary>Anything.</summary>
    Any,
}

/// <summary>
/// Tells whether code that ran after a field or an element was read can have put something else there: the dump then does not
/// show what the code got. A step of an iterator, for one, reads an item by an index that it raises before it uses the item.
/// </summary>
internal sealed class LaterChanges(CodeReader code, Func<ILMethod, ILFlow?> flows, Func<CodePlace, DumpValue> read)
{
    // How many calls lead from the code to one that changes something, before any is taken to do so.
    private const int MaxCalls = 6;

    private readonly Dictionary<(ILFlow Flow, int At, CrashFrame Frame, (ulong, int) What, ulong? Of), LaterChange> _since = [];
    private readonly Dictionary<(ILMethod Method, (ulong, int) What), LaterChange> _anywhere = [];
    private readonly Dictionary<(ILFlow Flow, int At, (ulong, int) What), LaterChange> _changes = [];
    private readonly Dictionary<(CrashFrame Frame, int At, bool IsLocal, int Index), bool> _written = [];

    // The methods being looked through, and whether one of them was met again since the first.
    private readonly HashSet<ILMethod> _running = [];
    private bool _isCut;

    // The fields and the elements whose objects are being compared: one can be read from what another one is stored to.
    private readonly HashSet<(ILFlow Flow, int At)> _open = [];

    /// <summary>The frames that a frame of the stack leads to, down to the one that failed; null when nothing tells them.</summary>
    public Func<CrashFrame, IEnumerable<CrashFrame>>? CalledBy { get; set; }

    /// <summary>What can have changed a field or an element between where the code read it and where the thread stopped.</summary>
    /// <param name="place">The field or the element, where the code reads it.</param>
    public LaterChange Since(CodePlace place)
    {
        if (!place.Scope.HasFrame || place.Expression is not (ILField { At: >= 0 } or ILElement { At: >= 0 }))
        {
            return LaterChange.None;
        }

        CodeMember? field = (place.Expression as ILField)?.Field;
        if (field is { IsReadOnly: true } && !place.Scope.Flow.Method.Member.IsConstructor)
        {
            return LaterChange.None;
        }

        if (Environment.GetEnvironmentVariable("OFFCH") is not null) { return LaterChange.None; }
        if (!_open.Add((place.Scope.Flow, place.Expression.At)))
        {
            return LaterChange.Any;
        }

        ulong? holder = place.Expression switch
        {
            ILField { Field.OfStruct: false, Target: { } target } => ObjectOf(place.With(target)),
            ILElement { Array: var array } => ObjectOf(place.With(array)),
            _ => null,
        };
        (CodeScope Scope, int At) from = (place.Scope, place.Expression.At);
        LaterChange change = Since(from.Scope, from.At, field, holder);
        while (change != LaterChange.Any && from.Scope.Caller is { } caller)
        {
            from = (caller, from.Scope.CalledAt);
            change = Most(change, Since(from.Scope, from.At, field, holder));
        }

        _open.Remove((place.Scope.Flow, place.Expression.At));
        return Most(change, Most(CalledBy?.Invoke(place.Scope.Frame).Select(f => In(f, field)) ?? []));
    }

    /// <summary>Whether the code wrote a variable of a frame between where it read it and where the frame stopped.</summary>
    /// <param name="place">The variable, where the code reads it.</param>
    public bool IsWritten(CodePlace place)
    {
        if (place is not { Expression: ILArgument { At: >= 0 } or ILLocal { At: >= 0 }, Scope: { Caller: null, HasFrame: true } scope })
        {
            return false;
        }

        ILExpression variable = place.Expression;
        var key = (scope.Frame, variable.At, variable is ILLocal, variable is ILLocal local ? local.Index : ((ILArgument)variable).Index);
        if (!_written.TryGetValue(key, out bool written))
        {
            written = scope.Flow.Between(variable.At, scope.Frame.Stopped, !scope.Frame.Faulted).Any(i => scope.Flow.Writes(i, variable));
            _written.Add(key, written);
        }

        return written;
    }

    private static (ulong, int) KeyOf(CodeMember? field) => field switch
    {
        null => default,
        { Definition: (var module, _, var handle) } => (module.Address, MetadataTokens.GetToken(handle)),
        _ => (1, HashCode.Combine(field.Type, field.Name)),
    };

    // The address of an object, or an array, as the dump has it; null when it does not show that.
    private ulong? ObjectOf(CodePlace place) => read(place) is { IsStale: false, Object: var address } ? address : null;

    private static LaterChange Most(LaterChange one, LaterChange other) => one > other ? one : other;

    private static LaterChange Most(IEnumerable<LaterChange> changes)
    {
        LaterChange most = LaterChange.None;
        foreach (LaterChange change in changes)
        {
            most = Most(most, change);
            if (most == LaterChange.Any)
            {
                break;
            }
        }

        return most;
    }

    private LaterChange Since(CodeScope scope, int at, CodeMember? field, ulong? holder)
    {
        var key = (scope.Flow, at, scope.Frame, KeyOf(field), holder);
        if (!_since.TryGetValue(key, out LaterChange change))
        {
            change = Most(scope.Flow.Between(at, scope.Caller is null ? scope.Frame.Stopped : null, !scope.Frame.Faulted).Where(i => MayChange(scope.Flow, i) && !IsOfAnother(i)).Select(i => ChangeAt(scope.Flow, i, field)));
            if (change != LaterChange.None && Environment.GetEnvironmentVariable("DMDBG14") is not null) { Console.Error.WriteLine($"  chg {change} {scope.Flow.Method.Member} at {at} field {field} by {string.Join(",", scope.Flow.Between(at, scope.Caller is null ? scope.Frame.Stopped : null, !scope.Frame.Faulted).Where(i => Change(scope.Flow, i, field, 0) != LaterChange.None).Select(i => $"{i} {scope.Flow.Method.Operations[i].Code} {scope.Flow.CallAt(i)?.Method}"))}"); }
            _since[key] = change;
        }

        return change;

        // Whether the code stores to another object than the one that the field or the element was read from.
        bool IsOfAnother(int index) => holder is not null && scope.Flow.Method.Operations[index].Code?.Name is "stfld" or ['s', 't', 'e', 'l', 'e', 'm', ..]
            && ObjectOf(new CodePlace(scope, scope.Flow.Inputs(index)[0])) is { } other && other != holder;
    }

    // What a frame ran before it stopped can have changed.
    private LaterChange In(CrashFrame called, CodeMember? field)
    {
        if (called.Flow is not { } flow)
        {
            return CodeReader.IsOfProgram(called.Method.Type.Module) ? LaterChange.Any : LaterChange.None;
        }

        var key = (flow, -1, called, KeyOf(field), (ulong?)null);
        if (!_since.TryGetValue(key, out LaterChange change))
        {
            change = Most(flow.Between(-1, called.Stopped, !called.Faulted).Where(i => MayChange(flow, i)).Select(i => ChangeAt(flow, i, field)));
            _since.Add(key, change);
        }

        return change;
    }

    // Whether an operation can put something into a field or an element: one that stores gives nothing back.
    private static bool MayChange(ILFlow flow, int at) => flow.Method.Operations[at].Code is { } code
        && (code.FlowControl == FlowControl.Call || (code.StackBehaviourPush == StackBehaviour.Push0 && code.FlowControl == FlowControl.Next));

    private LaterChange ChangeAt(ILFlow flow, int at, CodeMember? field)
    {
        if (!_changes.TryGetValue((flow, at, KeyOf(field)), out LaterChange change))
        {
            change = Change(flow, at, field, 0);
            _changes.Add((flow, at, KeyOf(field)), change);
        }

        return change;
    }

    // What an operation can do to the field of any object, or, without a field, to an element of any array. An object that the
    // code makes there is not the one that was read.
    private LaterChange Change(ILFlow flow, int at, CodeMember? field, int calls)
    {
        if (flow.Method.Operations[at].Code is not { } operation)
        {
            return LaterChange.None;
        }

        ImmutableArray<ILExpression> inputs = flow.Inputs(at);
        return operation.Name switch
        {
            "stfld" or "stsfld" => field is null || flow.FieldAt(at)?.Is(field) == false || (operation == OpCodes.Stfld && IsNew(flow, inputs[0])) ? LaterChange.None
                : flow.FieldAt(at) is { } stored && flow.RunsWhenNull(at, new ILField(at, operation == OpCodes.Stfld ? inputs[0] : null, stored)) ? LaterChange.WhenNull
                : LaterChange.Any,
            ['s', 't', 'e', 'l', 'e', 'm', ..] => AnyIf(field is null && !IsNew(flow, inputs[0])),
            "stobj" or "initobj" or ['s', 't', 'i', 'n', 'd', ..] => AnyIf(IsTo(flow, inputs[0], field)),
            "calli" or "cpobj" or "cpblk" or "initblk" => LaterChange.Any,
            _ => flow.CallAt(at) is { } call ? Change(flow, call, field, calls) : LaterChange.None,
        };
    }

    private static LaterChange AnyIf(bool changes) => changes ? LaterChange.Any : LaterChange.None;

    private LaterChange Change(ILFlow flow, ILCall call, CodeMember? field, int calls)
    {
        CodeMember method = call.Method;
        int first = method.IsStatic || call.Creates ? 0 : 1;
        if (method.IsPlainRead || (method.Type == "System.Runtime.CompilerServices.Unsafe" && !method.Name.StartsWith("Write", StringComparison.Ordinal) && !method.Name.StartsWith("Copy", StringComparison.Ordinal) && !method.Name.StartsWith("Init", StringComparison.Ordinal)))
        {
            return LaterChange.None;
        }

        if (method.Parameters.Index().Any(p => p.Item.IsRef && p.Index + first < call.Arguments.Length && IsTo(flow, call.Arguments[p.Index + first], field)))
        {
            return LaterChange.Any;
        }

        bool ofProgram = method.Definition is not (var module, _, _) || CodeReader.IsOfProgram(module);
        bool overridden = call.ByObject && (method.CallsDelegate || (method.IsVirtual && code.MayOverride(method)));
        if ((overridden || !ofProgram) && call.ByObject
            && method.Name is "ToString" or "Equals" or "GetHashCode" or "CompareTo" or "Compare" or "get_Current" or "get_Count" or "Dispose")
        {
            return LaterChange.None;
        }

        if (overridden)
        {
            return LaterChange.Any;
        }

        // An async method leaves its code to the state machine that it starts.
        if (method.Name == "Start" && method.Type.StartsWith("System.Runtime.CompilerServices.", StringComparison.Ordinal))
        {
            return calls < MaxCalls && Started(method) is { } started ? Change(started, field, calls + 1) : LaterChange.Any;
        }

        if (!ofProgram)
        {
            // Code of .NET changes what the program declares only through a delegate or an object with code of the program.
            if (field?.Definition is (var declaring, _, _) && CodeReader.IsOfProgram(declaring))
            {
                return AnyIf(method.Parameters.Any(p => code.MayRunProgram(p.Type)));
            }

            // What it changes of its own is of the objects that it gets.
            if (method.Type is "System.String" or "System.Object" or "System.Type" or "System.Math" or "System.Text.StringBuilder" or "System.Runtime.CompilerServices.DefaultInterpolatedStringHandler"
                || (method.IsStatic && method.Parameters.All(static p => p.Type.Kind.IsPrimitive || p.Type.Kind is ClrElementType.String)))
            {
                return LaterChange.None;
            }
        }

        // What it does before it throws is to make the exception.
        return calls >= MaxCalls || code.Method(method) is not { } body ? LaterChange.Any
            : ofProgram || body.CanReturn ? Change(body, field, calls + 1)
            : LaterChange.None;
    }

    private ILMethod? Started(CodeMember start) => start.OfMethod is [{ Token: not 0 } machine] && code.Reader(machine.Module) is { } reader
        && code.Definition(machine.Module, reader, MetadataTokens.EntityHandle(machine.Token)) is (var module, var defining, var type) && code.OfStateMachine(module, defining, type) is { } step
            ? code.Method(step) : null;

    private LaterChange Change(ILMethod body, CodeMember? field, int calls)
    {
        if (_anywhere.TryGetValue((body, KeyOf(field)), out LaterChange change))
        {
            return change;
        }

        // One that calls itself changes nothing more by that.
        if (!_running.Add(body))
        {
            _isCut = true;
            return LaterChange.None;
        }

        change = flows(body) is { } flow ? Most(Enumerable.Range(0, body.Operations.Count).Select(i => Change(flow, i, field, calls))) : LaterChange.Any;
        _running.Remove(body);

        // What a method does that leads back to one of its callers is known once that one is.
        if (change == LaterChange.Any || !_isCut || _running.Count == 0)
        {
            _anywhere.Add((body, KeyOf(field)), change);
        }

        _isCut &= _running.Count > 0;
        return change;
    }

    // Whether an address can be the field's, or without one, an element's. What a parameter refers to counts where it is passed.
    private static bool IsTo(ILFlow flow, ILExpression address, CodeMember? field, int depth = 0) => address switch
    {
        ILAddress { Of: ILField of } => field is not null && of.Field.Is(field),
        ILAddress { Of: ILElement } => field is null,
        ILAddress or ILArgument => false,
        ILLocal when depth < MaxCalls => flow.Values(address, Math.Max(address.At, 0)).Any(v => v is null || IsTo(flow, v, field, depth + 1)),
        ILChoice { Values: var values } when depth < MaxCalls => values.Any(v => IsTo(flow, v, field, depth + 1)),
        _ => true,
    };

    // Whether the code makes an object or an array itself, or is the constructor of it.
    private static bool IsNew(ILFlow flow, ILExpression holder) => holder switch
    {
        ILCall { Creates: true } => true,
        ILOther { At: >= 0 and var at } => flow.Method.Operations[at].Code == OpCodes.Newarr,
        ILArgument { Index: 0 } => flow.Method.Member is { IsConstructor: true, IsStatic: false },
        ILLocal => flow.Values(holder, Math.Max(holder.At, 0)) is [{ } only] && only is ILCall { Creates: true } or ILOther && IsNew(flow, only),
        _ => false,
    };
}
