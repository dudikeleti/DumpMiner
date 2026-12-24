// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace DumpMiner.CrashPrograms.Tests;

/// <summary>
/// What every field and element of the objects a program can reach holds, and the static fields of its types, so that
/// two of them show exactly what was written in between.
/// </summary>
internal sealed class ObjectSlots
{
    private const string Backing = ">k__BackingField";

    private readonly Dictionary<(object Holder, string Path), Slot> _slots = new(HolderComparer.Instance);
    private readonly HashSet<object> _seen = new(ReferenceEqualityComparer.Instance);

    private ObjectSlots()
    {
    }

    public static ObjectSlots Of(object program)
    {
        ObjectSlots slots = new();
        foreach (Type type in program.GetType().Assembly.GetTypes().Where(t => t.Namespace == program.GetType().Namespace && !t.ContainsGenericParameters))
        {
            foreach (FieldInfo field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Where(static f => !f.IsLiteral && !f.Name.Contains("CachedAnonymous", StringComparison.Ordinal) && !f.Name.StartsWith("<>", StringComparison.Ordinal)))
            {
                slots.Add(type, field.Name, NameOf(field), field.GetValue(null), string.Empty);
            }
        }

        slots.Visit(program, string.Empty);
        return slots;
    }

    /// <summary>The names of the slots of both whose value differs, those of the library's collections by the field that holds the collection.</summary>
    public IReadOnlyList<string> ChangedIn(ObjectSlots later) =>
    [
        .. from slot in _slots
           where later._slots.TryGetValue(slot.Key, out Slot now) && !Same(slot.Value.Value, now.Value)
           let name = slot.Value.Name
           // A list and a dictionary count their changes, and a list that grows gets another array.
           where !name.EndsWith("._version", StringComparison.Ordinal) && !name.EndsWith("._items", StringComparison.Ordinal)
           select name,
    ];

    // A holder is an object of the heap; the path leads through structs inside it. The owner is the program's field that
    // led to a collection of the library, whose elements are named after it.
    private void Visit(object holder, string owner)
    {
        if (holder is string or Type or MemberInfo or Delegate or Thread || holder.GetType().IsPrimitive || !_seen.Add(holder))
        {
            return;
        }

        if (holder is Array array)
        {
            for (int i = 0; i < array.Length; i++)
            {
                object? element = array.GetValue(i);
                string index = element is not null && element.GetType() is { IsValueType: true, Name: "Entry" } entry && entry.GetField("key") is { } key
                    ? $"\"{key.GetValue(element)}\"" : i.ToString(CultureInfo.InvariantCulture);
                if (element is not null && element.GetType() is { IsValueType: true, IsPrimitive: false, IsEnum: false } structure)
                {
                    foreach (FieldInfo field in structure.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    {
                        Add(holder, $"[{i}].{field.Name}", field.Name == "value" ? $"{owner}[{index}]" : $"{owner}[{index}].{field.Name}", field.GetValue(element), owner);
                    }
                }
                else
                {
                    Add(holder, $"[{i}]", $"{owner}[{index}]", element, owner);
                }
            }

            return;
        }

        Fields(holder, holder, string.Empty, owner);
    }

    private void Fields(object holder, object structure, string path, string owner)
    {
        for (Type? type = structure.GetType(); type is not null && type != typeof(object); type = type.BaseType)
        {
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                object? value = field.GetValue(structure);
                string name = NameOf(field);
                if (value is not null && Nullable.GetUnderlyingType(field.FieldType) is null && field.FieldType is { IsValueType: true, IsPrimitive: false, IsEnum: false } && field.FieldType.Namespace?.StartsWith("System", StringComparison.Ordinal) != true)
                {
                    Fields(holder, value, $"{path}{field.Name}.", name);
                }
                else
                {
                    Add(holder, path + field.Name, name, value, owner);
                }
            }
        }
    }

    private void Add(object holder, string path, string name, object? value, string owner)
    {
        _slots.TryAdd((holder, path), new Slot(name, value));
        if (value is not null)
        {
            bool ofLibrary = name.StartsWith("System.", StringComparison.Ordinal);
            Visit(value, ofLibrary || name.EndsWith(']') ? owner : name);
        }
    }

    private static string NameOf(FieldInfo field)
    {
        string name = field.Name.EndsWith(Backing, StringComparison.Ordinal) ? field.Name[1..^Backing.Length] : field.Name;
        Type type = field.DeclaringType!;
        return CrashProgramTests.WithoutTypeArguments($"{(type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName}.{name}");
    }

    private static bool Same(object? left, object? right) =>
        left is null || right is null || !left.GetType().IsValueType ? ReferenceEquals(left, right) : left.Equals(right);

    private readonly record struct Slot(string Name, object? Value);

    private sealed class HolderComparer : IEqualityComparer<(object Holder, string Path)>
    {
        public static HolderComparer Instance { get; } = new();

        public bool Equals((object Holder, string Path) x, (object Holder, string Path) y) => ReferenceEquals(x.Holder, y.Holder) && x.Path == y.Path;

        public int GetHashCode((object Holder, string Path) slot) => HashCode.Combine(RuntimeHelpers.GetHashCode(slot.Holder), slot.Path);
    }
}
