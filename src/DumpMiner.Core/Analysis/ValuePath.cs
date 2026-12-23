// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;

namespace DumpMiner.Analysis;

/// <summary>A value a query computes from an object instead of reading a field, written as <c>name()</c>.</summary>
internal enum ComputedValue
{
    Value,
    Size,
    Type,
    Length,
    Count,
    Capacity,
    Filled,
    FillPercent,
    UnusedBytes,
    Subscribers,
    Disposed,
}

/// <summary>
/// The name of a value of an object, as queries write it: fields joined by dots, through structs held inline and objects
/// referenced, then perhaps a computed value of what they lead to: <c>Status</c>, <c>Customer.Address.City</c>,
/// <c>_items.count()</c>, <c>size()</c>.
/// </summary>
/// <param name="Fields">The fields, joined by dots; empty when the path is a computed value of the object itself.</param>
/// <param name="Function">The computed value at the end; null when the path ends at a field.</param>
internal sealed record ValuePath(string Fields, ComputedValue? Function)
{
    private const string Call = "()";

    /// <summary>The computed values, by how queries write them, with what each is; the kind is null when it depends on the object.</summary>
    public static IReadOnlyList<(string Name, ComputedValue Value, QueryValueKind? Kind, string Title, string Description)> Computed { get; } =
    [
        ("value()", ComputedValue.Value, null, "The value itself", "The object itself as a value: the text of a string, or the value in a box."),
        ("size()", ComputedValue.Size, QueryValueKind.Integer, "Own size", "The bytes the object takes by itself, with its header, not what it references."),
        ("type()", ComputedValue.Type, QueryValueKind.Type, "Type", "The full name of the object's type."),
        ("length()", ComputedValue.Length, QueryValueKind.Integer, "Length", "The characters of a string, or the elements of an array."),
        ("count()", ComputedValue.Count, QueryValueKind.Integer, "Items", "The items a collection holds, or the elements of an array of objects or structs that no collection uses inside. An array of numbers, characters or bytes has none."),
        ("capacity()", ComputedValue.Capacity, QueryValueKind.Integer, "Room for items", "The items a collection has room for without growing, or the length of an array that no collection uses inside."),
        ("filled()", ComputedValue.Filled, QueryValueKind.Integer, "Room in use", "How many of the places that capacity() counts are in use: in an array, the elements other than null or zero."),
        ("fillPercent()", ComputedValue.FillPercent, QueryValueKind.Number, "Percent in use", "filled() as a percentage of capacity()."),
        ("unusedBytes()", ComputedValue.UnusedBytes, QueryValueKind.Integer, "Unused bytes", "The bytes of the places that are not in use."),
        ("subscribers()", ComputedValue.Subscribers, QueryValueKind.Integer, "Subscribers", "The methods a delegate calls: the subscribers of the event that holds it."),
        ("disposed()", ComputedValue.Disposed, QueryValueKind.Boolean, "Disposed", "Whether a flag of the object says that it was disposed: a bool or int field named _disposed, disposed, _isDisposed, isDisposed, m_disposed, disposedValue, _disposedValue, IsDisposed or Disposed."),
    ];

    private static readonly FrozenDictionary<string, ComputedValue> s_computed = Computed.ToFrozenDictionary(static c => c.Name, static c => c.Value, StringComparer.Ordinal);

    /// <exception cref="ArgumentException">The text names no value.</exception>
    public static ValuePath Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("A value has no name: write a field, such as Status or Customer.Name, or a computed value, such as size().");
        }

        if (text[0] == '.' || text[^1] == '.' || text.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException($"{text} has a dot with no name beside it: write fields joined by dots, such as Customer.Name.");
        }

        if (text.IndexOf(Call, StringComparison.Ordinal) is >= 0 and var call && call < text.Length - Call.Length)
        {
            throw new ArgumentException($"{text} goes on after {text[..(call + Call.Length)]}, a computed value, which has no fields.");
        }

        if (!text.EndsWith(Call, StringComparison.Ordinal))
        {
            return new ValuePath(text, null);
        }

        int dot = text.LastIndexOf('.');
        string name = text[(dot + 1)..];
        return s_computed.TryGetValue(name, out ComputedValue function)
            ? new ValuePath(dot < 0 ? string.Empty : text[..dot], function)
            : throw new ArgumentException($"There is no computed value {name}. The computed values are {string.Join(", ", Computed.Select(static c => c.Name))}.");
    }

    public static string NameOf(ComputedValue function) => Computed.First(c => c.Value == function).Name;

    public override string ToString() => Function is not { } function ? Fields : Fields.Length == 0 ? NameOf(function) : $"{Fields}.{NameOf(function)}";
}
