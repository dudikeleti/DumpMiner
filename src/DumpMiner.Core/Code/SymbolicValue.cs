// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace DumpMiner.Code;

/// <summary>What kind of value a method has somewhere while its ways are followed.</summary>
internal enum SymbolicKind : byte
{
    /// <summary>A value that nothing is known of, not even whether another one is the same.</summary>
    Unknown,

    /// <summary>A whole number; null, false and an empty struct are 0.</summary>
    Number,

    /// <summary>What the member holds when it has no value. The number is 1 when the method followed read it itself, 0 when a method that it calls did.</summary>
    Missing,

    /// <summary>A value that is not known, but told from others: the number is its symbol.</summary>
    Symbol,
}

/// <summary>A value while the ways through a method are followed.</summary>
internal readonly record struct SymbolicValue(SymbolicKind Kind, long Number)
{
    public static readonly SymbolicValue Zero = new(SymbolicKind.Number, 0);

    public static readonly SymbolicValue One = new(SymbolicKind.Number, 1);

    public bool IsMissing => Kind == SymbolicKind.Missing;

    /// <summary>The number it is known to be; null for a symbol and for a value that nothing is known of.</summary>
    public long? Known => Kind switch
    {
        SymbolicKind.Number => Number,
        SymbolicKind.Missing => 0,
        _ => null,
    };

    /// <summary>Its symbol; null for any other value.</summary>
    public int? Symbol => Kind == SymbolicKind.Symbol ? (int)Number : null;

    public static SymbolicValue Of(int symbol) => new(SymbolicKind.Symbol, symbol);
}

/// <summary>What a symbol stands for.</summary>
internal enum SymbolKind : byte
{
    /// <summary>What the caller passed as an argument.</summary>
    Argument,

    /// <summary>What an operation gave, the last time it ran.</summary>
    Result,

    /// <summary>What a call gave whose code is not followed, the last time it ran. It is made from what the call got.</summary>
    Answer,

    /// <summary>An object that an operation made, the last time it ran.</summary>
    Made,

    /// <summary>A struct that started empty.</summary>
    Empty,

    /// <summary>Something that is never null or zero: a string of the code, a boxed number, a new array, a delegate.</summary>
    Something,

    /// <summary>The place of the static fields.</summary>
    Statics,

    /// <summary>The value that the member of an object has, where it has one.</summary>
    Present,

    /// <summary>What a field held when the method first read it.</summary>
    Field,

    /// <summary>An element of an array.</summary>
    Element,

    /// <summary>What an address that is not known points to.</summary>
    Target,

    /// <summary>What a method gives for the same arguments each time: a property, a comparison.</summary>
    Call,

    /// <summary>The result of an operation on numbers, a comparison included.</summary>
    Operation,

    /// <summary>Whether an object is of a type.</summary>
    IsType,

    /// <summary>The address of a variable of the frame at a depth.</summary>
    VariableAddress,

    /// <summary>The address of a field.</summary>
    FieldAddress,

    /// <summary>The address of an element of an array.</summary>
    ElementAddress,

    /// <summary>A task, or what waits for it, whose result the member's is.</summary>
    Promise,

    /// <summary>What a variable, the stack or a field holds where many ways through the method meet and go on as one.</summary>
    Joined,
}

/// <summary>A symbol's definition: two with the same one are the same value.</summary>
/// <param name="Kind">What it stands for.</param>
/// <param name="At">Where in the code it was made, or which member, type or operation it is about.</param>
/// <param name="Age">For what an operation gives each time it runs: 0 for the last time, 1 for the time before.</param>
/// <param name="Of">The values it is made from.</param>
internal sealed record SymbolDefinition(SymbolKind Kind, int At, int Age, ImmutableArray<SymbolicValue> Of)
{
    public bool Equals(SymbolDefinition? other) => other is not null && Kind == other.Kind && At == other.At && Age == other.Age && Of.AsSpan().SequenceEqual(other.Of.AsSpan());

    public override int GetHashCode()
    {
        HashCode hash = default;
        hash.Add(Kind);
        hash.Add(At);
        hash.Add(Age);
        foreach (SymbolicValue value in Of)
        {
            hash.Add(value);
        }

        return hash.ToHashCode();
    }
}

/// <summary>The symbols of the ways through one method, each definition once.</summary>
internal sealed class SymbolTable
{
    // Names of names, such as the fields of a list's nodes, end here: a longer one is a new value each time.
    private const int MaxDepth = 5;

    private readonly List<(SymbolDefinition Definition, int Depth)> _symbols = [];
    private readonly Dictionary<SymbolDefinition, int> _known = [];

    public SymbolDefinition this[int symbol] => _symbols[symbol].Definition;

    /// <summary>The symbol of a definition; <see cref="SymbolicKind.Unknown"/> when it is made from a value that is not told from others, or from too many others.</summary>
    public SymbolicValue Get(SymbolKind kind, int at, params ReadOnlySpan<SymbolicValue> of) => Get(new SymbolDefinition(kind, at, 0, [.. of]));

    public SymbolicValue Get(SymbolDefinition definition)
    {
        if (_known.TryGetValue(definition, out int symbol))
        {
            return SymbolicValue.Of(symbol);
        }

        int depth = 0;
        foreach (SymbolicValue value in definition.Of)
        {
            if (value.Kind == SymbolicKind.Unknown)
            {
                return default;
            }

            depth = Math.Max(depth, value.Symbol is { } inner ? _symbols[inner].Depth + 1 : 0);
        }

        if (depth > MaxDepth)
        {
            return default;
        }

        _symbols.Add((definition, depth));
        _known.Add(definition, _symbols.Count - 1);
        return SymbolicValue.Of(_symbols.Count - 1);
    }
}
