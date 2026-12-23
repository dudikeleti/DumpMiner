// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

extern alias ReleaseBuild;

using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Tests;

/// <summary>
/// Checks what the labels of the compared programs say of the objects, without DumpMiner: every field of every object is
/// compared, and those that set the objects without the value apart are the labelled ones, by far.
/// </summary>
public sealed class ComparedProgramTests
{
    /// <summary>How unlikely chance must be to explain a labelled trait, and how likely one that is not labelled: nothing lies near the line an analysis draws, at 0.005.</summary>
    private const double Labelled = 0.0025;

    private const double NotLabelled = 0.02;

    private static readonly IReadOnlyList<ComparedProgram> Programs = ReleaseBuild::DumpMiner.CrashPrograms.CrashProgramCatalog.CreateCompared();

    public static TheoryData<string> Names => [.. Programs.Select(static p => p.Name)];

    [Theory]
    [MemberData(nameof(Names))]
    public void The_labelled_traits_are_the_only_ones(string name)
    {
        ComparedProgram program = Programs.Single(p => p.Name == name);
        program.Arrange();
        ValueSource key = program.Label.Sources.Single(static s => s.Key);
        if (program.Objects.Count == 0 || key.Kind == SourceKind.Element)
        {
            Assert.Empty(program.Traits);
            return;
        }

        string keyField = key.Name[(key.Name.LastIndexOf('.') + 1)..];
        Dictionary<string, object?>[] objects = [.. program.Objects.Select(static o => Values(o!, string.Empty).ToDictionary())];
        Assert.Single(program.Objects.Select(static o => o!.GetType()).Distinct());
        bool[] missing = [.. objects.Select(o => o[keyField] is null or 0 or 0L)];
        Assert.Contains(true, missing);

        Dictionary<Trait, double> chances = [];
        foreach (string field in objects[0].Keys.Where(f => f != keyField))
        {
            object?[] values = [.. objects.Select(o => o[field])];
            foreach (Trait trait in Enum.GetValues<TraitKind>().Select(kind => new Trait(kind, field)))
            {
                if (Chance(Classes(trait.Kind, values), missing) is { } chance)
                {
                    chances.Add(trait, chance);
                    break;
                }
            }
        }

        Assert.All(program.Traits, t => Assert.InRange(chances[t], 0, Labelled));
        Assert.All(chances.Where(c => !program.Traits.Contains(c.Key)), static c => Assert.True(c.Value >= NotLabelled, $"{c.Key} sets the objects apart, and chance explains it with {c.Value}."));
    }

    /// <summary>The class each value is in for a trait; null for one that has no such thing.</summary>
    private static object?[] Classes(TraitKind kind, object?[] values) =>
    [
        .. values.Select(v => kind switch
        {
            TraitKind.Value => v,
            TraitKind.Null => v is null ? true : null,
            TraitKind.Type => v?.GetType(),
            TraitKind.Empty => v is ICollection { Count: 0 } ? true : null,
            TraitKind.Negative => v is IConvertible and not (string or char or bool or DateTime or Enum) && Convert.ToDouble(v, CultureInfo.InvariantCulture) < 0 ? true : (object?)null,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        }),
    ];

    /// <summary>
    /// How often objects picked at random would have as much in common; null when one in ten of the objects without the
    /// value has something else, or one in ten of the others the same.
    /// </summary>
    private static double? Chance(object?[] classes, bool[] missing)
    {
        int all = classes.Length;
        int picked = missing.Count(static m => m);
        Dictionary<object, (int Missing, int All)> counts = [];
        for (int i = 0; i < all; i++)
        {
            if (classes[i] is { } of)
            {
                (int m, int a) = counts.GetValueOrDefault(of);
                counts[of] = (m + (missing[i] ? 1 : 0), a + 1);
            }
        }

        if (counts.Count == 0 || all == picked)
        {
            return null;
        }

        (int shared, int have) = counts.Values.MaxBy(static c => c.Missing);
        if (shared * 10 < picked * 9 || (have - shared) * 10 > all - picked)
        {
            return null;
        }

        // Every value that is no more common than the shared one would have been as telling. Too few objects can never tell
        // for a single one.
        BigInteger ways = 0;
        foreach ((_, int size) in counts.Values.Where(c => c.All <= have))
        {
            for (int k = shared; k <= Math.Min(size, picked); k++)
            {
                ways += Choose(size, k) * Choose(all - size, picked - k);
            }
        }

        return picked == 1 && all < 200 ? 1 : Math.Exp(BigInteger.Log(ways) - BigInteger.Log(Choose(all, picked)));
    }

    private static BigInteger Choose(int n, int k)
    {
        BigInteger ways = k > n ? 0 : 1;
        for (int i = 0; i < k && k <= n; i++)
        {
            ways = ways * (n - i) / (i + 1);
        }

        return ways;
    }

    private static IEnumerable<KeyValuePair<string, object?>> Values(object holder, string prefix)
    {
        for (Type? type = holder.GetType(); type is not null; type = type.BaseType)
        {
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                object? value = field.GetValue(holder);
                string name = prefix + (field.Name.StartsWith('<') ? field.Name[1..field.Name.IndexOf('>', StringComparison.Ordinal)] : field.Name);
                if (value is not null && value.GetType() is { IsValueType: true, IsEnum: false, Namespace: { } space } && space.StartsWith("DumpMiner.", StringComparison.Ordinal))
                {
                    foreach (KeyValuePair<string, object?> inner in Values(value, name + "."))
                    {
                        yield return inner;
                    }
                }
                else
                {
                    yield return new(name, value);
                }
            }
        }
    }
}
