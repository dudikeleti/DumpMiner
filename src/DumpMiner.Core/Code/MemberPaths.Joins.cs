// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace DumpMiner.Code;

// Each test can double the ways through a method. Where too many of them meet, those that agree on what the member holds go
// on as one, and what they differ in is not known any more.
internal sealed partial class MemberPaths
{
    // How many ways go on from one place each by itself in the method followed; in one that it calls, a quarter of those of its
    // caller.
    private const int MaxWays = 16;

    // How many come to a place before a test that may tell of the member, on one of those that go on as one, counts for all.
    private const int MaxDoubted = 4 * MaxWays;

    /// <summary>The ways that came to the places of a method where ways meet.</summary>
    private sealed class MetWays
    {
        public HashSet<SymbolicState> Seen { get; } = [];

        /// <summary>How many different ones came to each place.</summary>
        public Dictionary<int, int> Count { get; } = [];

        /// <summary>Those that go on as one, by what is the same in them.</summary>
        public Dictionary<SymbolicState, SymbolicState> Joined { get; } = [];
    }

    // How a way that comes to a place where ways meet goes on; null when others before it cover it.
    private SymbolicState? GoOn(MetWays met, SymbolicState state)
    {
        if (!met.Seen.Add(state))
        {
            return null;
        }

        ref int count = ref CollectionsMarshal.GetValueRefOrAddDefault(met.Count, state.Top.At, out _);
        if (++count <= Math.Max(1, MaxWays >> (2 * (state.Frames.Count - 1))))
        {
            return state.Clone();
        }

        int site = Site(state.Top.Flow.Method, state.Top.At);
        SymbolicState joined = state.Clone();
        Rename(joined, site);
        SymbolicState same = Same(joined, count <= MaxDoubted);
        if (met.Joined.TryGetValue(same, out SymbolicState? before))
        {
            joined = Join(before, joined, site);
            if (joined.Equals(before))
            {
                return null;
            }
        }

        met.Joined[same] = joined;
        return joined.Clone();
    }

    // What tells the ways that go on by themselves from others: what the member holds, where its missing value went, and
    // what was asked about it.
    private SymbolicState Same(SymbolicState state, bool byDoubts)
    {
        SymbolicState same = state.Clone();
        same.Facts.Clear();
        foreach (SymbolicFrame frame in same.Frames)
        {
            foreach (ref SymbolicValue value in frame.Variables.AsSpan())
            {
                value = TellsOfMember(value) ? value : default;
            }

            foreach (ref SymbolicValue value in CollectionsMarshal.AsSpan(frame.Stack))
            {
                value = TellsOfMember(value) ? value : default;
            }
        }

        foreach (((int holder, int field), SymbolicValue value) in state.Fields)
        {
            if (TellsOfMember(value) || (field == _iterator?.Field && value.Known is not null))
            {
                continue;
            }

            if (field == TheMember)
            {
                same.Fields[(holder, field)] = IsSet(state, value) == true ? SymbolicValue.One : default;
            }
            else
            {
                same.Fields.Remove((holder, field));
            }
        }

        same.Doubts.Clear();
        if (byDoubts)
        {
            same.Doubts.AddRange(state.Doubts.Select(static d => d with { Known = [] }));
        }

        return same;
    }

    private bool TellsOfMember(SymbolicValue value) => value.IsMissing || ToldFrom(value).Length > 0;

    private SymbolicState Join(SymbolicState one, SymbolicState other, int site)
    {
        SymbolicState joined = one.Clone();
        for (int frame = 0; frame < joined.Frames.Count; frame++)
        {
            Values(joined.Frames[frame].Variables, other.Frames[frame].Variables, frame, OfVariables);
            Values(CollectionsMarshal.AsSpan(joined.Frames[frame].Stack), CollectionsMarshal.AsSpan(other.Frames[frame].Stack), frame, OfStack);
        }

        foreach ((int Holder, int Field) place in one.Fields.Keys.Union(other.Fields.Keys).ToArray())
        {
            joined.Fields[place] = Either(In(one, place), In(other, place), [SymbolicValue.Of(place.Holder), Number(place.Field)]);
        }

        joined.Facts.Clear();
        foreach ((int symbol, SymbolicRange range) in one.Facts)
        {
            if (other.Facts.TryGetValue(symbol, out SymbolicRange also) && range.Or(also) is var either && either != SymbolicRange.Any)
            {
                joined.Facts.Add(symbol, either);
            }
        }

        foreach (SymbolicDoubt doubt in other.Doubts.Except(one.Doubts))
        {
            int known = joined.Doubts.FindIndex(d => d.Depth == doubt.Depth && d.Meeting == doubt.Meeting && d.About == doubt.About);
            if (known >= 0)
            {
                joined.Doubts[known] = doubt with { Known = [] };
            }
            else
            {
                joined.Doubts.Add(doubt);
            }
        }

        return joined;

        void Values(Span<SymbolicValue> of, ReadOnlySpan<SymbolicValue> and, int frame, int part)
        {
            for (int i = 0; i < of.Length; i++)
            {
                of[i] = Either(of[i], and[i], [Number(frame), Number(part), Number(i)]);
            }
        }

        SymbolicValue Either(SymbolicValue a, SymbolicValue b, ImmutableArray<SymbolicValue> place) => a == b ? a
            : _symbols.Get(IsSet(one, a) == true && IsSet(other, b) == true ? SymbolKind.Something : SymbolKind.Joined, site, [.. place, Number(Differs)]);

        SymbolicValue In(SymbolicState state, (int Holder, int Field) place) => state.Fields.TryGetValue(place, out SymbolicValue value) ? value
            : _symbols[place.Holder].Kind == SymbolKind.Empty ? SymbolicValue.Zero
            : default;
    }

    private const int OfVariables = 0;
    private const int OfStack = 1;
    private const int OfDoubts = 2;
    private const int Differs = -1;

    private static SymbolicValue Number(long number) => new(SymbolicKind.Number, number);

    // Ways that differ only in where their values come from have the same ones once each is named by the first place that holds it.
    private void Rename(SymbolicState state, int site)
    {
        Dictionary<int, SymbolicValue> names = [];
        List<(SymbolicValue Value, ImmutableArray<SymbolicValue> Place)> held = [];
        foreach ((int f, SymbolicFrame frame) in state.Frames.Index())
        {
            held.AddRange(frame.Variables.Select((v, i) => (v, ImmutableArray.Create(Number(f), Number(OfVariables), Number(i)))));
            held.AddRange(frame.Stack.Select((v, i) => (v, ImmutableArray.Create(Number(f), Number(OfStack), Number(i)))));
        }

        held.AddRange(state.Doubts.Select(static (d, i) => (d.About, ImmutableArray.Create(Number(0), Number(OfDoubts), Number(i)))));
        while (held.Count > 0)
        {
            // What an operation gave comes first: other values are made from it.
            foreach ((SymbolicValue value, ImmutableArray<SymbolicValue> place) in held)
            {
                if (value.Symbol is { } symbol && IsGiven(value))
                {
                    names.TryAdd(symbol, _symbols.Get(SymbolKind.Joined, site, place.AsSpan()));
                }
            }

            foreach ((SymbolicValue value, ImmutableArray<SymbolicValue> place) in held)
            {
                Name(value, place);
            }

            held = [.. state.Fields.Where(f => f.Value.Symbol is { } held && !names.ContainsKey(held)).OrderBy(static f => f.Key)
                .Select(f => (f.Value, Holder: Name(SymbolicValue.Of(f.Key.Holder), []), f.Key.Field)).Where(static f => f.Holder.Symbol is not null)
                .Select(static f => (f.Value, ImmutableArray.Create(f.Holder, Number(f.Field))))];
        }

        state.Replace(value => Name(value, []));

        // The name of a value in a place; unknown for one that no place holds, or that is made from one.
        SymbolicValue Name(SymbolicValue value, ImmutableArray<SymbolicValue> place)
        {
            if (value.Symbol is not { } symbol)
            {
                return value;
            }

            if (names.TryGetValue(symbol, out SymbolicValue name))
            {
                return name;
            }

            SymbolDefinition of = _symbols[symbol];
            if (!of.Of.Any(static o => o.Symbol is not null) && !IsGiven(value))
            {
                return names[symbol] = value;
            }

            // An address and what the member holds are known to be there: only what they are made from gets another name.
            bool keeps = of.Kind is SymbolKind.Present or SymbolKind.Promise or SymbolKind.FieldAddress or SymbolKind.ElementAddress || TellsOfMember(value);
            SymbolicValue[] parts = [.. of.Of.Select((o, i) => Name(o, keeps && !place.IsEmpty ? place.Add(Number(i)) : []))];
            if (!IsGiven(value) && !parts.Contains(default))
            {
                return names[symbol] = _symbols.Get(of with { Of = [.. parts] });
            }

            return place.IsEmpty ? default : names[symbol] = _symbols.Get(SymbolKind.Joined, site, place.AsSpan());
        }

        // Whether nothing but the place where the value came from tells it from others.
        bool IsGiven(SymbolicValue value) => _symbols[value.Symbol!.Value].Kind is SymbolKind.Answer or SymbolKind.Result or SymbolKind.Joined && !TellsOfMember(value);
    }
}
