// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Emit;
using System.Reflection.Metadata;
using DumpMiner.Analysis;

namespace DumpMiner.Code;

internal sealed partial class MemberPaths
{
    // Library methods of a given name that say the same of the same arguments each time, apart from properties and operators.
    private static readonly string[] SameAnswerPrefixes = ["Is", "Has", "Can", "Contains", "StartsWith", "EndsWith", "Equals", "ReferenceEquals", "GetType"];

    private readonly HashSet<CodeMember> _tooLong = [];

    private bool Call(SymbolicState state, Stack<SymbolicState> open, SymbolicFrame frame, int at, OpCode code, SymbolicValue[] inputs)
    {
        ILMethod method = frame.Flow.Method;
        if (_code.Member(method, (int)method.Operations[at].Operand) is not { } called)
        {
            // Neither what it takes nor what it gives is known.
            GiveUp(state);
            return false;
        }

        bool creates = code == OpCodes.Newobj;
        bool byObject = code == OpCodes.Callvirt;
        foreach (ExceptionRegion region in Around(method, at))
        {
            if (region.Kind is ExceptionRegionKind.Catch or ExceptionRegionKind.Filter && !ThrowsOn(method, region) && method.IndexOf(region.HandlerOffset) is >= 0 and var handler)
            {
                open.Push(InHandler(state, handler));
            }
        }

        if (byObject)
        {
            SymbolicValue on = inputs[0];
            if (at > 0 && method.Operations[at - 1].Code == OpCodes.Constrained)
            {
                // The object is behind the address of the variable that holds it. A struct there is never missing.
                on = Load(state, on);
                if (_undecided is not null)
                {
                    return true;
                }

                bool ofStruct = _code.Type(method, (int)method.Operations[at - 1].Operand) is { } type && !type.IsReference && type.Kind is not (Microsoft.Diagnostics.Runtime.ClrElementType.Var or Microsoft.Diagnostics.Runtime.ClrElementType.MVar);
                inputs[0] = ofStruct ? inputs[0] : on;
                on = ofStruct ? _symbols.Get(SymbolKind.Something, Site(method, at)) : on;
            }

            if (!Needs(state, open, at, on, MemberUseKind.Dereferenced))
            {
                return false;
            }
        }

        if (Awaited(state, called, inputs) is { } awaited)
        {
            frame.Stack.Add(awaited);
            return true;
        }

        switch (_target.Access(called, code))
        {
            case MemberAccess.Read when _target.Member.IsField:
                SymbolicValue holder = called.IsStatic ? _symbols.Get(SymbolKind.Statics, 0) : called.OfStruct ? Struct(state, inputs[0]) : inputs[0];
                if (_undecided is null)
                {
                    frame.Stack.Add(ReadField(state, holder, TheMember));
                }

                return true;
            case MemberAccess.Read:
                return Ask(state, open, frame, at, called, inputs);
            case MemberAccess.Write:
                WriteField(state, called.IsStatic ? _symbols.Get(SymbolKind.Statics, 0) : called.OfStruct ? Struct(state, inputs[0]) : inputs[0], TheMember, inputs[^1]);
                return true;
        }

        if (called is { Type: "System.Threading.Volatile", Name: "Read" })
        {
            frame.Stack.Add(Load(state, inputs[0]));
            return true;
        }

        if (called.Name is "Assert" or "Requires" or "Assume" && called.Type.StartsWith("System.Diagnostics.", StringComparison.Ordinal) && inputs is [{ Known: 0 }, ..])
        {
            return false;
        }

        bool given = false;
        foreach (SymbolicValue input in inputs)
        {
            given |= input.IsMissing || (input.Symbol is not null && Struct(state, input).IsMissing);
            if (_undecided is not null)
            {
                return true;
            }
        }

        bool reaches = _called.Reaches(called);
        bool isObject = creates && _scan.Makes(called);
        bool ofNullable = called.Type == "System.Nullable<T>" && !creates;
        if (given || ofNullable || (reaches && (!creates || isObject)))
        {
            ILFlow? body = state.Frames.Count < MaxFrames && !_tooLong.Contains(called) ? _called.Body(called, byObject) : null;
            bool ofProgram = called.Definition is not (var module, _, _) || MemberScan.IsProgram(module);
            if (_called.SetsLater(called))
            {
                GiveUp(state);
                return false;
            }

            if (body is { Method.IsRuntimeAsync: false } && !state.Frames.Exists(f => ReferenceEquals(f.Flow, body)) && body.Method.ArgumentCount == inputs.Length + (creates ? 1 : 0))
            {
                Enter(state, open, frame, at, called, inputs, creates, isObject, body, ofProgram, given);
                return false;
            }

            // An async method keeps the exception of a check in its task, and returns.
            if (body is not { Method.IsRuntimeAsync: true } && (reaches || (given && ofProgram)))
            {
                // A check of the member may be in there.
                GiveUp(state);
                return false;
            }
        }

        if (!creates && called.Name == "Invoke" && _code.Method(called) is null)
        {
            // Whatever a delegate does with the object, it can check or set the member.
            foreach (SymbolicValue input in inputs.Skip(1))
            {
                if (_target.Member is { IsField: true, IsStatic: false } && input.Symbol is { } passed)
                {
                    state.Fields[(passed, TheMember)] = Present(passed);
                }
            }

            if (given)
            {
                GiveUp(state);
                return false;
            }
        }

        if (!creates && !_called.Returns(called))
        {
            return false;
        }

        Pass(state, frame, at, called, inputs, creates, isObject);
        return true;
    }

    // Follows a method that is called, and puts the states that it returns with to the open ones.
    private void Enter(SymbolicState state, Stack<SymbolicState> open, SymbolicFrame frame, int at, CodeMember called, SymbolicValue[] inputs, bool creates, bool isObject, ILFlow body, bool ofProgram, bool given)
    {
        SymbolicState before = state.Clone();
        bool unknownBefore = _unknown;
        _unknown = false;
        List<SymbolicState>? ends = Ends(state, frame, at, called, inputs, creates, isObject, body, ofProgram);
        bool refuses = ends is { Count: 0 } && !_unknown && given && !ofProgram;
        if (refuses)
        {
            // Every way through a method of the framework ends in an exception. With a value there some way must not: one
            // that throws in any case is a method that the JIT compiler has its own code for.
            SymbolicState with = before.Clone();
            SymbolicValue[] values = [.. inputs.Select(i => i.IsMissing ? _symbols.Get(SymbolKind.Something, -1) : i)];
            foreach (SymbolicValue input in inputs.Where(i => i.Symbol is not null && Struct(with, i).IsMissing))
            {
                Store(with, input, _symbols.Get(SymbolKind.Something, -1));
            }

            if (Ends(with, with.Top, at, called, values, creates, isObject, body, ofProgram) is { Count: 0 })
            {
                (refuses, ends) = (false, null);
            }
        }

        _unknown |= unknownBefore;
        if (ends is null)
        {
            if (ofProgram)
            {
                GiveUp(before);
                return;
            }

            Pass(before, before.Top, at, called, inputs, creates, isObject);
            open.Push(before);
            return;
        }

        if (refuses && !called.Name.StartsWith("ThrowIf", StringComparison.Ordinal))
        {
            int refused = Array.FindIndex(inputs, static i => i.IsMissing);
            SymbolicValue value = refused >= 0 ? inputs[refused] : MissingFor(before);
            refused = refused >= 0 ? refused : Array.FindIndex(inputs, i => i.Symbol is not null && Struct(before, i).IsMissing);
            Use(before, open, at, value, called.Type == "System.Nullable<T>" ? MemberUseKind.Unwrapped : MemberUseKind.Passed, refused, called);
        }

        foreach (SymbolicState end in ends)
        {
            _checks |= given && !ofProgram && end.Top.OfProgram && end.Top.Stack is [.., { Kind: SymbolicKind.Number }];
            open.Push(end);
        }
    }

    // The states that a method called returns with; null for one that is too long to follow.
    private List<SymbolicState>? Ends(SymbolicState state, SymbolicFrame frame, int at, CodeMember called, SymbolicValue[] inputs, bool creates, bool isObject, ILFlow body, bool ofProgram)
    {
        ILMethod method = body.Method;
        var variables = new SymbolicValue[method.ArgumentCount + method.Locals.Length];
        Array.Fill(variables, SymbolicValue.Zero, method.ArgumentCount, method.Locals.Length);
        inputs.CopyTo(variables, creates ? 1 : 0);
        SymbolicValue? made = null;
        if (creates)
        {
            frame.Stack.AddRange(inputs);
            made = variables[0] = Renew(state, called.OfStruct ? SymbolKind.Empty : SymbolKind.Made, Site(frame.Flow.Method, at));
            frame.Stack.CopyTo(frame.Stack.Count - inputs.Length, variables, 1, inputs.Length);
            frame.Stack.RemoveRange(frame.Stack.Count - inputs.Length, inputs.Length);
            Made(state, made.Value, isObject);
        }

        // The method called can still read a variable whose address it is given.
        frame.DropUnread(at);
        state.Frames.Add(new SymbolicFrame(body, variables, ofProgram) { Makes = made, Given = Array.FindIndex(inputs, static i => i.IsMissing) });
        int limit = _limit;
        _limit = Math.Min(limit, _steps + (ofProgram ? MaxCalledSteps : MaxFrameworkSteps));
        try
        {
            return Follow(state);
        }
        catch (SearchTooLongException) when (_steps <= limit)
        {
            _tooLong.Add(called);
            _undecided = null;
            return null;
        }
        finally
        {
            _limit = limit;
        }
    }

    // A call whose code is not followed: what it can change is not known any more, and what it gives is new.
    private void Pass(SymbolicState state, SymbolicFrame frame, int at, CodeMember called, SymbolicValue[] inputs, bool creates, bool isObject)
    {
        int site = Site(frame.Flow.Method, at);
        frame.Stack.AddRange(inputs);
        Runs(state, site);
        inputs = [.. frame.Stack[^inputs.Length..]];
        frame.Stack.RemoveRange(frame.Stack.Count - inputs.Length, inputs.Length);

        // The objects and values it is given, before it can change what they hold.
        SymbolicValue[] asked = inputs.Length == 0 ? [_symbols.Get(SymbolKind.Statics, 0)] : [.. inputs.Select(i => Struct(state, i))];
        _undecided = null;
        foreach ((int, int) place in state.Fields.Keys.Where(f => f.Field > Content && !_kept.Contains(f.Field)).ToArray())
        {
            state.Fields.Remove(place);
        }

        int first = inputs.Length - called.Parameters.Length;
        if (IsYesOrNo(called.ValueType))
        {
            Asks(SymbolKind.Call, Number(called), called, first, 0);
            Asks(SymbolKind.Answer, site, called, first, 1);
        }

        for (int i = 0; i < called.Parameters.Length; i++)
        {
            if (called.Parameters[i].IsRef && first + i >= 0)
            {
                Store(state, inputs[first + i], Answer(i + 1));
            }
        }

        if (creates)
        {
            SymbolicValue made = called.Type == "System.Nullable<T>" ? _symbols.Get(SymbolKind.Something, site) : called.OfStruct ? Answer(0) : _symbols.Get(SymbolKind.Made, site);
            Made(state, made, isObject);
            frame.Stack.Add(made);
        }
        else if (!called.ReturnsNothing)
        {
            frame.Stack.Add(SaysTheSame(called) && _symbols.Get(SymbolKind.Call, Number(called), asked) is { Symbol: not null } same ? same : Answer(0));
        }

        SymbolicValue Answer(int which) => _symbols.Get(SymbolKind.Answer, site, [new(SymbolicKind.Number, which), .. asked.Select(static a => a.Kind == SymbolicKind.Unknown ? SymbolicValue.Zero : a)]) is { Symbol: not null } answer
            ? answer
            : _symbols.Get(SymbolKind.Answer, site, [new(SymbolicKind.Number, which), .. asked.Where(static a => a.IsMissing)]);
    }

    private void Made(SymbolicState state, SymbolicValue made, bool isObject)
    {
        if (!isObject || made.Symbol is not { } symbol)
        {
            return;
        }

        if (_symbols[symbol].Kind == SymbolKind.Made)
        {
            state.Fields[(symbol, TheMember)] = Nothing;
        }

        if (state.Frames.Count == 1)
        {
            state.Made.Add(symbol);
        }
    }

    // The fields of what the compiler makes for a method, which only that method's own code changes.
    private readonly HashSet<int> _kept = [];

    // Whether a method gives the same for the same arguments: what a property or a question says is taken to stay so.
    private static bool SaysTheSame(CodeMember method) => method.PropertyName is { } property ? property != "Current"
        : (method.IsStatic && method.Name.StartsWith("op_", StringComparison.Ordinal))
            || (Array.Exists(SameAnswerPrefixes, p => method.Name.StartsWith(p, StringComparison.Ordinal)) && !method.Parameters.Any(static p => p.IsRef));

    // The method whose result counts is called: asked the same again, it gives the same.
    private bool Ask(SymbolicState state, Stack<SymbolicState> open, SymbolicFrame frame, int at, CodeMember called, SymbolicValue[] inputs)
    {
        SymbolicValue asked = _symbols.Get(new SymbolDefinition(SymbolKind.Call, TheMember, 0, [.. inputs]));
        bool isNamed = asked.Symbol is not null;
        if (!isNamed)
        {
            asked = Renew(state, SymbolKind.Result, Site(frame.Flow.Method, at));
            state.Fields.Remove((asked.Symbol!.Value, TheMember));
        }

        if (IsTask(called.ValueType))
        {
            frame.Stack.Add(_symbols.Get(SymbolKind.Promise, 0, asked));
            return true;
        }

        if (!isNamed)
        {
            // Run again for each case, the operation would ask anew each time.
            SymbolicState other = Part(state, open, asked.Symbol!.Value);
            other.Top.Stack.Add(ReadField(other, asked, TheMember));
        }

        frame.Stack.Add(ReadField(state, asked, TheMember));
        return true;
    }

    private static bool IsTask(DeclaredType type) => type.Name.StartsWith("System.Threading.Tasks.Task<", StringComparison.Ordinal) || type.Name.StartsWith("System.Threading.Tasks.ValueTask<", StringComparison.Ordinal);

    // What code gets from a task whose result the member's is, or from what waits for it; null for any other call.
    private SymbolicValue? Awaited(SymbolicState state, CodeMember called, SymbolicValue[] inputs)
    {
        if (inputs is not [var waited, ..] || Struct(state, waited).Symbol is not { } symbol || _symbols[symbol] is not { Kind: SymbolKind.Promise, Of: [var asked] })
        {
            return null;
        }

        return called.Name switch
        {
            "GetAwaiter" or "ConfigureAwait" or "AsTask" or "Preserve" => SymbolicValue.Of(symbol),
            "GetResult" or "get_Result" or "Await" => ReadField(state, asked, TheMember),
            _ => null,
        };
    }
}
