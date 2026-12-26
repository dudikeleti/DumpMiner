// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace DumpMiner.Code;

/// <summary>What a number can be, or whether a reference is null, after the tests that a way through a method passed.</summary>
internal readonly record struct SymbolicRange(long Min, long Max, bool NotZero)
{
    public static readonly SymbolicRange Any = new(long.MinValue, long.MaxValue, NotZero: false);

    /// <summary>Whether no value is left.</summary>
    public bool IsEmpty => Min > Max || (NotZero && Min == 0 && Max == 0);

    /// <summary>Whether it is something other than zero; null when it can be either.</summary>
    public bool? IsSet => NotZero || Min > 0 || Max < 0 ? true : Min == 0 && Max == 0 ? false : null;

    /// <summary>What a value can be that is in this range or in another one.</summary>
    public SymbolicRange Or(SymbolicRange other) => new(Math.Min(Min, other.Min), Math.Max(Max, other.Max), IsSet == true && other.IsSet == true);

    /// <summary>What is left when it also is, or is not, the number.</summary>
    public SymbolicRange Equal(long number, bool equal) => equal ? this with { Min = Math.Max(Min, number), Max = Math.Min(Max, number) }
        : number == 0 ? this with { NotZero = true }
        : number == Min ? this with { Min = Min + 1 }
        : number == Max ? this with { Max = Max - 1 }
        : this;

    /// <summary>What is left when it is also more than the number, or not.</summary>
    public SymbolicRange Above(long number, bool above) => above
        ? number == long.MaxValue ? this with { Min = 1, Max = 0 } : this with { Min = Math.Max(Min, number + 1) }
        : this with { Max = Math.Min(Max, number) };

    /// <summary>What is left when it is also less than the number, or not.</summary>
    public SymbolicRange Below(long number, bool below) => below
        ? number == long.MinValue ? this with { Min = 1, Max = 0 } : this with { Max = Math.Min(Max, number - 1) }
        : this with { Min = Math.Max(Min, number) };
}

/// <summary>A run of a method while its ways are followed.</summary>
internal sealed class SymbolicFrame(ILFlow flow, SymbolicValue[] variables, bool ofProgram)
{
    public ILFlow Flow => flow;

    /// <summary>Whether the method is the program's own or a library's, and not a part of .NET.</summary>
    public bool OfProgram => ofProgram;

    /// <summary>The operation that runs next; in a frame that called another, the one after the call.</summary>
    public int At { get; set; }

    /// <summary>The arguments, and the local variables after them.</summary>
    public SymbolicValue[] Variables { get; private init; } = variables;

    public List<SymbolicValue> Stack { get; private init; } = [];

    /// <summary>Where control goes on after the finally block that runs now, the next first.</summary>
    public ImmutableStack<int> Leaving { get; set; } = [];

    /// <summary>The object that the method makes, for a constructor that <c>newobj</c> called.</summary>
    public SymbolicValue? Makes { get; init; }

    /// <summary>Which of the inputs of the call was the member's missing value; -1 for none.</summary>
    public int Given { get; init; } = -1;

    /// <summary>Drops the values of the variables that nothing reads any more from an operation on, that one included.</summary>
    public void DropUnread(int from)
    {
        ReadOnlySpan<bool> live = flow.LiveAt(from);
        for (int i = 0; i < Variables.Length; i++)
        {
            Variables[i] = live[i] ? Variables[i] : default;
        }
    }

    public SymbolicFrame Clone() => new(flow, [], ofProgram)
    {
        At = At,
        Variables = [.. Variables],
        Stack = [.. Stack],
        Leaving = Leaving,
        Makes = Makes,
        Given = Given,
    };

    public bool Is(SymbolicFrame other) => ReferenceEquals(flow, other.Flow) && At == other.At && Makes == other.Makes
        && Variables.AsSpan().SequenceEqual(other.Variables) && Stack.SequenceEqual(other.Stack) && Leaving.SequenceEqual(other.Leaving);
}

/// <summary>
/// A test on the way whose outcome may tell whether the member has a value, in a way that is not known: until the ways that
/// part there meet again, a use of the value may be safe.
/// </summary>
/// <param name="Depth">How many frames there were.</param>
/// <param name="Meeting">The operation of the last of them at which the ways meet; -1 when they do not.</param>
/// <param name="About">The object that was asked, whose member it may tell of; the missing value itself when that was given.</param>
/// <param name="Known">The variables and the stack of the frame at the test: a way that changed them still tells what the test gave.</param>
internal sealed record SymbolicDoubt(int Depth, int Meeting, SymbolicValue About, ImmutableArray<SymbolicValue> Known)
{
    public bool Equals(SymbolicDoubt? other) => other is not null && Depth == other.Depth && Meeting == other.Meeting && About == other.About && Known.AsSpan().SequenceEqual(other.Known.AsSpan());

    public override int GetHashCode() => HashCode.Combine(Depth, Meeting, About);
}

/// <summary>Everything known at one place of one way through a method, and through the methods that it called on the way.</summary>
internal sealed class SymbolicState : IEquatable<SymbolicState>
{
    /// <summary>The frames, the method followed first.</summary>
    public List<SymbolicFrame> Frames { get; private init; } = [];

    /// <summary>What fields hold: by the object or struct, and the field.</summary>
    public Dictionary<(int Holder, int Field), SymbolicValue> Fields { get; private init; } = [];

    /// <summary>What the tests on the way told of symbols.</summary>
    public Dictionary<int, SymbolicRange> Facts { get; private init; } = [];

    /// <summary>The objects that the method followed made and that have the member.</summary>
    public HashSet<int> Made { get; private init; } = [];

    /// <summary>The tests whose outcome may tell of the member, the last one last.</summary>
    public List<SymbolicDoubt> Doubts { get; private init; } = [];

    public SymbolicFrame Top => Frames[^1];

    public SymbolicState Clone() => new()
    {
        Frames = [.. Frames.Select(static f => f.Clone())],
        Fields = new(Fields),
        Facts = new(Facts),
        Made = [.. Made],
        Doubts = [.. Doubts],
    };

    public bool Equals(SymbolicState? other)
    {
        if (other is null || Frames.Count != other.Frames.Count || Fields.Count != other.Fields.Count || Facts.Count != other.Facts.Count || !Made.SetEquals(other.Made) || !Doubts.SequenceEqual(other.Doubts))
        {
            return false;
        }

        for (int i = Frames.Count - 1; i >= 0; i--)
        {
            if (!Frames[i].Is(other.Frames[i]))
            {
                return false;
            }
        }

        foreach (((int, int) place, SymbolicValue value) in Fields)
        {
            if (!other.Fields.TryGetValue(place, out SymbolicValue same) || same != value)
            {
                return false;
            }
        }

        foreach ((int symbol, SymbolicRange range) in Facts)
        {
            if (!other.Facts.TryGetValue(symbol, out SymbolicRange same) || same != range)
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as SymbolicState);

    public override int GetHashCode()
    {
        HashCode hash = default;
        hash.Add(Frames.Count);
        foreach (SymbolicFrame frame in Frames)
        {
            hash.Add(frame.At);
            foreach (SymbolicValue value in frame.Variables)
            {
                hash.Add(value);
            }

            foreach (SymbolicValue value in frame.Stack)
            {
                hash.Add(value);
            }

            foreach (int next in frame.Leaving)
            {
                hash.Add(next);
            }
        }

        foreach (SymbolicDoubt doubt in Doubts)
        {
            hash.Add(doubt);
        }

        // The entries of a dictionary come in no order.
        int entries = 0;
        foreach (((int, int) place, SymbolicValue value) in Fields)
        {
            entries ^= HashCode.Combine(place, value);
        }

        foreach ((int symbol, SymbolicRange range) in Facts)
        {
            entries ^= HashCode.Combine(symbol, range);
        }

        hash.Add(entries);
        return hash.ToHashCode();
    }

    /// <summary>
    /// Puts other values in the place of some everywhere; what was known of a value that nothing is known of any more is dropped.
    /// </summary>
    public void Replace(Func<SymbolicValue, SymbolicValue> with)
    {
        foreach (SymbolicFrame frame in Frames)
        {
            for (int i = 0; i < frame.Variables.Length; i++)
            {
                frame.Variables[i] = with(frame.Variables[i]);
            }

            for (int i = 0; i < frame.Stack.Count; i++)
            {
                frame.Stack[i] = with(frame.Stack[i]);
            }
        }

        for (int i = 0; i < Doubts.Count; i++)
        {
            Doubts[i] = Doubts[i] with { About = with(Doubts[i].About), Known = [.. Doubts[i].Known.Select(with)] };
        }

        KeyValuePair<(int Holder, int Field), SymbolicValue>[] fields = [.. Fields];
        Fields.Clear();
        foreach (((int holder, int field), SymbolicValue value) in fields)
        {
            if (with(SymbolicValue.Of(holder)).Symbol is { } moved)
            {
                Fields[(moved, field)] = with(value);
            }
        }

        KeyValuePair<int, SymbolicRange>[] facts = [.. Facts];
        Facts.Clear();
        foreach ((int symbol, SymbolicRange range) in facts)
        {
            if (with(SymbolicValue.Of(symbol)).Symbol is { } moved)
            {
                Facts[moved] = range;
            }
        }
    }
}
