// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;

namespace DumpMiner.CrashContract;

/// <summary>A field or property of objects, by its name, through the structs it is in: <c>Address.Country</c>.</summary>
/// <param name="path">The names.</param>
public sealed class ObjectMember(string path)
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private readonly string[] _names = path.Split('.');

    /// <summary>Its value in <paramref name="holder"/>.</summary>
    public object? Of(object holder)
    {
        object? value = holder;
        foreach (string name in _names)
        {
            value = Read(value!, name);
        }

        return value;
    }

    private static object? Read(object holder, string name)
    {
        for (Type? type = holder.GetType(); type is not null; type = type.BaseType)
        {
            if (type.GetField(name, Any) is { } field)
            {
                return field.GetValue(holder);
            }

            if (type.GetProperty(name, Any) is { } property)
            {
                return property.GetValue(holder);
            }
        }

        throw new ArgumentException($"{holder.GetType()} has no {name}.", nameof(name));
    }
}
