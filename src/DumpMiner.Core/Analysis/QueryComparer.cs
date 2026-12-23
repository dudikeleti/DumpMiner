// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Compares values of the heap with the constant of one <see cref="HeapQueryCondition"/>. What the constant means depends
/// on the value it meets: <c>5</c> is five of a whole number and of a decimal, and <c>Paid</c> is a member of the enum the
/// field has. A constant that means nothing for a value does not match it, and is a problem to report when it never
/// meets one it can be compared with.
/// </summary>
internal sealed class QueryComparer(HeapQueryCondition condition, ValueKeys keys)
{
    private const DateTimeStyles AsWritten = DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal;

    private readonly Dictionary<(ValueForm Form, ulong Enum), Operand> _operands = [];
    private readonly Dictionary<ulong, bool> _typeNames = [];
    private readonly StringComparison _comparison = condition.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private (ValueForm Form, ulong Enum) _lastKind;
    private Operand? _last;
    private ValueKey? _same;
    private int _sameLength;

    public HeapQueryCondition Condition { get; } = condition;

    /// <summary>Whether a value could be compared with the constant, or was null.</summary>
    public bool Compared { get; private set; }

    /// <summary>Whether the constant was compared with what is in a string, so that the answer tells of it.</summary>
    public bool ComparedText { get; private set; }

    /// <summary>Why the constant could not be compared with a value it met; null when it always could.</summary>
    public string? Problem { get; private set; }

    /// <summary>The value the condition is <c>same-as</c>: what another object has at the same path.</summary>
    public void SameAs(HeapValue value)
    {
        _same = keys.Of(value);
        _sameLength = value.Form == ValueForm.Text ? (int)value.Bits : -1;
    }

    /// <summary>Whether the value matches; null when it, or its text, could not be read. A value the object does not have never matches.</summary>
    public bool? Matches(HeapValue value)
    {
        switch (value.Form)
        {
            case ValueForm.Absent:
                return false;
            case ValueForm.Unreadable:
                return null;
        }

        if (Condition.Op == QueryOperator.SameAs)
        {
            Compared = true;
            return value.Form == ValueForm.Text && (int)value.Bits != _sameLength ? false : keys.Of(value) is { } key ? key == _same : null;
        }

        bool isNull = Condition.Value.Kind == JsonValueKind.Null;
        if (value.Form == ValueForm.Null || isNull)
        {
            // A null says nothing of whether the constant fits the values that are not.
            Compared |= isNull;
            return (value.Form == ValueForm.Null && isNull) == (Condition.Op == QueryOperator.Eq) && Condition.Op is QueryOperator.Eq or QueryOperator.Ne;
        }

        Operand operand = OperandFor(value);
        if (operand.Problem is not null)
        {
            Problem ??= operand.Problem;

            // What cannot be compared is not equal.
            return Condition.Op == QueryOperator.Ne;
        }

        Compared = true;
        return value.Form switch
        {
            ValueForm.Text => Text(value),
            ValueForm.TypeName => TypeName(value.Type!),
            ValueForm.Character when Condition.IgnoreCase => Holds(char.ToUpperInvariant((char)value.Bits).CompareTo(char.ToUpperInvariant((char)operand.Value.Bits))),
            ValueForm.Object => Holds(value.Address.CompareTo(operand.Value.Address)),
            ValueForm.Integer when operand.Value.Form == ValueForm.Decimal => Holds(Compare(value.Integer, operand.Value.Decimal)),
            ValueForm.Integer => Holds(value.Integer.CompareTo(operand.Value.Integer)),
            ValueForm.Decimal => Holds(value.Decimal.CompareTo(operand.Value.Decimal)),
            ValueForm.Single or ValueForm.Double => Holds(value.Double, operand.Value.Double),
            ValueForm.Boolean or ValueForm.Character or ValueForm.Guid => Holds(value.Bits.CompareTo(operand.Value.Bits)),
            _ => Holds(value.Ticks.CompareTo(operand.Value.Ticks)),
        };
    }

    private bool Holds(int order) => Condition.Op switch
    {
        QueryOperator.Eq => order == 0,
        QueryOperator.Ne => order != 0,
        QueryOperator.Lt => order < 0,
        QueryOperator.Le => order <= 0,
        QueryOperator.Gt => order > 0,
        _ => order >= 0,
    };

    // As C# compares them: not a number is neither less nor more than any number, nor equal to one.
    private bool Holds(double value, double other) => double.IsNaN(value) || double.IsNaN(other)
        ? Condition.Op == QueryOperator.Ne
        : Holds(value < other ? -1 : value > other ? 1 : 0);

    // Decimals reach further than 64-bit numbers, and every 64-bit number is a decimal.
    private static int Compare(Int128 value, decimal other) => ((decimal)value).CompareTo(other);

    private bool? Text(HeapValue value)
    {
        ComparedText = true;
        (ulong at, int length, string text) = (value.Address, (int)value.Bits, Condition.Value.Text);
        bool? found = Condition.Op switch
        {
            QueryOperator.Contains => keys.Text.Contains(at, length, text, _comparison),
            QueryOperator.StartsWith => keys.Text.StartsWith(at, length, text, _comparison),
            QueryOperator.EndsWith => keys.Text.EndsWith(at, length, text, _comparison),
            _ => keys.Text.Equals(at, length, text, _comparison),
        };
        return found ^ (Condition.Op == QueryOperator.Ne);
    }

    private bool TypeName(ClrType type)
    {
        if (!_typeNames.TryGetValue(type.MethodTable, out bool matches))
        {
            (string name, string text) = (type.DisplayName ?? HeapGraph.UnknownType, Condition.Value.Text);
            matches = Condition.Op switch
            {
                QueryOperator.Contains => name.Contains(text, _comparison),
                QueryOperator.StartsWith => name.StartsWith(text, _comparison),
                QueryOperator.EndsWith => name.EndsWith(text, _comparison),
                _ => name.Equals(text, _comparison) ^ (Condition.Op == QueryOperator.Ne),
            };
            _typeNames.Add(type.MethodTable, matches);
        }

        return matches;
    }

    private Operand OperandFor(HeapValue value)
    {
        var kind = (value.Form, value.Form == ValueForm.Integer && value.Type is { } type ? type.MethodTable : 0);
        if (_last is null || kind != _lastKind)
        {
            if (!_operands.TryGetValue(kind, out _last))
            {
                _operands.Add(kind, _last = Read(value));
            }

            _lastKind = kind;
        }

        return _last;
    }

    private Operand Read(HeapValue value)
    {
        QueryLiteral literal = Condition.Value;
        bool isText = literal.Kind == JsonValueKind.String;
        bool isNumber = literal.Kind == JsonValueKind.Number;
        bool search = Condition.Op is QueryOperator.Contains or QueryOperator.StartsWith or QueryOperator.EndsWith;
        bool order = Condition.Op is QueryOperator.Lt or QueryOperator.Le or QueryOperator.Gt or QueryOperator.Ge;
        string text = literal.Text;
        if (value.Form is ValueForm.Text or ValueForm.TypeName)
        {
            string what = value.Form == ValueForm.Text ? "text" : "the name of a type";
            return !isText ? Wrong($"is {what}, so what it is compared with must be text, in quotes: \"{(isNumber ? text : literal)}\"")
                : order ? Wrong($"is {what}, which has no order: use eq, ne, contains, starts-with or ends-with")
                : new Operand(value);
        }

        if (search)
        {
            return Wrong($"is not text, so {AnalysisJsonContext.Wire(Condition.Op)} cannot look in it");
        }

        switch (value.Form)
        {
            case ValueForm.Boolean:
                return literal.Kind is JsonValueKind.True or JsonValueKind.False ? new(HeapValue.Of(literal.Kind == JsonValueKind.True)) : WantsOther("true or false");
            case ValueForm.Integer when isText && value.Type is { } enumType:
                return Member(enumType, text);
            case ValueForm.Integer:
                // An address or a mask is written in hexadecimal, which JSON has only as text.
                return isNumber && Int128.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out Int128 whole) ? new(new HeapValue(ValueForm.Integer, (UInt128)whole))
                    : isText && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && UInt128.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out UInt128 hex) ? new(new HeapValue(ValueForm.Integer, hex))
                    : isNumber && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal fraction) ? new(Of(fraction))
                    : WantsOther("a whole number");
            case ValueForm.Single:
                return isNumber && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float single) ? new(new HeapValue(ValueForm.Single, BitConverter.SingleToUInt32Bits(single))) : WantsOther("a number");
            case ValueForm.Double:
                return isNumber && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double real) ? new(new HeapValue(ValueForm.Double, BitConverter.DoubleToUInt64Bits(real))) : WantsOther("a number");
            case ValueForm.Decimal:
                return isNumber && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal exact) ? new(Of(exact)) : WantsOther("a decimal number");
            case ValueForm.Character:
                return isText && text.Length == 1 ? new(new HeapValue(ValueForm.Character, text[0])) : WantsOther("one character, in quotes");
            case ValueForm.Guid:
                return order ? Wrong("is a GUID, which has no order: use eq or ne")
                    : isText && Guid.TryParse(text, out Guid guid) ? new(Of(guid))
                    : WantsOther("a GUID, as \"00000002-04d2-162e-0102-030405060708\"");
            case ValueForm.DateTime or ValueForm.DateTimeOffset:
                return isText && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, AsWritten, out DateTimeOffset time) ? new(new HeapValue(ValueForm.DateTimeOffset, (ulong)time.UtcTicks)) : WantsOther("a time, as \"2026-03-01T10:00:00Z\"");
            case ValueForm.Date:
                return isText && DateOnly.TryParse(text, CultureInfo.InvariantCulture, out DateOnly date) ? new(new HeapValue(ValueForm.Date, (ulong)date.DayNumber)) : WantsOther("a date, as \"2026-03-01\"");
            case ValueForm.TimeOfDay:
                return isText && TimeOnly.TryParse(text, CultureInfo.InvariantCulture, out TimeOnly clock) ? new(new HeapValue(ValueForm.TimeOfDay, (ulong)clock.Ticks)) : WantsOther("a time of day, as \"09:30:00\"");
            case ValueForm.Duration:
                return isText && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out TimeSpan duration) ? new(new HeapValue(ValueForm.Duration, (ulong)duration.Ticks)) : WantsOther("a duration, as \"00:30:00\" or \"1.12:00:00\"");
            case ValueForm.Object:
                return order ? Wrong("is an object, which has no order: use eq or ne")
                    : isText && ObjectReport.TryParseAddress(text, out ulong address) ? new(new HeapValue(ValueForm.Object, Address: address))
                    : Wrong($"is an object of type {value.Type?.DisplayName ?? HeapGraph.UnknownType}: compare one of its fields, or its address, as \"0x7f0012345678\"");
            default:
                return Wrong($"is a struct of type {value.Type?.DisplayName ?? HeapGraph.UnknownType}: compare one of its fields");
        }
    }

    private Operand Member(ClrType enumType, string text)
    {
        List<string> names = [];
        foreach ((string name, object? value) in enumType.IsEnum ? enumType.AsEnum().EnumerateValues() : [])
        {
            if (value is null)
            {
                continue;
            }

            if (name.Equals(text, _comparison))
            {
                return new(new HeapValue(ValueForm.Integer, value is ulong large ? large : (UInt128)(Int128)Convert.ToInt64(value, CultureInfo.InvariantCulture)));
            }

            names.Add(name);
        }

        return Wrong(names.Count == 0
            ? $"is an enum of type {enumType.DisplayName} whose names the dump does not have: compare with a number"
            : $"has no member {text}. {enumType.DisplayName} has {NameChoices.Of(text, names)}");
    }

    private Operand WantsOther(string what) => Wrong($"is {what}, and {Condition.Value} is not");

    private Operand Wrong(string why) => new($"{Condition.Field} {why}.");

    private static HeapValue Of(decimal value)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        return new HeapValue(ValueForm.Decimal, new UInt128((ulong)(uint)bits[3] << 32 | (uint)bits[2], (ulong)(uint)bits[1] << 32 | (uint)bits[0]));
    }

    private static HeapValue Of(Guid value)
    {
        Span<byte> bytes = stackalloc byte[16];
        value.TryWriteBytes(bytes);
        return new HeapValue(ValueForm.Guid, System.Buffers.Binary.BinaryPrimitives.ReadUInt128LittleEndian(bytes));
    }

    // The constant as a value of one form, or why it is none.
    private sealed record Operand(HeapValue Value)
    {
        public Operand(string problem)
            : this(HeapValue.Absent) => Problem = problem;

        public string? Problem { get; }
    }
}
