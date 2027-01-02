// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Tests;

/// <summary>Checks that each crash shape throws what its label says, however often it runs, and that the label is whole.</summary>
public sealed class CrashShapeTests
{
    private const BindingFlags AnyMember = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.FlattenHierarchy;

    private static readonly IReadOnlyList<CrashShape> Release = CrashCatalog.Release.CreateShapes();

    private static readonly IReadOnlyList<CrashShape> Debug = CrashCatalog.Debug.CreateShapes();

    public static TheoryData<string> Names => [.. Release.Select(static s => s.Name)];

    [Fact]
    public void Both_builds_have_the_same_shapes_each_with_a_name_of_its_own()
    {
        Assert.Equal(Release.Select(static s => s.Name), Debug.Select(static s => s.Name));
        Assert.Equal(Release.Count, Release.Select(static s => s.Name).Distinct().Count());
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void It_throws_the_same_each_time(string name)
    {
        // Twice: the warmed-up dumps run a shape many times.
        foreach (CrashShape shape in (CrashShape[])[Find(Debug, name), Find(Debug, name), Find(Release, name), Find(Release, name)])
        {
            Assert.Equal(shape.Exception, Assert.ThrowsAny<Exception>(shape.Run).GetType().FullName);
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Its_label_names_one_key_unless_no_place_held_the_value(string name)
    {
        CrashShape shape = Find(Release, name);

        Assert.Equal(shape.Sources.Count == 0 ? 0 : 1, shape.Sources.Count(static s => s.Key));
        Assert.Equal(shape.Sources.Count > 0 || shape.Expression is not null, shape.Value != MissingValue.None);

        // A call has what it passes after the name, and what reads an item is written without one.
        string? expression = shape.Expression is { } full && full.EndsWith(')') ? full[..full.LastIndexOf('(')] : shape.Expression;
        Assert.True(expression is null || shape.Sources.Where(static s => s.Key).All(s => s.Kind == SourceKind.Return && expression.EndsWith(']')
            || expression.EndsWith(s.Name[Math.Max(s.Name.LastIndexOf('.'), 0)..], StringComparison.Ordinal)), shape.Expression);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Its_label_names_what_the_programs_have(string name)
    {
        CrashShape shape = Find(Release, name);
        Assembly programs = CrashCatalog.Release.Build;

        foreach (ValueSource source in shape.Sources.SelectMany(static s => s.OrAs.Prepend(s)))
        {
            string member = source.Kind switch
            {
                SourceKind.Argument or SourceKind.Local => source.Method ?? "",
                SourceKind.Captured or SourceKind.Cast => "",
                SourceKind.Element => source.Name[..source.Name.LastIndexOf('[')].TrimEnd('(', ')'),
                _ => source.Name,
            };
            if (member.StartsWith("DumpMiner.", StringComparison.Ordinal))
            {
                // The name of a lambda's method starts with the one it is written in, which can be a constructor. That of a method
                // which implements one of an interface by name starts with the interface.
                int dot = member.EndsWith("..ctor", StringComparison.Ordinal) ? member.Length - "..ctor".Length
                    : member.LastIndexOf(".<", StringComparison.Ordinal) is > 0 and var made ? made
                    : member.IndexOf(".DumpMiner.", StringComparison.Ordinal) is > 0 and var implementing ? implementing
                    : member.LastIndexOf('.');
                Assembly having = member.StartsWith($"{typeof(CrashShape).Namespace}.", StringComparison.Ordinal) ? typeof(CrashShape).Assembly : programs;
                Type type = having.GetType(member[..dot].Replace("<T>", "`1", StringComparison.Ordinal).Replace(".<>c", "+<>c", StringComparison.Ordinal), throwOnError: true)!;

                // The field of a primary constructor's parameter has a name of the compiler's own around the parameter's.
                string itself = member[(dot + 1)..];
                Assert.Contains(type.GetMembers(AnyMember), m => m.Name == itself || m.Name == $"<{itself}>P");
            }
        }
    }

    private static CrashShape Find(IReadOnlyList<CrashShape> shapes, string name) => shapes.Single(s => s.Name == name);
}
