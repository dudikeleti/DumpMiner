// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

internal sealed partial class MemberPaths
{
    // A number for a method and one of its operations.
    private int Site(ILMethod method, int at)
    {
        if (!_methods.TryGetValue(method, out int number))
        {
            _methods.Add(method, number = _methods.Count);
        }

        return (number * MaxOperations) + at;
    }

    // A number for a field or a method.
    private int Number(CodeMember member)
    {
        if (member.IsField && member.Is(_target.Member))
        {
            return TheMember;
        }

        int next = Content + 1 + _members.Count + _unresolved.Count;
        if (member.Definition is (var module, _, var handle))
        {
            return _members.TryGetValue((module.Address, handle), out int known) ? known : _members[(module.Address, handle)] = next;
        }

        return _unresolved.TryGetValue(member.ToString(), out int named) ? named : _unresolved[member.ToString()] = next;
    }

    private SymbolicValue AddressOfVariable(SymbolicState state, int variable) =>
        _symbols.Get(SymbolKind.VariableAddress, state.Frames.Count - 1, new SymbolicValue(SymbolicKind.Number, variable));

    // The missing value, as the frame that reads it knows it.
    private static SymbolicValue MissingFor(SymbolicState state) => new(SymbolicKind.Missing, state.Frames.Count == 1 ? 1 : 0);

    private SymbolicValue Load(SymbolicState state, SymbolicValue address)
    {
        if (address.Symbol is not { } symbol)
        {
            return default;
        }

        SymbolDefinition of = _symbols[symbol];
        switch (of.Kind)
        {
            case SymbolKind.VariableAddress:
                return of.At < state.Frames.Count ? state.Frames[of.At].Variables[(int)of.Of[0].Number] : default;
            case SymbolKind.FieldAddress:
                return ReadField(state, of.Of[0], of.At);
            default:
                return state.Fields.TryGetValue((symbol, Content), out SymbolicValue stored) ? stored
                    : of.Kind == SymbolKind.ElementAddress ? _symbols.Get(new SymbolDefinition(SymbolKind.Element, 0, 0, of.Of))
                    : _symbols.Get(SymbolKind.Target, 0, address);
        }
    }

    private void Store(SymbolicState state, SymbolicValue address, SymbolicValue value)
    {
        if (address.Symbol is not { } symbol)
        {
            return;
        }

        SymbolDefinition of = _symbols[symbol];
        switch (of.Kind)
        {
            case SymbolKind.VariableAddress when of.At < state.Frames.Count:
                state.Frames[of.At].Variables[(int)of.Of[0].Number] = value;
                break;
            case SymbolKind.FieldAddress:
                WriteField(state, of.Of[0], of.At, value);
                break;
            default:
                state.Fields[(symbol, Content)] = value;
                break;
        }
    }

    // The struct that code reaches by its address, or has as it is.
    private SymbolicValue Struct(SymbolicState state, SymbolicValue value) =>
        value.Symbol is { } symbol && _symbols[symbol].Kind is SymbolKind.VariableAddress or SymbolKind.FieldAddress or SymbolKind.ElementAddress ? Load(state, value) : value;

    private SymbolicValue ReadField(SymbolicState state, SymbolicValue holder, int field)
    {
        if (holder.Known is not null)
        {
            // A field of an empty struct. Of an empty T?, it is whether there is a value.
            _checks |= holder.IsMissing;
            return field == TheMember ? MissingFor(state) : SymbolicValue.Zero;
        }

        if (holder.Symbol is not { } of)
        {
            return default;
        }

        if (state.Fields.TryGetValue((of, field), out SymbolicValue stored))
        {
            return field == TheMember && stored.IsMissing ? MissingFor(state) : stored;
        }

        SymbolKind kind = _symbols[of].Kind;
        if (field == TheMember)
        {
            if (kind is SymbolKind.Made or SymbolKind.Empty)
            {
                return MissingFor(state);
            }

            _undecided = of;
            return default;
        }

        return kind == SymbolKind.Empty ? SymbolicValue.Zero : _symbols.Get(SymbolKind.Field, field, holder);
    }

    private void WriteField(SymbolicState state, SymbolicValue holder, int field, SymbolicValue value)
    {
        if (holder.Symbol is not { } of)
        {
            return;
        }

        if (field != TheMember)
        {
            state.Fields[(of, field)] = value;
            return;
        }

        _checks = true;
        if (value.Known == 0)
        {
            state.Fields[(of, field)] = state.Frames is [var only] && _clears.Contains(only.At - 1) ? Cleared : Nothing;
            return;
        }

        // Another name can be the same object, unless one of them was only just made.
        foreach ((int other, _) in state.Fields.Where(f => f.Key.Field == TheMember && f.Key.Holder != of && f.Value.IsMissing).Select(static f => f.Key).ToArray())
        {
            if (_symbols[of].Kind != SymbolKind.Made && _symbols[other].Kind != SymbolKind.Made)
            {
                state.Fields[(other, TheMember)] = Present(other);
            }
        }

        state.Fields[(of, field)] = value.Kind == SymbolicKind.Unknown ? Present(of) : value;
    }

    private SymbolicValue Present(int holder) => _symbols.Get(SymbolKind.Present, 0, SymbolicValue.Of(holder));

    private bool Field(SymbolicState state, Stack<SymbolicState> open, SymbolicFrame frame, int at, OpCode code, SymbolicValue[] inputs)
    {
        ILMethod method = frame.Flow.Method;
        bool stores = code == OpCodes.Stfld || code == OpCodes.Stsfld;
        bool loads = code == OpCodes.Ldfld || code == OpCodes.Ldsfld;
        if (_code.Member(method, (int)method.Operations[at].Operand) is not { } member)
        {
            if (!stores)
            {
                frame.Stack.Add(default);
            }

            return true;
        }

        SymbolicValue holder = code == OpCodes.Ldsfld || code == OpCodes.Ldsflda || code == OpCodes.Stsfld ? _symbols.Get(SymbolKind.Statics, 0) : inputs[0];
        if (inputs.Length > (stores ? 1 : 0))
        {
            if (member.OfStruct)
            {
                holder = Struct(state, holder);
                if (_undecided is not null)
                {
                    return true;
                }

                if (!loads && holder.Known is not null)
                {
                    // The struct had nothing in it until now.
                    holder = Renew(state, SymbolKind.Empty, Site(method, at));
                    Store(state, inputs[0], holder);
                }
            }
            else if (!Needs(state, open, at, holder, MemberUseKind.Dereferenced))
            {
                return false;
            }
        }

        int field = Number(member);
        if (member.OfStateMachine || member.OfClosure)
        {
            _kept.Add(field);
        }

        if (IsYesOrNo(member.ValueType) && _scan.IsOwner(member.Type))
        {
            _asked[(SymbolKind.Field, field)] = [0];
        }

        if (stores)
        {
            WriteField(state, holder, field, inputs[^1]);
        }
        else
        {
            frame.Stack.Add(loads ? ReadField(state, holder, field) : _symbols.Get(SymbolKind.FieldAddress, field, holder));
        }

        return true;
    }

    private SymbolicValue Boxed(ILMethod method, int at, ILOperation operation, SymbolicValue value) =>
        _code.Type(method, (int)operation.Operand) is { } type && !IsStruct(type) ? value : _symbols.Get(SymbolKind.Something, Site(method, at));

    // Whether boxing a value of the type always makes an object: not for a reference, and not for a T?, which can be empty.
    private static bool IsStruct(DeclaredType type) => !type.IsReference && type.Kind is not (ClrElementType.Var or ClrElementType.MVar)
        && !type.Name.StartsWith("System.Nullable<", StringComparison.Ordinal);

    private bool Unbox(SymbolicState state, Stack<SymbolicState> open, SymbolicFrame frame, int at, OpCode code, SymbolicValue value)
    {
        ILMethod method = frame.Flow.Method;
        if (code == OpCodes.Unbox_Any && _code.Type(method, (int)method.Operations[at].Operand) is { } type && !IsStruct(type))
        {
            frame.Stack.Add(value);
            return true;
        }

        frame.Stack.Add(value.Symbol is null ? default : _symbols.Get(SymbolKind.Operation, code.Value, value));
        return Needs(state, open, at, value, MemberUseKind.Dereferenced);
    }

    // An object as another type, or null when it is of none.
    private bool IsType(SymbolicState state, Stack<SymbolicState> open, SymbolicFrame frame, ILOperation operation, SymbolicValue value)
    {
        if (value.Known is not null)
        {
            Tests(state, value);
            frame.Stack.Add(SymbolicValue.Zero);
            return true;
        }

        if (value.Symbol is null)
        {
            frame.Stack.Add(default);
            return true;
        }

        Doubt(state, value, -1);
        SymbolicValue test = _symbols.Get(SymbolKind.IsType, (int)operation.Operand, value, new SymbolicValue(SymbolicKind.Number, Site(frame.Flow.Method, 0)));
        SymbolicState other = state.Clone();
        if (Assume(other, test, false))
        {
            other.Top.Stack.Add(SymbolicValue.Zero);
            open.Push(other);
        }

        if (!Assume(state, test, true))
        {
            return false;
        }

        frame.Stack.Add(value);
        return true;
    }

    // Code of the program finds out whether the member has a value.
    private void Tests(SymbolicState state, SymbolicValue value) => _checks |= value.IsMissing && state.Top.OfProgram;

    private SymbolicValue Compare(ILOpCode how, SymbolicValue left, SymbolicValue right, SymbolicState state)
    {
        Tests(state, left);
        Tests(state, right);
        return Holds(state, how, left, right) is { } known ? (known ? SymbolicValue.One : SymbolicValue.Zero) : Operated((int)how, left, right);
    }

    // What an operation on values gives that are not all known.
    private SymbolicValue Operated(int operation, params ReadOnlySpan<SymbolicValue> values) =>
        _symbols.Get(SymbolKind.Operation, operation, values) is { Symbol: not null } result ? result
        : values.ContainsAny(MissingValues) ? _symbols.Get(SymbolKind.Answer, -1, Nothing)
        : default;

    private static readonly SymbolicValue[] MissingValues = [Nothing, Nothing with { Number = 1 }];

    // Whether a comparison holds; null when that is not known.
    private bool? Holds(SymbolicState state, ILOpCode how, SymbolicValue left, SymbolicValue right)
    {
        if (left.Known is { } first && right.Known is { } second)
        {
            return how switch
            {
                ILOpCode.Ceq => first == second,
                ILOpCode.Cgt => first > second,
                ILOpCode.Clt => first < second,
                ILOpCode.Cgt_un => (ulong)first > (ulong)second,
                _ => (ulong)first < (ulong)second,
            };
        }

        if (left.Symbol is { } same && right.Symbol == same)
        {
            return how == ILOpCode.Ceq;
        }

        if (right.Known == 0 && how is ILOpCode.Ceq or ILOpCode.Cgt_un)
        {
            return IsSet(state, left) is { } set ? set == (how == ILOpCode.Cgt_un) : null;
        }

        if (left.Known == 0 && how == ILOpCode.Ceq)
        {
            return !IsSet(state, right);
        }

        return right.Known is { } limit && left.Symbol is { } symbol ? Holds(how, Range(state, symbol), limit)
            : left.Known is { } other && right.Symbol is { } mirrored ? Holds(Mirrored(how), Range(state, mirrored), other)
            : null;
    }

    private static bool? Holds(ILOpCode how, SymbolicRange range, long number) => how switch
    {
        ILOpCode.Ceq => number < range.Min || number > range.Max ? false : range.Min == range.Max ? true : null,
        ILOpCode.Cgt => range.Min > number ? true : range.Max <= number ? false : null,
        ILOpCode.Clt => range.Max < number ? true : range.Min >= number ? false : null,
        _ => null,
    };

    // The comparison with its sides changed.
    private static ILOpCode Mirrored(ILOpCode how) => how switch
    {
        ILOpCode.Cgt => ILOpCode.Clt,
        ILOpCode.Clt => ILOpCode.Cgt,
        ILOpCode.Cgt_un => ILOpCode.Clt_un,
        ILOpCode.Clt_un => ILOpCode.Cgt_un,
        _ => how,
    };

    private static SymbolicRange Range(SymbolicState state, int symbol) => state.Facts.TryGetValue(symbol, out SymbolicRange range) ? range : SymbolicRange.Any;

    // Whether a value is something other than null, false or zero; null when that is not known.
    private bool? IsSet(SymbolicState state, SymbolicValue value)
    {
        if (value.Known is { } number)
        {
            return number != 0;
        }

        if (value.Symbol is not { } symbol)
        {
            return null;
        }

        SymbolDefinition of = _symbols[symbol];
        return of.Kind switch
        {
            SymbolKind.Something or SymbolKind.Made or SymbolKind.Present or SymbolKind.Promise
                or SymbolKind.VariableAddress or SymbolKind.FieldAddress or SymbolKind.ElementAddress => true,
            SymbolKind.Operation when of.Of is [var left, var right] && Holds(state, (ILOpCode)of.At, left, right) is { } holds && IsComparison(of.At) => holds,
            _ => Range(state, symbol).IsSet,
        };
    }

    private static bool IsComparison(int operation) => (ILOpCode)operation is ILOpCode.Ceq or ILOpCode.Cgt or ILOpCode.Cgt_un or ILOpCode.Clt or ILOpCode.Clt_un;

    // Goes on with what a test told of a value. False when it cannot be.
    private bool Assume(SymbolicState state, SymbolicValue value, bool set)
    {
        if (IsSet(state, value) is { } known)
        {
            return known == set;
        }

        if (value.Symbol is not { } symbol)
        {
            return true;
        }

        Tested(state, symbol);
        SymbolDefinition of = _symbols[symbol];
        if (of.Kind == SymbolKind.IsType && set && !Assume(state, of.Of[0], true))
        {
            return false;
        }

        if (of.Kind == SymbolKind.Operation && of.Of is [var left, var right] && IsComparison(of.At) && !Narrow(state, (ILOpCode)of.At, left, right, set))
        {
            return false;
        }

        return Learn(state, symbol, Range(state, symbol).Equal(0, !set));
    }

    // What a way knows of a value matters only where another test asks for it again: leaving out the rest makes most ways one.
    private bool Learn(SymbolicState state, int symbol, SymbolicRange range)
    {
        if (range.IsEmpty)
        {
            return false;
        }

        if (_keepsFacts && _retested.Contains(symbol))
        {
            state.Facts[symbol] = range;
        }

        return true;
    }

    private void Tested(SymbolicState state, int symbol)
    {
        if (!_keepsFacts)
        {
            int site = Site(state.Top.Flow.Method, state.Top.At);
            if (_tested.TryAdd(symbol, site))
            {
                return;
            }

            if (_tested[symbol] != site)
            {
                _retested.Add(symbol);
            }
        }
    }

    private bool Narrow(SymbolicState state, ILOpCode how, SymbolicValue left, SymbolicValue right, bool holds)
    {
        if (left.Known is not null)
        {
            (how, left, right) = (Mirrored(how), right, left);
        }

        if (right.Known is not { } number || left.Symbol is not { } symbol)
        {
            return true;
        }

        if (number == 0 && how is ILOpCode.Ceq or ILOpCode.Cgt_un)
        {
            return Assume(state, left, holds == (how == ILOpCode.Cgt_un));
        }

        Tested(state, symbol);
        SymbolicRange range = Range(state, symbol);
        return Learn(state, symbol, how switch
        {
            ILOpCode.Ceq => range.Equal(number, holds),
            ILOpCode.Cgt => range.Above(number, holds),
            ILOpCode.Clt => range.Below(number, holds),
            _ => range,
        });
    }

    private bool Branch(SymbolicState state, Stack<SymbolicState> open, SymbolicValue value, ILOperation operation, bool whenTrue)
    {
        Tests(state, value);
        SymbolicFrame frame = state.Top;
        Doubt(state, value, frame.Flow.MeetingAfter(frame.At - 1));
        int target = frame.Flow.Method.IndexOf(operation.Targets[0]);
        if (IsSet(state, value) is { } known)
        {
            frame.At = known == whenTrue ? target : frame.At;
            return true;
        }

        SymbolicState other = state.Clone();
        if (Assume(other, value, whenTrue))
        {
            other.Top.At = target;
            open.Push(other);
        }

        return Assume(state, value, !whenTrue);
    }

    private bool Switch(SymbolicState state, Stack<SymbolicState> open, SymbolicValue value, ILOperation operation)
    {
        Tests(state, value);
        SymbolicFrame frame = state.Top;
        Doubt(state, value, frame.Flow.MeetingAfter(frame.At - 1));
        if (value.Known is { } number)
        {
            frame.At = number >= 0 && number < operation.Targets.Length ? frame.Flow.Method.IndexOf(operation.Targets[(int)number]) : frame.At;
            return true;
        }

        for (int i = 0; i < operation.Targets.Length; i++)
        {
            SymbolicState other = state.Clone();
            if (Narrow(other, ILOpCode.Ceq, value, new SymbolicValue(SymbolicKind.Number, i), true))
            {
                other.Top.At = frame.Flow.Method.IndexOf(operation.Targets[i]);
                open.Push(other);
            }
        }

        return true;
    }

    // Arithmetic, as far as null checks, flags and the state of an iterator need it.
    private void Calculate(SymbolicState state, SymbolicFrame frame, int at, OpCode code, SymbolicValue[] inputs)
    {
        if (code.StackBehaviourPush == StackBehaviour.Push0)
        {
            return;
        }

        ILMethod method = frame.Flow.Method;
        string name = code.Name!;
        if (name.StartsWith("conv.", StringComparison.Ordinal) && inputs.Length == 1)
        {
            // As a fraction, zero divides without an exception.
            frame.Stack.Add(name.StartsWith("conv.r", StringComparison.Ordinal) ? default : inputs[0]);
            return;
        }

        string operation = name.Split('.')[0];
        SymbolicValue result = default;
        if (inputs is [var left, var right])
        {
            long? calculated = (operation, left.Known, right.Known) switch
            {
                ("and" or "mul", 0, _) or ("and" or "mul", _, 0) => 0,
                ("and", { } a, { } b) => a & b,
                ("or", { } a, { } b) => a | b,
                ("xor", { } a, { } b) => a ^ b,
                ("add", { } a, { } b) when !IsCounted(state, at, unchecked(a + b)) => unchecked(a + b),
                ("sub", { } a, { } b) when !IsCounted(state, at, unchecked(a - b)) => unchecked(a - b),
                _ => null,
            };
            result = calculated is { } number ? new SymbolicValue(SymbolicKind.Number, number)
                : operation == "or" && left.Known == 0 ? right
                : operation == "or" && right.Known == 0 ? left
                : IsRepeated(frame, at) ? Renew(state, SymbolKind.Result, Site(method, at))
                : Operated(code.Value, left, right);
        }
        else if (inputs is [var only])
        {
            result = operation == "neg" && only.Known is { } number ? new SymbolicValue(SymbolicKind.Number, -number)
                : IsRepeated(frame, at) ? Renew(state, SymbolKind.Result, Site(method, at))
                : Operated(code.Value, only);
        }

        frame.Stack.Add(result);
    }

    // Whether a loop may count with the operation: each way round it would come with another number. One in a method that the
    // loop calls, such as the one that adds to a list, still gives the first few.
    private bool IsCounted(SymbolicState state, int at, long number) =>
        IsRepeated(state.Top, at) || (number is < -MaxWays or > MaxWays && state.Frames.SkipLast(1).Any(f => IsRepeated(f, f.At - 1)));

    // Whether the operation is in a loop.
    private bool IsRepeated(SymbolicFrame frame, int at)
    {
        int site = Site(frame.Flow.Method, at);
        return _repeated.TryGetValue(site, out bool repeated) ? repeated : _repeated[site] = frame.Flow.Reaches(at, at);
    }

    // What an operation gives this time.
    private SymbolicValue Renew(SymbolicState state, SymbolKind kind, int site)
    {
        Runs(state, site);
        return _symbols.Get(kind, site);
    }

    // An operation runs, again if it did before: what it gave the last time becomes what it gave the time before, wherever it still is.
    private void Runs(SymbolicState state, int site)
    {
        if (!_ran.Add(site))
        {
            Age(state, site);
        }
    }

    private void Age(SymbolicState state, int site)
    {
        int[] mine = [.. state.Made.Where(m => _symbols[m].At == site)];
        foreach (int made in mine.Where(m => _symbols[m].Age > 0))
        {
            Record(state, made);
            state.Made.Remove(made);
        }

        Dictionary<int, SymbolicValue> aged = [];
        state.Replace(Aged);
        foreach (int made in mine.Where(m => _symbols[m].Age == 0))
        {
            state.Made.Remove(made);
            state.Made.Add(Aged(SymbolicValue.Of(made)).Symbol!.Value);
        }

        SymbolicValue Aged(SymbolicValue value)
        {
            if (value.Symbol is not { } symbol)
            {
                return value;
            }

            if (aged.TryGetValue(symbol, out SymbolicValue done))
            {
                return done;
            }

            SymbolDefinition of = _symbols[symbol];
            SymbolicValue older = value;
            if (of.At == site && of.Kind is SymbolKind.Result or SymbolKind.Answer or SymbolKind.Made or SymbolKind.Empty)
            {
                older = of.Age == 0 ? _symbols.Get(of with { Age = 1, Of = [.. of.Of.Select(Aged)] }) : default;
            }
            else if (of.Of.Any(static o => o.Symbol is not null))
            {
                ImmutableArray<SymbolicValue> parts = [.. of.Of.Select(Aged)];
                older = parts.AsSpan().SequenceEqual(of.Of.AsSpan()) ? value : _symbols.Get(of with { Of = parts });
            }

            return aged[symbol] = older;
        }
    }

    // Drops what is known of values that nothing can name any more, so that ways which differ only in those are one.
    private void Forget(SymbolicState state)
    {
        if (state.Fields.Count + state.Facts.Count + state.Made.Count + state.Doubts.Count == 0)
        {
            return;
        }

        // What a call gave the last time cannot be had again once nothing holds it. But a missing value does not tell whose it
        // is: while one is held, its object may be any that is still known.
        bool holdsMissing = state.Frames.Exists(static f => f.Variables.Any(static v => v.IsMissing) || f.Stack.Exists(static v => v.IsMissing))
            || state.Fields.Any(static f => f.Key.Field != TheMember && f.Value.IsMissing);

        HashSet<int> named = [];
        foreach (SymbolicFrame frame in state.Frames)
        {
            foreach (SymbolicValue value in frame.Variables)
            {
                Add(value);
            }

            foreach (SymbolicValue value in frame.Stack)
            {
                Add(value);
            }

            if (frame.Makes is { } makes)
            {
                Add(makes);
            }
        }

        AddHeld();
        state.Doubts.RemoveAll(d => d.About.Kind == SymbolicKind.Unknown || (d.About.Symbol is { } asked && !IsNamed(asked)));
        foreach (SymbolicValue value in state.Doubts.SelectMany(static d => d.Known))
        {
            Add(value);
        }

        AddHeld();

        foreach (int made in state.Made.Where(m => !IsNamed(m)).ToArray())
        {
            Record(state, made);
            state.Made.Remove(made);
        }

        foreach ((int, int) place in state.Fields.Keys.Where(f => !IsNamed(f.Holder)).ToArray())
        {
            state.Fields.Remove(place);
        }

        foreach (int symbol in state.Facts.Keys.Where(f => !IsNamed(f)).ToArray())
        {
            state.Facts.Remove(symbol);
        }

        // What the fields of the objects named hold, and those of these.
        void AddHeld()
        {
            int before;
            do
            {
                before = named.Count;
                foreach (((int holder, _), SymbolicValue value) in state.Fields)
                {
                    if (value.Symbol is not null && IsNamed(holder))
                    {
                        Add(value);
                    }
                }
            }
            while (named.Count > before);
        }

        void Add(SymbolicValue value)
        {
            if (value.Symbol is { } symbol && named.Add(symbol))
            {
                // What it is made from can be known by it: a field's address names the object.
                foreach (SymbolicValue part in _symbols[symbol].Of)
                {
                    if (_symbols[symbol].Kind is SymbolKind.FieldAddress or SymbolKind.ElementAddress)
                    {
                        Add(part);
                    }
                }
            }
        }

        bool IsNamed(int symbol) => named.Contains(symbol) || (_symbols[symbol] is var of && (of.Kind switch
        {
            SymbolKind.Statics or SymbolKind.Present or SymbolKind.Field or SymbolKind.Element or SymbolKind.Target or SymbolKind.Call or SymbolKind.Operation
                or SymbolKind.IsType or SymbolKind.FieldAddress or SymbolKind.ElementAddress or SymbolKind.Promise => true,
            SymbolKind.Answer => holdsMissing,
            _ => false,
        }) && of.Of.All(p => p.Symbol is not { } part || IsNamed(part)));
    }
}
