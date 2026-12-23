// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

// A program can also find out whether the member has a value by asking something that is not followed here: a flag of the
// object, or a method that is given the object or the value. What only one answer leads to is not reported.
internal sealed partial class MemberPaths
{
    // Of what says yes or no: which of the values that its symbol is made from can be an object that has the member.
    private readonly Dictionary<(SymbolKind Kind, int At), int[]> _asked = [];
    private readonly Dictionary<int, SymbolicValue[]> _told = [];

    // The way goes on from a test of a value: from here to where the ways meet it knows what the test gave.
    private void Doubt(SymbolicState state, SymbolicValue tested, int meeting)
    {
        foreach (SymbolicValue asked in ToldFrom(tested))
        {
            if (meeting < 0)
            {
                Last(state, asked);
            }
            else if (!state.Doubts.Contains(Lasting(asked)))
            {
                Add(state.Doubts, new SymbolicDoubt(state.Frames.Count, meeting, asked, Known(state, meeting)));
            }
        }
    }

    // A test that runs again, in a loop, adds nothing: when something changed since the last time, the ways do not meet as they parted.
    private static void Add(List<SymbolicDoubt> doubts, SymbolicDoubt doubt)
    {
        int same = doubts.FindIndex(d => d.Depth == doubt.Depth && d.Meeting == doubt.Meeting && d.About == doubt.About);
        if (same < 0)
        {
            doubts.Add(doubt);
        }
        else if (!doubts[same].Equals(doubt))
        {
            doubts[same] = doubt with { Known = [] };
        }
    }

    private static SymbolicDoubt Lasting(SymbolicValue about) => new(0, -1, about, []);

    // The ways that a test parted meet here: a way on which nothing changed is again the same as it was before the test.
    private void Meet(SymbolicState state)
    {
        for (int i = state.Doubts.Count - 1; i >= 0; i--)
        {
            SymbolicDoubt doubt = state.Doubts[i];
            if (doubt.Meeting != state.Top.At || doubt.Depth != state.Frames.Count)
            {
                continue;
            }

            state.Doubts.RemoveAt(i);
            if (!doubt.Known.AsSpan().SequenceEqual(Known(state, doubt.Meeting).AsSpan()))
            {
                Last(state, doubt.About);
            }
        }
    }

    // A frame ends on a way that a test in it parted: its caller only goes on because of what the test gave.
    private static void KeepDoubts(SymbolicState state)
    {
        foreach (SymbolicDoubt doubt in state.Doubts.Where(d => d.Depth == state.Frames.Count).ToArray())
        {
            state.Doubts.Remove(doubt);
            Last(state, doubt.About);
        }
    }

    private static void Last(SymbolicState state, SymbolicValue about)
    {
        if (!state.Doubts.Contains(Lasting(about)))
        {
            state.Doubts.Add(Lasting(about));
        }
    }

    // The variables of the frame that something still reads after an operation, wherever the compiler keeps them, and its stack.
    private ImmutableArray<SymbolicValue> Known(SymbolicState state, int after) =>
    [
        .. state.Top.Variables.Where((_, i) => state.Top.Flow.LiveAt(after)[i]),
        .. state.Top.Stack,
        .. state.Fields.Where(f => _kept.Contains(f.Key.Field)).OrderBy(static f => f.Key).Select(static f => f.Value),
    ];

    // Whether the use of a missing value depends on a test that may have told that it is there.
    private bool IsDoubted(SymbolicState state) => state.Doubts.Exists(d => d.About.IsMissing || (d.About.Symbol is { } asked
        && (IsMissingOf(state, asked) || state.Fields.Any(f => f.Key.Field == TheMember && f.Value.IsMissing
            && _symbols[f.Key.Holder] is { Kind: SymbolKind.Call, Of: var parts } && parts.Contains(d.About)))));

    private bool IsMissingOf(SymbolicState state, int holder) => state.Fields.TryGetValue((holder, TheMember), out SymbolicValue value) ? value.IsMissing
        : _symbols[holder].Kind is SymbolKind.Made or SymbolKind.Empty;

    // What a value was told from: the missing value, or the objects that were asked something of themselves.
    private SymbolicValue[] ToldFrom(SymbolicValue value)
    {
        if (value.Symbol is not { } symbol)
        {
            return [];
        }

        if (_told.TryGetValue(symbol, out SymbolicValue[]? known))
        {
            return known;
        }

        SymbolDefinition of = _symbols[symbol];
        HashSet<SymbolicValue> from = [];
        if (of.Kind is SymbolKind.Operation or SymbolKind.IsType or SymbolKind.Element or SymbolKind.Call or SymbolKind.Field or SymbolKind.Answer)
        {
            foreach (SymbolicValue part in of.Of)
            {
                from.UnionWith(part.IsMissing ? [Nothing] : ToldFrom(part));
            }

            from.UnionWith(_asked.GetValueOrDefault((of.Kind, of.At), []).Where(i => i < of.Of.Length && of.Of[i].Symbol is not null).Select(i => of.Of[i]));
        }

        return _told[symbol] = [.. from];
    }

    // A method that says yes or no is asked about the objects it gets, and a static one of the type about its static fields.
    private void Asks(SymbolKind kind, int at, CodeMember called, int first, int skipped)
    {
        if (!_asked.ContainsKey((kind, at)))
        {
            bool ofType = _scan.IsOwner(called.Type);
            IEnumerable<int> given = Enumerable.Range(0, called.Parameters.Length).Where(i => _scan.IsOwner(called.Parameters[i].Type.Name)).Select(i => first + i);
            _asked[(kind, at)] = [.. (ofType && (first > 0 || called.Parameters.Length == 0) ? given.Prepend(0) : given).Select(i => i + skipped)];
        }
    }

    // Whether a type is that of an answer to a yes or no question, or of a task that gives one.
    private static bool IsYesOrNo(DeclaredType type) => type.Kind == ClrElementType.Boolean || (IsTask(type) && type.Name.EndsWith("<bool>", StringComparison.Ordinal));
}
