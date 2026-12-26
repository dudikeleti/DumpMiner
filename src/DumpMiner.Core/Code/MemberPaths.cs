// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;

namespace DumpMiner.Code;

/// <summary>A place that uses the member's value on a way through the method on which nothing found out whether there is one.</summary>
/// <param name="At">The operation of the method.</param>
/// <param name="Kind">How it uses the value.</param>
/// <param name="Input">Which of the operation's inputs is the value; -1 when it is inside one of them.</param>
/// <param name="To">The method that it passes the value to; null for any other use.</param>
internal sealed record UncheckedUse(int At, MemberUseKind Kind, int Input, CodeMember? To);

/// <summary>What the ways through one method show of a member.</summary>
/// <param name="Uses">The places that use its value without a check.</param>
/// <param name="Checks">Whether the method, or one that it calls, finds out whether the member has a value, or gives it one.</param>
/// <param name="Made">
/// For each operation that makes an object which has the member: whether some way through the method leaves it without a
/// value, and whether some way gives it one, or may.
/// </param>
internal sealed record MemberPathsResult(IReadOnlyList<UncheckedUse> Uses, bool Checks, IReadOnlyDictionary<int, (bool Left, bool Set)> Made);

/// <summary>
/// Follows the ways through a method for an object whose member has no value, and finds what then happens: which use of the
/// value nothing on the way there prevented, and whether an object that the method makes is left without one.
/// </summary>
/// <remarks>
/// The method runs on symbols. Of each object whose member it reads, both cases are followed: that it has a value, and that
/// it has none. A test goes only the way that agrees with what is known. A method that is given the value, or that can reach
/// the member, is followed too. Where the code cannot be known, such as a delegate or one of several overrides that can reach
/// the member, the way ends without a word: a check may be there.
/// </remarks>
internal sealed partial class MemberPaths
{
    // The member itself, and what an address or an element's place holds, in the numbers that stand for fields.
    private const int TheMember = 0;
    private const int Content = 1;

    // More operations than the flow of a method has, so that a number tells a method and one of its operations.
    private const int MaxOperations = 1 << 15;

    // The most operations followed in one method, with those that it calls.
    private const int MaxSteps = 60_000;

    // The most followed in one call: what a longer one does is not known, and one of the framework is taken to return.
    private const int MaxCalledSteps = 8_000;
    private const int MaxFrameworkSteps = 4_000;

    private const int MaxFrames = 6;

    private readonly CodeReader _code;
    private readonly CalledCode _called;
    private readonly MemberTarget _target;
    private readonly MemberScan _scan;
    private readonly ILFlow _flow;
    private readonly IReadOnlySet<int> _clears;
    private readonly SymbolTable _symbols = new();
    private readonly Dictionary<(ulong, EntityHandle), int> _members = [];
    private readonly Dictionary<string, int> _unresolved = [];
    private readonly Dictionary<ILMethod, int> _methods = [];
    private readonly Dictionary<UncheckedUse, UncheckedUse> _uses = [];
    private Dictionary<int, (bool Left, bool Set)> _made = [];
    private readonly HashSet<int> _ran = [];
    private readonly Dictionary<int, bool> _repeated = [];

    // Whether ways that differ only in which members are known to have a value go on as one, after those that do so for doubts.
    private readonly bool _joinsMore;

    // Where a value was first tested, and those that are tested in more than one place.
    private readonly Dictionary<int, int> _tested = [];
    private readonly HashSet<int> _retested = [];

    private int _steps;
    private int _limit = MaxSteps;
    private bool _checks;
    private bool _keepsFacts;

    // Whether a way ended since because what happens there cannot be known.
    private bool _unknown;

    // The object whose member an operation read before anything said whether it has a value.
    private int? _undecided;

    // The fields that hold where an iterator stopped, and its state when it starts.
    private (int Field, long Start)? _iterator;

    private MemberPaths(CodeReader code, CalledCode called, MemberTarget target, MemberScan scan, ILFlow flow, IReadOnlySet<int> clears, bool joinsMore)
    {
        _code = code;
        _called = called;
        _target = target;
        _scan = scan;
        _flow = flow;
        _clears = clears;
        _joinsMore = joinsMore;
    }

    /// <summary>Follows a method; null when it has too many ways through it.</summary>
    /// <param name="code">Reads the code of the dump.</param>
    /// <param name="called">What the methods called do.</param>
    /// <param name="target">The member.</param>
    /// <param name="scan">What has the member, and which constructors make an object that does.</param>
    /// <param name="flow">The method.</param>
    /// <param name="clears">Its operations that store null or zero in the member.</param>
    public static MemberPathsResult? Follow(CodeReader code, CalledCode called, MemberTarget target, MemberScan scan, ILFlow flow, IReadOnlySet<int> clears)
    {
        // A loop that fills a list tells of one element more each time round, so its ways never become one. Where that makes
        // the search too long, ways that differ only in which members are known to have a value go on as one.
        return Try(joinsMore: false) ?? Try(joinsMore: true);

        MemberPathsResult? Try(bool joinsMore)
        {
            try
            {
                // Without what tests tell of other values there are fewer ways to follow, and more that no run can take. Only
                // a method that uses the value on one of those is followed again with all that is known.
                var paths = new MemberPaths(code, called, target, scan, flow, clears, joinsMore);
                MemberPathsResult rough = paths.Run(keepsFacts: false);
                return rough.Uses.Count == 0 ? rough : paths.Run(keepsFacts: true) with { Made = rough.Made };
            }
            catch (SearchTooLongException)
            {
                return null;
            }
        }
    }

    private MemberPathsResult Run(bool keepsFacts)
    {
        _keepsFacts = keepsFacts;
        _steps = 0;
        _checks = false;
        _uses.Clear();
        _ran.Clear();
        _made = [];
        ILMethod method = _flow.Method;
        var variables = new SymbolicValue[method.ArgumentCount + method.Locals.Length];
        for (int i = 0; i < method.ArgumentCount; i++)
        {
            variables[i] = _symbols.Get(SymbolKind.Argument, i);
        }

        Array.Fill(variables, SymbolicValue.Zero, method.ArgumentCount, method.Locals.Length);

        var state = new SymbolicState();
        state.Frames.Add(new SymbolicFrame(_flow, variables, ofProgram: true));
        StartStateMachine(state);
        Follow(state);
        return new([.. _uses.Values.OrderBy(static u => u.At)], _checks, _made);
    }

    // An iterator or an async method runs in pieces, from the state that a field of its object holds.
    private void StartStateMachine(SymbolicState state)
    {
        ILMethod method = _flow.Method;
        if (method.Member.Name != "MoveNext" || method.Member.IsStatic)
        {
            return;
        }

        MetadataReader reader = method.Reader;
        (CodeMember? position, bool builds, bool yields) = (null, false, false);
        foreach (FieldDefinitionHandle field in reader.GetTypeDefinition(reader.GetMethodDefinition(method.Handle).GetDeclaringType()).GetFields())
        {
            switch (reader.GetString(reader.GetFieldDefinition(field).Name))
            {
                case "<>1__state":
                    position = _code.Defined(method.Module, reader, field);
                    break;
                case "<>t__builder":
                    builds = true;
                    break;
                case "<>2__current":
                    yields = true;
                    break;
            }
        }

        if (position is not null && state.Top.Variables[0].Symbol is { } machine)
        {
            int start = !builds ? 0 : yields ? -3 : -1;
            state.Fields[(machine, Number(position))] = new SymbolicValue(SymbolicKind.Number, start);
            _iterator = yields ? (Number(position), start) : null;
        }
    }

    // The ways on from a state, until the frame on top of it ends: the states that it returns to its caller with.
    private List<SymbolicState> Follow(SymbolicState start)
    {
        int depth = start.Frames.Count;
        List<SymbolicState> ends = [];
        var met = new MetWays();
        Stack<SymbolicState> open = new([start]);
        while (open.TryPop(out SymbolicState? state))
        {
            while (true)
            {
                SymbolicFrame frame = state.Top;
                if (frame.At < 0 || frame.At >= frame.Flow.Method.Operations.Count)
                {
                    break;
                }

                Meet(state);
                if (frame.Flow.IsMeeting(frame.At))
                {
                    frame.DropUnread(frame.At);
                    Forget(state);
                    if (GoOn(met, state) is not { } next)
                    {
                        break;
                    }

                    state = next;
                }

                if (++_steps > _limit)
                {
                    throw new SearchTooLongException();
                }

                if (!Step(state, open))
                {
                    break;
                }

                if (state.Frames.Count < depth)
                {
                    ends.Add(state);
                    break;
                }
            }
        }

        return ends;
    }

    // Runs the next operation. False when the way ends there, or goes on from states put with the open ones.
    private bool Step(SymbolicState state, Stack<SymbolicState> open)
    {
        SymbolicFrame frame = state.Top;
        int at = frame.At;
        ImmutableArray<ILExpression> takes = frame.Flow.Inputs(at);
        if (frame.Flow.Method.Operations[at].Code is not { } code || frame.Stack.Count < takes.Length)
        {
            return false;
        }

        SymbolicValue[] inputs = [.. frame.Stack[^takes.Length..]];
        int below = frame.Stack.Count - takes.Length;
        frame.Stack.RemoveRange(below, takes.Length);
        frame.At = at + 1;
        bool goesOn = Do(state, open, frame, at, code, inputs);
        if (_undecided is not { } holder)
        {
            return goesOn;
        }

        // The operation runs again, once for each case.
        _undecided = null;
        frame.Stack.RemoveRange(below, frame.Stack.Count - below);
        frame.Stack.AddRange(inputs);
        frame.At = at;
        Part(state, open, holder);
        return true;
    }

    // The ways on which the member of an object has a value and on which it has none part here. Gives the one with a value.
    private SymbolicState Part(SymbolicState state, Stack<SymbolicState> open, int holder)
    {
        SymbolicState other = state.Clone();
        other.Fields[(holder, TheMember)] = Present(holder);
        open.Push(other);
        state.Fields[(holder, TheMember)] = Nothing;
        return other;
    }

    private static readonly SymbolicValue Nothing = new(SymbolicKind.Missing, 0);

    // What a field holds after the method itself stored null or zero there: that place is told as one that sets the field, so
    // the object is not told as one that was left without a value too.
    private static readonly SymbolicValue Cleared = Nothing with { Number = 2 };

    private bool Do(SymbolicState state, Stack<SymbolicState> open, SymbolicFrame frame, int at, OpCode code, SymbolicValue[] inputs)
    {
        ILMethod method = frame.Flow.Method;
        ILOperation operation = method.Operations[at];
        List<SymbolicValue> stack = frame.Stack;
        switch ((ILOpCode)(ushort)code.Value)
        {
            case ILOpCode.Nop or ILOpCode.Break or ILOpCode.Volatile or ILOpCode.Unaligned or ILOpCode.Readonly or ILOpCode.Tail or ILOpCode.Constrained or ILOpCode.Pop:
                return true;

            case ILOpCode.Ldarg or ILOpCode.Ldarg_s or ILOpCode.Ldarg_0 or ILOpCode.Ldarg_1 or ILOpCode.Ldarg_2 or ILOpCode.Ldarg_3:
                stack.Add(frame.Variables[frame.Flow.Variable(at)]);
                return true;
            case ILOpCode.Ldloc or ILOpCode.Ldloc_s or ILOpCode.Ldloc_0 or ILOpCode.Ldloc_1 or ILOpCode.Ldloc_2 or ILOpCode.Ldloc_3:
                stack.Add(frame.Variables[method.ArgumentCount + frame.Flow.Variable(at)]);
                return true;
            case ILOpCode.Starg or ILOpCode.Starg_s:
                frame.Variables[frame.Flow.Variable(at)] = inputs[0];
                return true;
            case ILOpCode.Stloc or ILOpCode.Stloc_s or ILOpCode.Stloc_0 or ILOpCode.Stloc_1 or ILOpCode.Stloc_2 or ILOpCode.Stloc_3:
                frame.Variables[method.ArgumentCount + frame.Flow.Variable(at)] = inputs[0];
                return true;
            case ILOpCode.Ldarga or ILOpCode.Ldarga_s:
                stack.Add(AddressOfVariable(state, frame.Flow.Variable(at)));
                return true;
            case ILOpCode.Ldloca or ILOpCode.Ldloca_s:
                stack.Add(AddressOfVariable(state, method.ArgumentCount + frame.Flow.Variable(at)));
                return true;

            case ILOpCode.Ldnull:
                stack.Add(SymbolicValue.Zero);
                return true;
            case >= ILOpCode.Ldc_i4_m1 and <= ILOpCode.Ldc_i4_8:
                stack.Add(new SymbolicValue(SymbolicKind.Number, (long)code.Value - OpCodes.Ldc_I4_0.Value));
                return true;
            case ILOpCode.Ldc_i4 or ILOpCode.Ldc_i4_s or ILOpCode.Ldc_i8:
                stack.Add(new SymbolicValue(SymbolicKind.Number, operation.Operand));
                return true;
            case ILOpCode.Ldstr:
                stack.Add(_symbols.Get(SymbolKind.Something, Site(method, 0), new SymbolicValue(SymbolicKind.Number, operation.Operand)));
                return true;
            case ILOpCode.Ldftn or ILOpCode.Ldtoken or ILOpCode.Newarr or ILOpCode.Localloc or ILOpCode.Mkrefany:
                stack.Add(_symbols.Get(SymbolKind.Something, Site(method, at)));
                return true;
            case ILOpCode.Ldvirtftn:
                stack.Add(_symbols.Get(SymbolKind.Something, Site(method, at)));
                return Needs(state, open, at, inputs[0], MemberUseKind.Dereferenced);
            case ILOpCode.Dup:
                stack.Add(inputs[0]);
                stack.Add(inputs[0]);
                return true;

            case ILOpCode.Ldfld or ILOpCode.Ldflda or ILOpCode.Stfld or ILOpCode.Ldsfld or ILOpCode.Ldsflda or ILOpCode.Stsfld:
                return Field(state, open, frame, at, code, inputs);
            case ILOpCode.Ldobj or (>= ILOpCode.Ldind_i1 and <= ILOpCode.Ldind_ref):
                stack.Add(Load(state, inputs[0]));
                return true;
            case ILOpCode.Stobj or (>= ILOpCode.Stind_ref and <= ILOpCode.Stind_r8) or ILOpCode.Stind_i:
                Store(state, inputs[0], inputs[1]);
                return true;
            case ILOpCode.Cpobj:
                SymbolicValue copied = Load(state, inputs[1]);
                if (_undecided is null)
                {
                    Store(state, inputs[0], copied);
                }

                return true;
            case ILOpCode.Initobj:
                Store(state, inputs[0], SymbolicValue.Zero);
                return true;

            case ILOpCode.Ldlen:
                stack.Add(inputs[0].Symbol is null ? default : _symbols.Get(SymbolKind.Operation, code.Value, inputs[0]));
                return Needs(state, open, at, inputs[0], MemberUseKind.Dereferenced);
            case ILOpCode.Ldelema:
                stack.Add(_symbols.Get(SymbolKind.ElementAddress, 0, inputs[0], inputs[1]));
                return Needs(state, open, at, inputs[0], MemberUseKind.Dereferenced);
            case ILOpCode.Ldelem or (>= ILOpCode.Ldelem_i1 and <= ILOpCode.Ldelem_ref):
                stack.Add(Load(state, _symbols.Get(SymbolKind.ElementAddress, 0, inputs[0], inputs[1])));
                return Needs(state, open, at, inputs[0], MemberUseKind.Dereferenced);
            case ILOpCode.Stelem or (>= ILOpCode.Stelem_i and <= ILOpCode.Stelem_ref):
                Store(state, _symbols.Get(SymbolKind.ElementAddress, 0, inputs[0], inputs[1]), inputs[2]);
                return Needs(state, open, at, inputs[0], MemberUseKind.Dereferenced);

            case ILOpCode.Box:
                stack.Add(Boxed(method, at, operation, inputs[0]));
                return true;
            case ILOpCode.Unbox or ILOpCode.Unbox_any:
                return Unbox(state, open, frame, at, code, inputs[0]);
            case ILOpCode.Castclass:
                stack.Add(inputs[0]);
                return true;
            case ILOpCode.Isinst:
                return IsType(state, open, frame, operation, inputs[0]);

            case ILOpCode.Call or ILOpCode.Callvirt or ILOpCode.Newobj:
                return Call(state, open, frame, at, code, inputs);
            case ILOpCode.Calli:
                if (method.Operations.Count > at + 1 && frame.Flow.Inputs(at + 1).Length > stack.Count)
                {
                    stack.Add(default);
                }

                return true;

            case ILOpCode.Ret:
                return Return(state, inputs);
            case ILOpCode.Throw or ILOpCode.Rethrow or ILOpCode.Jmp or ILOpCode.Endfilter:
                return false;
            case ILOpCode.Endfinally:
                if (frame.Leaving.IsEmpty)
                {
                    return false;
                }

                frame.Leaving = frame.Leaving.Pop(out int next);
                frame.At = next;
                return true;
            case ILOpCode.Leave or ILOpCode.Leave_s:
                stack.Clear();
                Leave(frame, operation);
                return true;

            case ILOpCode.Br or ILOpCode.Br_s:
                frame.At = method.IndexOf(operation.Targets[0]);
                return true;
            case ILOpCode.Brtrue or ILOpCode.Brtrue_s:
                return Branch(state, open, inputs[0], operation, whenTrue: true);
            case ILOpCode.Brfalse or ILOpCode.Brfalse_s:
                return Branch(state, open, inputs[0], operation, whenTrue: false);
            case ILOpCode.Beq or ILOpCode.Beq_s:
                return Branch(state, open, Compare(ILOpCode.Ceq, inputs[0], inputs[1], state), operation, whenTrue: true);
            case ILOpCode.Bne_un or ILOpCode.Bne_un_s:
                return Branch(state, open, Compare(ILOpCode.Ceq, inputs[0], inputs[1], state), operation, whenTrue: false);
            case ILOpCode.Blt or ILOpCode.Blt_s:
                return Branch(state, open, Compare(ILOpCode.Clt, inputs[0], inputs[1], state), operation, whenTrue: true);
            case ILOpCode.Bge or ILOpCode.Bge_s:
                return Branch(state, open, Compare(ILOpCode.Clt, inputs[0], inputs[1], state), operation, whenTrue: false);
            case ILOpCode.Bgt or ILOpCode.Bgt_s:
                return Branch(state, open, Compare(ILOpCode.Cgt, inputs[0], inputs[1], state), operation, whenTrue: true);
            case ILOpCode.Ble or ILOpCode.Ble_s:
                return Branch(state, open, Compare(ILOpCode.Cgt, inputs[0], inputs[1], state), operation, whenTrue: false);
            case ILOpCode.Blt_un or ILOpCode.Blt_un_s:
                return Branch(state, open, Compare(ILOpCode.Clt_un, inputs[0], inputs[1], state), operation, whenTrue: true);
            case ILOpCode.Bge_un or ILOpCode.Bge_un_s:
                return Branch(state, open, Compare(ILOpCode.Clt_un, inputs[0], inputs[1], state), operation, whenTrue: false);
            case ILOpCode.Bgt_un or ILOpCode.Bgt_un_s:
                return Branch(state, open, Compare(ILOpCode.Cgt_un, inputs[0], inputs[1], state), operation, whenTrue: true);
            case ILOpCode.Ble_un or ILOpCode.Ble_un_s:
                return Branch(state, open, Compare(ILOpCode.Cgt_un, inputs[0], inputs[1], state), operation, whenTrue: false);
            case ILOpCode.Switch:
                return Switch(state, open, inputs[0], operation);

            case ILOpCode.Ceq or ILOpCode.Cgt or ILOpCode.Cgt_un or ILOpCode.Clt or ILOpCode.Clt_un:
                stack.Add(Compare((ILOpCode)(ushort)code.Value, inputs[0], inputs[1], state));
                return true;
            case ILOpCode.Div or ILOpCode.Div_un or ILOpCode.Rem or ILOpCode.Rem_un:
                stack.Add(Renew(state, SymbolKind.Result, Site(method, at)));
                return Needs(state, open, at, inputs[1], MemberUseKind.Divided);
            default:
                Calculate(state, frame, at, code, inputs);
                return true;
        }
    }

    private void GiveUp(SymbolicState state)
    {
        _unknown = true;
        foreach (int made in state.Made)
        {
            Record(made, left: false, set: true);
        }
    }

    // The way ends unless the value is there. Of the member's own missing value, that is what the search is for.
    private bool Needs(SymbolicState state, Stack<SymbolicState> open, int at, SymbolicValue value, MemberUseKind kind)
    {
        if (_undecided is not null)
        {
            return true;
        }

        switch (value.Kind)
        {
            case SymbolicKind.Missing:
                // A number is no object, and an object is no divisor.
                if (kind == MemberUseKind.Divided != _target.IsNumber)
                {
                    return false;
                }

                Use(state, open, at, value, kind, kind == MemberUseKind.Divided ? 1 : 0, null);
                return false;
            case SymbolicKind.Number:
                return value.Number != 0;
            case SymbolicKind.Symbol:
                return Assume(state, value, true);
            default:
                return true;
        }
    }

    private void Use(SymbolicState state, Stack<SymbolicState> open, int at, SymbolicValue value, MemberUseKind kind, int input, CodeMember? to)
    {
        // A method called uses what it read itself: that is found where that method is followed.
        bool readByCalled = state.Frames.Count > 1 && value.Number == 0;
        for (int i = state.Frames.Count - 1; i >= 0; i--)
        {
            SymbolicFrame frame = state.Frames[i];
            if (!frame.OfProgram)
            {
                return;
            }

            if (Handler(frame, i == state.Frames.Count - 1 ? at : frame.At - 1, kind) is { } handler)
            {
                if (i == state.Frames.Count - 1 && !readByCalled)
                {
                    open.Push(InHandler(state, handler));
                }

                return;
            }
        }

        if (IsDoubted(state))
        {
            return;
        }

        // The object that the way ends for is one that the method made, unless another one misses the value too.
        if (state.Fields.Where(static f => f.Key.Field == TheMember && f.Value.IsMissing).Select(static f => f.Key.Holder).Take(2).ToArray() is [var holder] && state.Made.Contains(holder))
        {
            Record(state, holder);
        }

        if (readByCalled)
        {
            return;
        }

        UncheckedUse use = state.Frames.Count == 1 ? new(at, kind, input, to) : new(state.Frames[0].At - 1, MemberUseKind.Passed, state.Frames[1].Given, state.Frames[1].Flow.Method.Member);
        _uses.TryAdd(use, use);
    }

    // The block of the method that catches what an operation throws for a value that is not there.
    private int? Handler(SymbolicFrame frame, int at, MemberUseKind kind)
    {
        ILMethod method = frame.Flow.Method;
        foreach (ExceptionRegion region in Around(method, at))
        {
            if (region.Kind is not (ExceptionRegionKind.Catch or ExceptionRegionKind.Filter) || ThrowsOn(method, region))
            {
                continue;
            }

            string? caught = region.Kind == ExceptionRegionKind.Filter ? null : _code.Type(method, MetadataTokens.GetToken(region.CatchType))?.Name;
            if (caught is null or "System.Exception" or "System.SystemException" or "System.Object" || kind switch
            {
                MemberUseKind.Dereferenced => caught == "System.NullReferenceException",
                MemberUseKind.Divided => caught is "System.DivideByZeroException" or "System.ArithmeticException",
                MemberUseKind.Unwrapped => caught == "System.InvalidOperationException",
                _ => caught is "System.NullReferenceException" or "System.ArgumentNullException" or "System.ArgumentException" or "System.InvalidOperationException",
            })
            {
                return method.IndexOf(region.HandlerOffset);
            }
        }

        return null;
    }

    private static IEnumerable<ExceptionRegion> Around(ILMethod method, int at)
    {
        int offset = method.Operations[at].Offset;
        return method.Regions.Where(r => offset >= r.TryOffset && offset < r.TryOffset + r.TryLength);
    }

    // Whether a handler only passes the exception on: it throws it again, or gives it to the task of an async method.
    private bool ThrowsOn(ILMethod method, ExceptionRegion region)
    {
        bool passes = false;
        for (int i = method.IndexOf(region.HandlerOffset); i < method.Operations.Count && method.Operations[i].Offset < region.HandlerOffset + region.HandlerLength; i++)
        {
            switch (method.Operations[i].Code?.Name)
            {
                case "call" or "callvirt" when _code.Member(method, (int)method.Operations[i].Operand) is { Name: "SetException", Type: var type } && type.StartsWith("System.", StringComparison.Ordinal) && method.Member.Name == "MoveNext":
                    return true;
                case "rethrow":
                    passes = true;
                    break;
                case "leave" or "leave.s":
                    return false;
            }
        }

        return passes;
    }

    private SymbolicState InHandler(SymbolicState state, int handler)
    {
        SymbolicState caught = state.Clone();
        SymbolicFrame frame = caught.Top;
        frame.Stack.Clear();
        frame.Stack.Add(_symbols.Get(SymbolKind.Something, Site(frame.Flow.Method, handler)));
        frame.At = handler;
        frame.Leaving = StillLeaving(frame.Flow.Method, frame.Leaving, handler);
        return caught;
    }

    // An exception that gets out of a finally block ends the leave that the block ran for: control does not go on to where
    // the code was leaving to. Only those of the blocks that the handler is in go on.
    private static ImmutableStack<int> StillLeaving(ILMethod method, ImmutableStack<int> leaving, int handler)
    {
        ExceptionRegion[] blocks = [.. method.Regions.Where(static r => r.Kind == ExceptionRegionKind.Finally)];
        int offset = method.Operations[handler].Offset;
        int around = blocks.Count(b => offset >= b.HandlerOffset && offset < b.HandlerOffset + b.HandlerLength);
        int running = leaving.Count(IsTarget);
        while (running > around)
        {
            leaving = leaving.Pop(out int next);
            running -= IsTarget(next) ? 1 : 0;
        }

        return leaving;

        // What a leave wants to reach at last, after the blocks on the way.
        bool IsTarget(int next) => !Array.Exists(blocks, b => method.IndexOf(b.HandlerOffset) == next);
    }

    private static void Leave(SymbolicFrame frame, ILOperation operation)
    {
        ILMethod method = frame.Flow.Method;
        int target = operation.Targets[0];
        int[] last = [.. method.Regions.Where(r => r.Kind == ExceptionRegionKind.Finally && operation.Offset >= r.TryOffset && operation.Offset < r.TryOffset + r.TryLength
            && !(target >= r.TryOffset && target < r.TryOffset + r.TryLength)).Select(r => method.IndexOf(r.HandlerOffset))];
        ImmutableStack<int> leaving = frame.Leaving.Push(method.IndexOf(target));
        for (int i = last.Length - 1; i >= 0; i--)
        {
            leaving = leaving.Push(last[i]);
        }

        frame.Leaving = leaving.Pop(out int next);
        frame.At = next;
    }

    // The end of a frame: the caller goes on with what it returns. False when it is the method followed that ends.
    private bool Return(SymbolicState state, SymbolicValue[] inputs)
    {
        SymbolicFrame frame = state.Top;
        if (state.Frames.Count > 1)
        {
            KeepDoubts(state);
            state.Frames.RemoveAt(state.Frames.Count - 1);
            if ((frame.Makes ?? (inputs is [var given] ? given : null)) is { } result)
            {
                state.Top.Stack.Add(result);
            }

            return true;
        }

        // An iterator goes on where it stopped when the next element is asked for.
        if (_iterator is (var field, _) && frame.Variables[0].Symbol is { } machine && state.Fields.TryGetValue((machine, field), out SymbolicValue position) && position.Known is > 0 or < -3)
        {
            Array.Fill(frame.Variables, SymbolicValue.Zero, 1, frame.Variables.Length - 1);

            frame.At = 0;
            return true;
        }

        foreach (int made in state.Made)
        {
            Record(state, made);
        }

        return false;
    }

    private void Record(SymbolicState state, int made)
    {
        bool any = state.Fields.TryGetValue((made, TheMember), out SymbolicValue value);
        Record(made, left: !any || (value.Known == 0 && value != Cleared), set: any && value.Known != 0);
    }

    private void Record(int made, bool left, bool set)
    {
        int at = _symbols[made].At & (MaxOperations - 1);
        (bool leftBefore, bool setBefore) = _made.GetValueOrDefault(at);
        _made[at] = (leftBefore || left, setBefore || set);
    }
}
