// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection.Emit;
using DumpMiner.Analysis;

namespace DumpMiner.Code;

/// <summary>
/// Finds what the code stored in a field or an element before it reads it. The compiler uses such a value from where the code
/// has it, instead of loading it again: also for the fields of a new object, which then may never be made.
/// </summary>
internal sealed class StoredValues(ExpressionReader expressions)
{
    // How many calls lead from the code that reads to the one that stores: a property's setter, a constructor and its base's.
    private const int MaxCalls = 3;

    // In how many ways the object or the array that is read can have come to where it is.
    private const int MaxPut = 8;

    private readonly Dictionary<CodePlace, IReadOnlyList<CodePlace>?> _found = new(new InSameRun());

    /// <summary>The values that a field or an element can have from there; null when code that is not read may have stored one.</summary>
    public IReadOnlyList<CodePlace>? Before(CodePlace read)
    {
        if (!_found.TryGetValue(read, out IReadOnlyList<CodePlace>? found))
        {
            // What leads to itself, as in a loop, stores nothing more.
            _found[read] = [];
            var search = new Search(expressions, this, read);
            _found[read] = found = search.IsCut ? null : [.. search.Values, .. InStructs(read)];
        }

        return found;
    }

    // The field of a struct that was stored as a whole.
    private IEnumerable<CodePlace> InStructs(CodePlace read) =>
        read.Expression is ILField { Field.OfStruct: true, Target: { } target } field && (target is ILAddress { Of: var of } ? of : target) is (ILField or ILElement) and var holder && Before(read.With(holder)) is { } stored
            ? stored.Select(s => s.With(field with { At = s.Expression.At, Target = s.Expression }))
            : [];

    // Every reading of a method that is called makes a new scope for the same run of it.
    private sealed class InSameRun : IEqualityComparer<CodePlace>
    {
        public bool Equals(CodePlace x, CodePlace y) => x.Scope.Is(y.Scope) && x.Expression.Equals(y.Expression);

        public int GetHashCode(CodePlace place) => HashCode.Combine(place.Scope.Flow, place.Scope.CalledAt, place.Expression.At, place.Expression.GetType());
    }

    private sealed class Search
    {
        private readonly ExpressionReader _expressions;
        private readonly StoredValues _stored;
        private readonly CodePlace _read;

        // The object or the array that is read, and what leads to it.
        private readonly List<CodePlace> _holders = [];

        // What the code put where it reads that object or array from: a new array in a field of the struct that gives its items.
        private readonly List<CodePlace> _put = [];

        public Search(ExpressionReader expressions, StoredValues stored, CodePlace read)
        {
            _expressions = expressions;
            _stored = stored;
            _read = read;
            for (CodePlace? at = HolderOf(read); at is { } holder && _holders.Count < MaxCalls * MaxCalls; at = HolderOf(_holders[^1]))
            {
                _holders.Add(Origin(holder));
            }

            List<CodePlace> places = HolderOf(read) is { } first ? [first] : [];
            for (int i = 0; i < places.Count && !IsCut; i++)
            {
                if (Put(Source(places[i])) is not { } all)
                {
                    IsCut = true;
                    break;
                }

                foreach (CodePlace put in all)
                {
                    CodePlace origin = Origin(put);
                    if (_put.Exists(p => IsSame(p, origin)))
                    {
                        continue;
                    }

                    places.Add(put);
                    _put.Add(origin);
                }

                IsCut |= _put.Count > MaxPut;
            }

            int before = Math.Clamp(read.Expression.At, 0, read.Scope.Flow.Method.Operations.Count - 1);
            for (CodeScope? scope = read.Scope; scope is not null; scope = scope.Caller)
            {
                In(scope, before, 0);
                before = scope.CalledAt;
            }
        }

        public List<CodePlace> Values { get; } = [];

        public bool IsCut { get; private set; }

        // What the code stored where an expression is read from, or what the getter reads that it calls; null when code that is
        // not read may have stored something there.
        private IEnumerable<CodePlace>? Put(CodePlace place) => place.Expression switch
        {
            ILField or ILElement => _stored.Before(place),
            ILCall { Creates: false } call when _expressions.Enter(place.Scope, call) is { } getter => ExpressionReader.Returned(getter),
            _ => [],
        };

        private static CodePlace? HolderOf(CodePlace place) => place.Expression switch
        {
            ILField { Target: { } target } => place.With(target),
            ILElement { Array: var array } => place.With(array),
            ILCall { Creates: false, Arguments: [var on, ..] } => place.With(on),
            _ => null,
        };

        // Everything that a method stores there; in the method that reads, before it does.
        private void In(CodeScope scope, int? before, int calls)
        {
            ILFlow flow = scope.Flow;
            for (int i = 0; i < flow.Method.Operations.Count; i++)
            {
                if (Value(scope, i) is { } value)
                {
                    if (before is not { } read || flow.Reaches(i, read))
                    {
                        Values.Add(new CodePlace(scope, value));
                    }
                }
                else if (calls < MaxCalls && flow.CallAt(i) is { Method.MayInline: true } call && IsGiven(scope, call) && (before is not { } end || flow.Reaches(i, end)))
                {
                    if (_expressions.Enter(scope, call) is { } called)
                    {
                        In(called, null, calls + 1);
                    }
                    else
                    {
                        IsCut |= call.Creates || Sets(call.Method);
                    }
                }
            }
        }

        // Whether a method that is not read is the one that writes the property the field belongs to, or an item of a collection.
        private bool Sets(CodeMember method) => method.Name.StartsWith("set_", StringComparison.Ordinal)
            && (_read.Expression is not ILField { Field.PropertyName: { } property } || method.Name.AsSpan("set_".Length).SequenceEqual(property));

        // The value that an operation stores where the code reads.
        private ILExpression? Value(CodeScope scope, int at) => (_read.Expression, scope.Flow.Method.Operations[at].Code, scope.Flow.Inputs(at)) switch
        {
            (ILField { Target: null, Field: var field }, var code, [var value]) when code == OpCodes.Stsfld && scope.Flow.FieldAt(at)?.Is(field) == true => value,
            (ILField { Target: not null, Field: var field }, var code, [var holder, var value]) when code == OpCodes.Stfld && scope.Flow.FieldAt(at)?.Is(field) == true && IsHolder(scope, holder) => value,
            (ILElement { Indexes: [var read] }, { Name: { } name }, [var array, var index, var value]) when name.StartsWith("stelem", StringComparison.Ordinal) && IsHolder(scope, array)
                && !(read is ILConstant { Value: var one } && index is ILConstant { Value: var other } && !Equals(one, other)) => value,
            _ => null,
        };

        private bool IsHolder(CodeScope scope, ILExpression expression) =>
            _holders is [var holder, ..] && Origin(new CodePlace(scope, expression)) is var origin && (IsSame(holder, origin) || _put.Exists(p => IsSame(p, origin)));

        // Whether a method that is called gets what is read, or makes it.
        private bool IsGiven(CodeScope scope, ILCall call) => _holders.Count > 0
            && ((call.Making is { } made && LeadsToRead(new CodePlace(scope, made))) || call.Arguments.Any(a => LeadsToRead(Origin(new CodePlace(scope, a))))
                || _put.Exists(p => IsFrom(p.Scope, scope, call)));

        private static bool IsFrom(CodeScope made, CodeScope scope, ILCall call)
        {
            for (; made.Caller is { } caller; made = caller)
            {
                if (made.CalledAt == call.At && caller.Is(scope))
                {
                    return true;
                }
            }

            return false;
        }

        private bool LeadsToRead(CodePlace place) => _holders.Exists(h => IsSame(h, place)) || _put.Exists(p => IsSame(p, place));

        private static bool IsSame(CodePlace left, CodePlace right) => (left.Expression, right.Expression) switch
        {
            (ILCall { Creates: true }, ILCall { Creates: true }) or (ILOther, ILOther) => left.Expression.At == right.Expression.At && left.Scope.Is(right.Scope),
            _ => left.Is(right),
        };

        // The expression that an object comes from: the operation that makes it, or where it was read.
        private CodePlace Origin(CodePlace place)
        {
            CodePlace source = Source(place);
            return source.Expression is ILCall { Creates: true } or ILOther ? source : _expressions.Simplify(source);
        }

        // The same as the code has it, with a getter that it calls and not what that reads.
        private CodePlace Source(CodePlace place)
        {
            for (int step = 0; step < MaxSteps; step++)
            {
                _expressions.Step();
                CodePlace? from = place.Expression switch
                {
                    ILConversion { Boxes: false, Value: var value } => place.With(value),
                    ILCast { Value: var value } => place.With(value),
                    ILAddress { Of: var of } => place.With(of),
                    ILArgument { Index: 0 } when place.Scope.Caller is { } caller && caller.Flow.CallAt(place.Scope.CalledAt)?.Making is { } made => new CodePlace(caller, made),
                    ILArgument argument when ExpressionReader.Sources(place) is [null] => place.Scope.Passed(argument.Index),
                    ILLocal when ExpressionReader.Sources(place) is [{ } only] => only,
                    _ => null,
                };
                if (from is not { } next)
                {
                    break;
                }

                place = next;
            }

            return place;
        }

        private const int MaxSteps = 16;
    }
}
