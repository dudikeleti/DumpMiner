// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Dumps;
using DumpMiner.Evaluation;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>How the analysis compares the object whose value was missing with the others of its type, against what the living process counted.</summary>
public sealed class ValueComparisonTests
{
    /// <summary>
    /// The least share of a dump's crashes, by how their code was compiled, whose objects must be counted right, and of what
    /// those share that must be found. A wrong number, or a trait that is not labelled, is never allowed.
    /// </summary>
    private static readonly Dictionary<string, (double Right, double Traits)> Floors = new(StringComparer.Ordinal)
    {
        ["crash-comparisons-debug"] = (0.95, 0.90),
        ["crash-comparisons-release"] = (0.95, 0.90),
        ["crash-comparisons-optimized"] = (0.80, 0.80),
        ["crash-comparisons-hot"] = (0.80, 0.80),
    };

    // Programs whose objects are of many types and many sizes, and miss nothing that they should have.
    private static readonly string[] Healthy =
    [
        "aspnetcore-slow-dependency", "efcore-captive-context", "efcore-import-in-progress", "efcore-units-of-work", "memory-cache-size-limit", "requests-in-flight", "stored-orders", "held-objects",
    ];

    public static TheoryData<string> Compared => CorpusCase.CrashIds("crash-comparisons-");

    public static TheoryData<string> Crashes => CorpusCase.CrashIds();

    public static TheoryData<string> Variants => CorpusCase.CrashVariantIds();

    public static TheoryData<string> HealthyCases => Healthy.SelectMany(CorpusCase.IdsOf).ToList() is [_, ..] ids ? [.. ids] : [CorpusCase.NoCorpus];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(Compared))]
    public void The_objects_are_counted_right_and_what_they_share_is_found(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);

        ComparisonEvaluation comparisons = Score(corpusCase, corpusCase.DumpPath, out string missed);

        // Registers and arguments are read on x64 only, so elsewhere much of the code says too little to name a value.
        if (corpusCase.Architecture == "x64")
        {
            (double right, double traits) = Floors[corpusCase.Scenario];
            foreach (ComparisonAccuracy accuracy in (ComparisonAccuracy[])[comparisons.Development, comparisons.HeldOut])
            {
                Assert.True(accuracy.Right >= right * accuracy.Crashes, $"{accuracy.Right} of {accuracy.Crashes} compared right. {missed}");
                Assert.True(accuracy.TraitsFound >= traits * accuracy.Traits, $"{accuracy.TraitsFound} of {accuracy.Traits} traits found. {missed}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public void Nothing_wrong_is_said_of_the_objects_of_a_dump_without_the_heap(string id)
    {
        (CorpusCase corpusCase, DumpVariant variant) = CorpusCase.LoadVariant(id);

        Score(corpusCase, variant.Path, out _);
    }

    /// <summary>The evidence gives a heap query to go on with: it must list as many objects as the evidence says are without the value.</summary>
    [Theory]
    [MemberData(nameof(Crashes))]
    public void The_heap_query_of_a_comparison_finds_the_objects_it_counted(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        AnalysisReport report = AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, new AnalysisOptions { Dump = corpusCase.OpenOptions, RuleIds = new HashSet<string> { "DM0015" } }, Cancellation);
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        using var measurements = new HeapMeasurements(session);
        HashSet<int> heldOut = [.. corpusCase.Parsed.Facts!.Crashes!.Where(static c => c.HeldOut).Select(static c => c.Thread.ManagedThreadId)];
        List<string> wrong = [];
        foreach ((int thread, ValueComparisonEvidence compared) in CrashScorer.ByThread<ValueComparisonEvidence>(report))
        {
            if (compared.Query is not { } query)
            {
                continue;
            }

            HeapQueryResult found = measurements.Query(query, new HeapQueryOptions { Top = 1, MaxTextLength = 0 }, onePage: false, Cancellation).Result!;
            if ((found.Matched.Count, found.Examined) != (compared.CountMissing, compared.Count))
            {
                wrong.Add(heldOut.Contains(thread) ? "a program held out" : $"{compared.Title}, but the query finds {found.Matched.Count} of {found.Examined}");
            }
        }

        Assert.Empty(wrong);
    }

    /// <summary>
    /// Compiled code often keeps the object in a register only until it has read the field. The class that the code declares
    /// the object as must then lead to the same objects.
    /// </summary>
    [Theory]
    [MemberData(nameof(Compared))]
    public void Without_the_object_itself_the_same_objects_are_compared(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        var rule = new LostObjectRule([.. corpusCase.Parsed.Facts!.Crashes!.Where(static c => c.HeldOut).Select(static c => c.Thread.ManagedThreadId)]);

        _ = new AnalysisRunner([rule]).Analyze(corpusCase.DumpPath, new AnalysisOptions { Dump = corpusCase.OpenOptions }, Cancellation);

        Assert.Empty(rule.Wrong);

        // Elsewhere hardly any value is named, and then there is no object to lose.
        if (corpusCase.Architecture == "x64")
        {
            Assert.True(rule.Compared >= 10, $"Only {rule.Compared} crashes show the object.");
        }
    }

    /// <summary>
    /// What sets some objects apart is told from chance by the numbers of the dump at hand, which this measures on the
    /// objects of whole applications: of ones picked at random, hardly any may share something that the others do not.
    /// </summary>
    [Theory]
    [MemberData(nameof(HealthyCases))]
    public void Objects_picked_at_random_from_an_application_share_nothing_unusual(string id)
    {
        const int MostObjects = 1000;
        const int Picks = 60;
        CorpusCase corpusCase = CorpusCase.Load(id);
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        using var comparer = new FieldComparer(session, Cancellation);
        var random = new Random(1);
        SortedDictionary<int, (int Tried, int Found)> bySize = [];
        foreach ((ClrType type, List<ulong> addresses) in ByType(session))
        {
            int count = Math.Min(addresses.Count, MostObjects);
            int[] sizes = [.. ((int[])[1, 2, 3, 10, 50, 500]).Where(size => TraitFinder.CanTell(count, size))];
            if (sizes.Length == 0)
            {
                continue;
            }

            random.Shuffle(CollectionsMarshal.AsSpan(addresses));
            (ulong, ClrType)[] objects = [.. addresses.Take(count).Select(a => (a, type))];
            using var field = new ComparedField(type, derived: false, declaredAs: null, "(none)", token: 0, MissingValue.Null);
            TraitColumn[] columns = [.. comparer.Columns(field, comparer.OthersOf(field), objects).Select(static c => c with { Codes = [.. c.Codes] })];
            var found = new int[sizes.Length];
            Parallel.For(0, sizes.Length, s => found[s] = PicksWithTraits(columns, count, sizes[s], Picks));
            foreach ((int index, int size) in sizes.Index())
            {
                (int tried, int before) = bySize.GetValueOrDefault(size);
                bySize[size] = (tried + Picks, before + found[index]);
            }
        }

        string measured = string.Join("; ", bySize.Select(static s => string.Create(CultureInfo.InvariantCulture, $"{s.Key} objects: {s.Value.Found} of {s.Value.Tried}")));
        TestContext.Current.TestOutputHelper?.WriteLine(measured);
        Assert.NotEmpty(bySize);
        Assert.All(bySize.Values, s => Assert.True(s.Found <= (s.Tried * TraitFinder.MaxChance) + (3 * Math.Sqrt(s.Tried * TraitFinder.MaxChance)), measured));
    }

    /// <summary>In how many of the picks of <paramref name="size"/> objects at random something sets the picked ones apart.</summary>
    private static int PicksWithTraits(TraitColumn[] columns, int objects, int size, int picks)
    {
        var random = new Random(size);
        int[] order = [.. Enumerable.Range(0, objects)];
        int found = 0;
        for (int pick = 0; pick < picks; pick++)
        {
            random.Shuffle(order);
            var missing = new bool[objects];
            foreach (int index in order.AsSpan(0, size))
            {
                missing[index] = true;
            }

            var finder = new TraitFinder(missing);
            foreach (TraitColumn column in columns)
            {
                finder.Add(column);
            }

            found += finder.Find().Count > 0 ? 1 : 0;
        }

        return found;
    }

    private static List<(ClrType Type, List<ulong> Addresses)> ByType(DumpSession session)
    {
        Dictionary<ulong, (ClrType Type, List<ulong> Addresses)> types = [];
        ClrHeap heap = session.Runtime!.Heap;
        foreach (ulong address in new HeapGraph(session.Runtime, Cancellation, session: session).Marks.Reached())
        {
            if (heap.GetObjectType(address) is { IsArray: false, IsString: false } type)
            {
                if (!types.TryGetValue(type.MethodTable, out var known))
                {
                    types.Add(type.MethodTable, known = (type, []));
                }

                known.Addresses.Add(address);
            }
        }

        return [.. types.Values];
    }

    private static ComparisonEvaluation Score(CorpusCase corpusCase, string dump, out string missed)
    {
        EvaluationReport evaluation = Evaluator.Evaluate(
            [new Evaluation.CorpusCase(corpusCase.Directory, corpusCase.Parsed)],
            (_, cancellationToken) => AnalysisRunner.CreateDefault().Analyze(dump, new AnalysisOptions { Dump = corpusCase.OpenOptions }, cancellationToken),
            ToolInfo.Current,
            Cancellation);

        CaseResult result = Assert.Single(evaluation.Cases);
        Assert.Null(result.Error);
        List<CrashResult> compared = [.. result.Crashes.Where(static c => c.Comparison is not null)];
        Assert.Empty(compared.Where(static c => c.Comparison!.Verdict == ComparisonVerdict.Wrong).Select(static c => Shown(c, string.Join(" ", c.Comparison!.Mistakes))));
        missed = string.Join("; ", compared.Where(static c => !c.Comparison!.Trap && c.Comparison.Verdict != ComparisonVerdict.Right).Select(static c => Shown(c, c.Comparison!.Verdict.ToString())));
        return evaluation.Comparisons ?? new ComparisonEvaluation { Development = Nothing, HeldOut = Nothing, Slices = [] };
    }

    private static ComparisonAccuracy Nothing { get; } = new() { Crashes = 0, Traps = 0, Right = 0, Incomplete = 0, Wrong = 0, Silent = 0, Traits = 0, TraitsFound = 0 };

    // A program that is held out measures the analysis only as long as nobody has read what the analysis says of it.
    private static string Shown(CrashResult crash, string found) => crash.HeldOut ? "a program held out" : $"{crash.Program}: {found}";

    /// <summary>Compares the objects for each crash whose object the dump shows, once with it and once as if the dump did not show it.</summary>
    /// <param name="heldOut">The threads of the programs of which only a number may be told.</param>
    private sealed class LostObjectRule(HashSet<int> heldOut) : IRule
    {
        public RuleDescriptor Descriptor { get; } = new()
        {
            Id = "DM0001",
            Title = "Lost object (test stub)",
            Problem = "lost-object",
            Cost = RuleCost.Heap,
            HeapAccess = HeapAccess.Objects,
            Description = "Compares the objects without the one that the code used.",
            MessageFormat = CompositeFormat.Parse("Other objects are compared."),
        };

        public int Compared { get; private set; }

        public List<string> Wrong { get; } = [];

        public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
        {
            using var comparer = new FieldComparer(context.Session!, cancellationToken);
            foreach (ClrThread thread in context.Runtime.Threads)
            {
                if (context.ExceptionOf(thread)?.Exception.FaultingValue is not { } value || context.PlaceOf(value) is not MissingField { Holder: { } holder } place)
                {
                    continue;
                }

                using ComparedField shown = comparer.FieldOf(place, value.Missing)!;
                using ComparedField lost = comparer.FieldOf(place with { Holder = null }, value.Missing)!;
                shown.Used.Add(holder);
                comparer.Count(context.Heap, [shown, lost]);
                Compared++;

                // The object can be of a class derived from the declared one, whose other objects count then too. It can also be dead.
                bool same = lost.Derived ? lost.Count >= shown.Count - 1 : lost.Name == shown.Name && shown.Count - lost.Count is 0 or 1 && shown.CountMissing - lost.CountMissing is 0 or 1;
                if (!same)
                {
                    Wrong.Add(heldOut.Contains(thread.ManagedThreadId) ? "a program held out"
                        : $"{value.Expression}: {lost.CountMissing} of {lost.Count} {lost.Name} instead of {shown.CountMissing} of {shown.Count} {shown.Name}");
                }
            }

            return new RuledOut("Nothing to report.");
        }
    }
}
