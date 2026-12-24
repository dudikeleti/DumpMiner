// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class TraitFinderTests
{
    [Fact]
    public void A_value_that_all_of_the_objects_share_and_few_of_the_others_do_is_a_trait()
    {
        string[] source = [.. Enumerable.Range(0, 400).Select(i => i < 6 ? "import" : i < 30 ? "phone" : "web")];

        FoundTrait trait = Assert.Single(Find(MissingFirst(400, 6), source));

        Assert.Equal((0, TraitKind.Value, 0), (trait.Field, trait.Kind, trait.Code));
        Assert.InRange(trait.Chance, 0, 1e-6);
    }

    [Theory]
    [InlineData(20, 18, 38, true)]
    [InlineData(20, 17, 0, false)]
    [InlineData(20, 20, 38, true)]
    [InlineData(20, 20, 39, false)]
    public void Nine_in_ten_of_the_objects_share_a_trait_and_at_most_one_in_ten_of_the_others_do(int missing, int shared, int others, bool found)
    {
        const int Count = 400;
        string[] values = [.. Enumerable.Range(0, Count).Select(i => (i < missing ? i < shared : i - missing < others) ? "same" : "else" + (i % 5))];

        Assert.Equal(found, Find(MissingFirst(Count, missing), values).Count > 0);
        Assert.Equal(found, TraitFinder.IsTelling(shared, missing, others, Count - missing));
    }

    [Fact]
    public void A_value_that_two_objects_share_by_luck_in_a_field_of_many_values_is_no_trait()
    {
        // Every pair of neighbours has a value of its own, so any two objects picked have about one chance in 400 to share one.
        string[] pairs = [.. Enumerable.Range(0, 400).Select(static i => "pair" + (i / 2))];
        string[] other = [.. Enumerable.Range(0, 400).Select(static i => "pair" + (i / 2 * 7 % 200))];

        Assert.Single(Find(MissingFirst(400, 2), pairs));
        Assert.Empty(Find(MissingFirst(400, 2), pairs, other, other));
    }

    [Fact]
    public void One_object_alone_stands_out_only_by_what_hardly_any_object_has()
    {
        string[] state = [.. Enumerable.Range(0, 1000).Select(static i => i == 0 ? "cancelled" : "open")];
        string[] number = [.. Enumerable.Range(0, 1000).Select(static i => i.ToString(CultureInfo.InvariantCulture))];
        string[] clerk = [.. Enumerable.Range(0, 1000).Select(static i => i < 8 ? "night" : "day")];

        Assert.Equal([(0, TraitKind.Value)], Find(MissingFirst(1000, 1), state, number, clerk).Select(static t => (t.Field, t.Kind)));

        // Every object has a number of its own, and six of a thousand objects are too many to be odd, whichever field each is odd in.
        Assert.Empty(Find(MissingFirst(1000, 1), number, clerk));
        Assert.Single(Find(MissingFirst(1000, 1), [state, .. OddOnes(4)]));
        Assert.Empty(Find(MissingFirst(1000, 1), [state, .. OddOnes(5)]));

        static IEnumerable<string[]> OddOnes(int fields) => Enumerable.Range(1, fields).Select(static f => Enumerable.Range(0, 1000).Select(i => i == f ? "odd" : "even").ToArray());
    }

    [Fact]
    public void Each_field_gives_one_trait_and_the_most_telling_come_first()
    {
        bool[] missing = MissingFirst(1000, 10);
        var finder = new TraitFinder(missing);
        int[] marks = [.. missing.Select(static m => m ? 0 : -1)];
        int[] looser = [.. Enumerable.Range(0, 1000).Select(static i => i < 60 ? 0 : -1)];
        finder.Add(new TraitColumn(0, TraitKind.Type, looser, 1));
        finder.Add(new TraitColumn(1, TraitKind.Type, marks, 1));
        finder.Add(new TraitColumn(1, TraitKind.Value, marks, 1));
        finder.Add(new TraitColumn(2, TraitKind.Null, looser, 1));
        finder.Add(new TraitColumn(3, TraitKind.Empty, marks, 1));
        finder.Add(new TraitColumn(4, TraitKind.Negative, looser, 1));

        Assert.Equal([(1, TraitKind.Value), (3, TraitKind.Empty), (0, TraitKind.Type)], finder.Find().Select(static t => (t.Field, t.Kind)));
    }

    [Theory]
    [InlineData(100, 0, false)]
    [InlineData(100, 100, false)]
    [InlineData(199, 1, false)]
    [InlineData(200, 1, true)]
    [InlineData(20, 2, false)]
    [InlineData(21, 2, true)]
    [InlineData(21, 19, true)]
    [InlineData(11, 3, false)]
    [InlineData(12, 3, true)]
    [InlineData(9, 4, false)]
    [InlineData(10, 4, true)]
    [InlineData(1_000_000, 999_999, true)]
    [InlineData(2_000_000_000, 1_000_000_000, true)]
    public void Too_few_objects_cannot_be_told_from_chance(long objects, long missing, bool can) => Assert.Equal(can, TraitFinder.CanTell(objects, missing));

    /// <summary>The promise that everything else rests on: of objects picked at random, less than one comparison of 200 finds a trait.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(10)]
    [InlineData(30)]
    [InlineData(200)]
    public void Objects_picked_at_random_hardly_ever_share_a_trait(int missing)
    {
        const int Count = 600;
        const int Rounds = 4000;
        var random = new Random(missing);
        TraitColumn[] columns = [.. Fields(random).Select(static (values, f) => Column(f, values))];
        int[] order = [.. Enumerable.Range(0, Count)];
        int found = 0;
        for (int round = 0; round < Rounds; round++)
        {
            random.Shuffle(order);
            var picked = new bool[Count];
            foreach (int index in order.AsSpan(0, missing))
            {
                picked[index] = true;
            }

            found += Find(picked, columns).Count > 0 ? 1 : 0;
        }

        // Three standard deviations over what the promise allows.
        double allowed = Rounds * TraitFinder.MaxChance;
        Assert.InRange(found, 0, allowed + (3 * Math.Sqrt(allowed)));

        // Fields of every kind that luck may find something in: few values, many, one of its own for each object, and rare ones.
        static IEnumerable<string[]> Fields(Random random)
        {
            foreach (int values in (int[])[2, 3, 10, 50, 200, 600])
            {
                yield return Values(_ => random.Next(values));
                yield return Values(_ => (int)(values * Math.Pow(random.NextDouble(), 4)));
            }

            yield return Values(static i => i);
            foreach (int rare in (int[])[1, 2, 3, 5, 12, 40])
            {
                yield return Values(i => i % (Count / rare) == 0 ? 1 : 0);
                yield return Values(i => i % (Count / rare) == 1 ? i : 0);
            }
        }

        static string[] Values(Func<int, int> of) => [.. Enumerable.Range(0, Count).Select(i => of(i).ToString(CultureInfo.InvariantCulture))];
    }

    private static bool[] MissingFirst(int count, int missing) => [.. Enumerable.Range(0, count).Select(i => i < missing)];

    private static IReadOnlyList<FoundTrait> Find(bool[] missing, params string[][] fields) => Find(missing, [.. fields.Select(static (values, f) => Column(f, values))]);

    private static IReadOnlyList<FoundTrait> Find(bool[] missing, TraitColumn[] columns)
    {
        var finder = new TraitFinder(missing);
        foreach (TraitColumn column in columns)
        {
            finder.Add(column);
        }

        return finder.Find();
    }

    private static TraitColumn Column(int field, string[] values)
    {
        List<string> distinct = [.. values.Distinct()];
        return new TraitColumn(field, TraitKind.Value, [.. values.Select(v => distinct.IndexOf(v))], distinct.Count);
    }
}
