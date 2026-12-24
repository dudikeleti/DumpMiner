// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// Finds what sets some objects of a type, the ones that miss a value, apart from the others: a thing that nearly all of
/// them have and hardly any of the others do. It gives a thing only when picking as many objects at random would hardly ever
/// find one as telling in any field, so that a field with many values, or a type with many fields, does not turn up one by
/// luck. Of an object alone it asks how many objects are as odd as it is in their oddest field.
/// </summary>
/// <param name="missing">For each object, whether it misses the value.</param>
internal sealed class TraitFinder(bool[] missing)
{
    /// <summary>How often chance alone may give a trait: once in two hundred comparisons.</summary>
    public const double MaxChance = 0.005;

    /// <summary>The fewest objects among which one can be odder than chance makes the oddest.</summary>
    public const int MinObjectsForOne = (int)(1 / MaxChance);

    /// <summary>The most traits given.</summary>
    public const int MaxTraits = 3;

    private readonly int _missing = missing.Count(true);
    private readonly List<Candidate> _candidates = [];
    private readonly LogFactorials _logFactorials = new(missing.Length);

    // Of one object alone: the rank of each object's oddest value in any field.
    private readonly int[] _oddest = missing.Count(true) == 1 ? [.. Enumerable.Repeat(missing.Length, missing.Length)] : [];
    private int _tried;

    /// <summary>Whether what sets so many of the objects apart can be told from chance at all.</summary>
    public static bool CanTell(long objects, long missing)
    {
        if (missing <= 1 || missing >= objects)
        {
            return missing == 1 && objects >= MinObjectsForOne;
        }

        // How many ways there are to pick as many of the objects.
        double ways = 1;
        for (long picked = 1; picked <= Math.Min(missing, objects - missing) && ways * MaxChance < 1; picked++)
        {
            ways = ways * (objects - picked + 1) / picked;
        }

        return ways * MaxChance >= 1;
    }

    /// <summary>Whether nearly all of the objects that miss the value share something, and hardly any of the others do: nine in ten, and one in ten.</summary>
    public static bool IsTelling(long shared, long missing, long sharedByOthers, long others) => shared * 10 >= missing * 9 && sharedByOthers * 10 <= others;

    /// <summary>Looks at one thing the objects may share.</summary>
    /// <returns>The value that may turn out to be a trait; null when none can.</returns>
    public int? Add(TraitColumn column)
    {
        var sizes = new int[column.Count];
        foreach (int code in column.Codes)
        {
            if (code >= 0)
            {
                sizes[code]++;
            }
        }

        return _missing == 1 ? AddForOne(column, sizes) : AddForSeveral(column, sizes);
    }

    /// <summary>The traits, the most telling first, and at most one of each field.</summary>
    public IReadOnlyList<FoundTrait> Find()
    {
        IEnumerable<FoundTrait> found = _missing == 1 ? FindForOne() : _candidates
            .Select(c => new FoundTrait(c.Field, c.Kind, c.Code, c.Chance * _tried))
            .Where(static t => t.Chance <= MaxChance);

        // The same objects can share a value and, with it, its type: the value says more.
        return [.. found.GroupBy(static t => t.Field).Select(static g => g.MinBy(static t => t.Kind)).OrderBy(static t => t.Chance).ThenBy(static t => t.Field).Take(MaxTraits)];
    }

    private int? AddForSeveral(TraitColumn column, int[] sizes)
    {
        int[] codes = column.Codes;
        int others = codes.Length - _missing;
        int fewest = (int)Math.Ceiling(_missing * 0.9);

        // Whether a value can be a trait at all is known from how many objects have it, before looking at which.
        if (!Array.Exists(sizes, size => size >= fewest && size <= _missing + (others / 10)))
        {
            return null;
        }

        _tried++;
        var shared = new int[sizes.Length];
        for (int i = 0; i < codes.Length; i++)
        {
            if (codes[i] >= 0 && missing[i])
            {
                shared[codes[i]]++;
            }
        }

        int code = Array.IndexOf(shared, shared.Max());
        if (!IsTelling(shared[code], _missing, sizes[code] - shared[code], others))
        {
            return null;
        }

        // Any value no more common than this one would have been as telling, and so would one that fewer of the objects lack.
        double chance = sizes.Where(size => size <= sizes[code]).CountBy(static size => size).Sum(s => s.Value * _logFactorials.Tail(codes.Length, s.Key, _missing, shared[code]));
        int ways = sizes.Length == 1 ? 1 : _missing - fewest + 1;
        _candidates.Add(new Candidate(column.Field, column.Kind, code, chance * ways, 0));
        return code;
    }

    private int? AddForOne(TraitColumn column, int[] sizes)
    {
        int[] codes = column.Codes;
        // How many objects have a value no more common than each.
        var ranks = new int[sizes.Length];
        int[] byRarity = [.. Enumerable.Range(0, sizes.Length).OrderBy(code => sizes[code])];
        for (int i = 0, objects = 0; i < byRarity.Length;)
        {
            int end = i;
            for (; end < byRarity.Length && sizes[byRarity[end]] == sizes[byRarity[i]]; end++)
            {
                objects += sizes[byRarity[end]];
            }

            for (; i < end; i++)
            {
                ranks[byRarity[i]] = objects;
            }
        }

        int? own = null;
        for (int i = 0; i < codes.Length; i++)
        {
            if (codes[i] < 0)
            {
                continue;
            }

            int rank = ranks[codes[i]];
            _oddest[i] = Math.Min(_oddest[i], rank);
            if (missing[i] && rank <= codes.Length * MaxChance)
            {
                own = codes[i];
                _candidates.Add(new Candidate(column.Field, column.Kind, codes[i], 0, rank));
            }
        }

        return own;
    }

    private IEnumerable<FoundTrait> FindForOne()
    {
        foreach (Candidate candidate in _candidates)
        {
            // The objects that are as odd as this in some field.
            int asOdd = _oddest.Count(rank => rank <= candidate.Rank);
            if (asOdd <= _oddest.Length * MaxChance)
            {
                yield return new FoundTrait(candidate.Field, candidate.Kind, candidate.Code, (double)asOdd / _oddest.Length);
            }
        }
    }

    private readonly record struct Candidate(int Field, TraitKind Kind, int Code, double Chance, int Rank);

    /// <summary>The logarithms of the factorials up to a number, for the chances of picks at random.</summary>
    private sealed class LogFactorials
    {
        private readonly double[] _values;

        public LogFactorials(int most)
        {
            _values = new double[most + 1];
            for (int i = 2; i <= most; i++)
            {
                _values[i] = _values[i - 1] + Math.Log(i);
            }
        }

        /// <summary>How often <paramref name="picked"/> of <paramref name="all"/> objects, picked at random, hold at least <paramref name="fewest"/> of the <paramref name="marked"/> ones.</summary>
        public double Tail(int all, int marked, int picked, int fewest)
        {
            double sum = 0;
            for (int held = Math.Max(fewest, picked - (all - marked)); held <= Math.Min(marked, picked); held++)
            {
                sum += Math.Exp(Choose(marked, held) + Choose(all - marked, picked - held) - Choose(all, picked));
            }

            return sum;
        }

        private double Choose(int from, int pick) => _values[from] - _values[pick] - _values[from - pick];
    }
}

/// <summary>What each object has of one thing that objects may share about a field.</summary>
/// <param name="Field">The field, by the caller's number.</param>
/// <param name="Kind">What about it.</param>
/// <param name="Codes">For each object which value it has, by numbers from 0 up; -1 when it has none.</param>
/// <param name="Count">How many values there are.</param>
internal readonly record struct TraitColumn(int Field, TraitKind Kind, int[] Codes, int Count);

/// <summary>Something that sets the objects apart.</summary>
/// <param name="Field">The field, by the caller's number.</param>
/// <param name="Kind">What about it.</param>
/// <param name="Code">Which value.</param>
/// <param name="Chance">At most how often objects picked at random would show one as telling.</param>
internal readonly record struct FoundTrait(int Field, TraitKind Kind, int Code, double Chance);
