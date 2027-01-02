// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>
/// Tells from the program's IL whether what runs after a timer that fires once goes on and on: a callback that starts its
/// timer again, or an async method that awaits in a loop.
/// </summary>
internal sealed class RepeatingCode(DumpSession session, ClrRuntime runtime)
{
    // The calls from a callback to the one that starts its timer again: a helper's helper is far enough.
    private const int MaxCalls = 3;

    // The operations between the branch that tells whether an await is complete and the store of the state it waits in.
    private const int MaxToStore = 6;

    private const string State = "<>1__state";

    private readonly CodeReader _code = new(session, runtime);
    private readonly SortedSet<string> _missing = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(ulong Method, string Fields), bool?> _starts = [];
    private readonly Dictionary<(ulong Method, int Await), bool?> _loops = [];

    /// <summary>The program's files with the code that would have told, and that neither the dump nor this machine has.</summary>
    public IReadOnlyCollection<string> Missing => _missing;

    /// <summary>
    /// Whether a method starts a timer again that it finds in one of some fields or gets as an argument, itself or in a
    /// method of its class that it calls; null when neither the dump nor this machine has its code.
    /// </summary>
    public bool? StartsAgain(ClrMethod callback, IReadOnlySet<string> fields)
    {
        var key = (callback.MethodDesc, string.Join('|', fields.Order(StringComparer.Ordinal)));
        if (!_starts.TryGetValue(key, out bool? starts))
        {
            starts = Read(callback.Type.Module, () =>
                _code.Method(callback) is { } method ? StartsAgain(method, fields, MaxCalls, []) : _code.Lacks(callback) ? NotKnown(callback.Type.Module) : false);
            _starts.Add(key, starts);
        }

        return starts;
    }

    /// <summary>
    /// Whether a call of an async method waits at an await that the method comes to again when it goes on; null when
    /// neither the dump nor this machine has its code.
    /// </summary>
    public bool? WaitsInLoop(ClrObject call)
    {
        if (ClrTasks.StateMachineIn(call) is not { } machine)
        {
            return false;
        }

        if (MetadataNames.MissingFileOf(machine.Type) is not null)
        {
            return NotKnown(call);
        }

        if (machine.Type.GetFieldByName(State) is not { ElementType: ClrElementType.Int32 } field ||
            field.Read<int>(machine.Address, machine.Interior) is not (>= 0 and var state))
        {
            return false;
        }

        if (!_loops.TryGetValue((machine.Type.MethodTable, state), out bool? loops))
        {
            loops = Read(machine.Type.Module, () =>
                MoveNext(machine.Type.Module, machine.Type.MetadataToken) is { } method ? ILFlow.Of(_code, method) is { } flow && IsInLoop(flow, state)
                    : CodeReader.IsOfProgram(machine.Type.Module) ? NotKnown(machine.Type.Module) : false);
            _loops.Add((machine.Type.MethodTable, state), loops);
        }

        return loops;
    }

    /// <summary>The same for a method of the program that runtime async suspended.</summary>
    public bool? WaitsInLoop(SuspendedMethod suspended)
    {
        if (suspended is not { Method: { } method, IlOffset: { } offset } || !CodeReader.IsOfProgram(method.Type.Module))
        {
            return false;
        }

        if (!_loops.TryGetValue((method.MethodDesc, offset), out bool? loops))
        {
            loops = Read(method.Type.Module, () =>
                _code.Method(method) is not { } read ? _code.Lacks(method) ? NotKnown(method.Type.Module) : false
                    : ILFlow.Of(_code, read) is { } flow && Enumerable.Range(0, read.Operations.Count).LastOrDefault(i => read.Operations[i].Offset <= offset, -1) is >= 0 and var at && flow.Reaches(at, at));
            _loops.Add((method.MethodDesc, offset), loops);
        }

        return loops;
    }

    /// <summary>Adds the file with the async method of a call to <see cref="Missing"/>, as the answer to a question about its loop.</summary>
    public bool? NotKnown(ClrObject call) => ClrTasks.StateMachineIn(call) is { } machine ? NotKnown(machine.Type.Module) : null;

    // What the code tells, which is not known when the dump has damaged metadata of it.
    private bool? Read(ClrModule module, Func<bool?> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (DumpOrigin.IsDamage(ex))
        {
            return NotKnown(module);
        }
    }

    private bool? NotKnown(ClrModule module)
    {
        _missing.Add(CodeTarget.FileName(module));
        return null;
    }

    private static bool IsInLoop(ILFlow flow, int state)
    {
        IReadOnlyList<ILOperation> operations = flow.Method.Operations;
        for (int i = 0; i < operations.Count; i++)
        {
            // The method returns after it stored the state, so the branch before that, which every pass comes to, shows the loop.
            if (operations[i].Code == OpCodes.Stfld && flow.FieldAt(i)?.Name == State && flow.Inputs(i) is [_, ILConstant { Value: { } stored }] && Convert.ToInt64(stored, null) == state)
            {
                for (int before = i - 1; before >= Math.Max(0, i - MaxToStore); before--)
                {
                    if (operations[before].Code is { FlowControl: FlowControl.Cond_Branch })
                    {
                        return flow.Reaches(before, before);
                    }
                }
            }
        }

        return false;
    }

    private bool StartsAgain(ILMethod method, IReadOnlySet<string> fields, int calls, HashSet<int> seen)
    {
        if (!seen.Add(method.Token) || ILFlow.Of(_code, method) is not { } flow)
        {
            return false;
        }

        List<ILMethod> called = [];
        for (int i = 0; i < method.Operations.Count; i++)
        {
            if (flow.CallAt(i) is not { } call)
            {
                if (method.Operations[i].Code == OpCodes.Stfld && flow.FieldAt(i) is { } field && fields.Contains(field.Name) &&
                    flow.Inputs(i) is [_, ILCall { Creates: true, Method.Type: "System.Threading.Timer" or ClrTimers.TimersTimer }])
                {
                    return true;
                }
            }
            else if (Starts(call) && call.Argument(0) is { } timer && IsTimer(timer.Unconverted, fields))
            {
                return true;
            }
            else if (Outermost(call.Method.Type) == Outermost(method.Member.Type) && _code.Method(call.Method) is { } body)
            {
                called.Add(body);
            }
        }

        // What an async method does is in the MoveNext of its state machine.
        string machines = $"<{method.Member.Name}>d";
        foreach (TypeDefinitionHandle nested in method.Reader.GetTypeDefinition(method.Reader.GetMethodDefinition(method.Handle).GetDeclaringType()).GetNestedTypes())
        {
            if (method.Reader.StringComparer.StartsWith(method.Reader.GetTypeDefinition(nested).Name, machines) && MoveNext(method.Module, MetadataTokens.GetToken(nested)) is { } machine)
            {
                called.Add(machine);
            }
        }

        return calls > 0 && called.Exists(c => StartsAgain(c, fields, calls - 1, seen));
    }

    // Timeout.Infinite as the time a timer is due stops it, and so does Enabled = false.
    private static bool Starts(ILCall call) => (call.Method.Type, call.Method.Name) switch
    {
        ("System.Threading.Timer" or "System.Threading.ITimer", "Change") => call.Argument(1)?.Unconverted is not (ILConstant { Value: -1 or -1L or uint.MaxValue } or ILField { Field.Name: "InfiniteTimeSpan" }),
        (ClrTimers.TimersTimer, "Start") => true,
        (ClrTimers.TimersTimer, "set_Enabled") => call.Argument(1) is not ILConstant { Value: 0 or 0L },
        _ => false,
    };

    // The timer of a field, or the sender of its event.
    private static bool IsTimer(ILExpression expression, IReadOnlySet<string> fields) => expression switch
    {
        ILField field => fields.Contains(field.Field.Name),
        ILCast { Value: var value } => value.Unconverted is ILArgument { Index: > 0 } || IsTimer(value.Unconverted, fields),
        _ => false,
    };

    private ILMethod? MoveNext(ClrModule module, int type)
    {
        if (_code.Reader(module) is not { } reader || !TokenLookup.Has(reader, type))
        {
            return null;
        }

        foreach (MethodDefinitionHandle handle in reader.GetTypeDefinition((TypeDefinitionHandle)MetadataTokens.EntityHandle(type)).GetMethods())
        {
            if (reader.StringComparer.Equals(reader.GetMethodDefinition(handle).Name, "MoveNext"))
            {
                return _code.Method(module, reader, handle);
            }
        }

        return null;
    }

    private static string Outermost(string type) => type.IndexOf('+') is > 0 and var nested ? type[..nested] : type;
}
