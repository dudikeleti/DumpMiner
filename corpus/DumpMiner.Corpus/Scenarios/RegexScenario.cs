// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DumpMiner.Corpus.Scenarios.Listings;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Requests stuck in a regular expression that backtracks catastrophically, interpreted or compiled; or, as a trap, a
/// thread that scans a large feed with a regular expression that takes one pass.
/// </summary>
internal sealed class RegexScenario : Scenario
{
    /// <summary>
    /// The thread pool's threads, all of which the stuck requests take. A dump can stop a thread in a stub of the runtime,
    /// whose stack ClrMD cannot walk on Linux, so there are more than the two a finding needs.
    /// </summary>
    private const int PoolThreads = 4;

    /// <summary>Requests that wait in the pool's queue behind the stuck ones.</summary>
    private const int QueuedRequests = 3;

    private const int FeedLines = 50_000;

    private readonly Variant _variant;

    private RegexScenario(Variant variant) => _variant = variant;

    private enum Variant
    {
        Interpreted,
        Compiled,
        Scan,
    }

    /// <summary>Requests stuck in an interpreted regular expression.</summary>
    public static RegexScenario Backtracking { get; } = new(Variant.Interpreted);

    /// <summary>The same with <see cref="RegexOptions.Compiled"/>.</summary>
    public static RegexScenario BacktrackingCompiled { get; } = new(Variant.Compiled);

    /// <summary>Trap: one thread scans a large feed with a linear regular expression.</summary>
    public static RegexScenario Scan { get; } = new(Variant.Scan);

    // Holds the timer of the scan until the dump.
    private static System.Threading.Timer? Ticker { get; set; }

    public override string Name => _variant switch
    {
        Variant.Interpreted => "regex-backtracking",
        Variant.Compiled => "regex-backtracking-compiled",
        _ => "regex-scan",
    };

    public override string Title => _variant switch
    {
        Variant.Interpreted => "Requests stuck in a regular expression that backtracks catastrophically",
        Variant.Compiled => "Requests stuck in a compiled regular expression that backtracks catastrophically",
        _ => "A thread scans a large feed with a regular expression that takes one pass (trap)",
    };

    public override string Description => _variant switch
    {
        Variant.Scan =>
            "FeedImport.CountSkus counts the SKUs of a supplier's 3 MB product feed with \\bSKU-(?:\\d+-)*\\d+\\b, again for each of " +
            "many feeds. The thread runs inside the regular expression, whose repeated group nests a quantifier, but each " +
            "repetition ends with a hyphen that no digit matches, so a match takes one pass over the text, and the work ends: " +
            "one thread busy with a long scan is not a high-cpu problem, and a finding is a false positive.",
        _ =>
            $"Four requests publish listings whose titles are long runs of letters that end with '!'. ListingValidator.HasValidTitle " +
            $"checks each title with {(_variant == Variant.Compiled ? "a compiled" : "an interpreted")} ^(\\w+\\s?)*$ and no " +
            "timeout: the nested quantifiers split the letters into words in exponentially many ways, and the engine tries " +
            "every split before it fails. The thread pool, limited to four threads, runs only those four requests, which spin " +
            "for hours, and three more requests wait in its queue.",
    };

    public override string Problem => _variant == Variant.Scan ? "none" : "high-cpu";

    public override IReadOnlyList<string> TrapFor => _variant == Variant.Scan ? ["high-cpu"] : [];

    // A pool of four threads: the runtime refuses fewer than one per processor.
    public override IReadOnlyDictionary<string, string> ProcessEnvironment => _variant == Variant.Scan
        ? NoVariables
        : new Dictionary<string, string> { ["DOTNET_PROCESSOR_COUNT"] = "4" };

    public override JsonObject Arrange(ScenarioContext context) => _variant == Variant.Scan ? ArrangeScan() : ArrangeBacktracking();

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        _variant == Variant.Scan ? [] : [new ExpectedFinding(Problem, [Subject.Method(facts["hotMethod"]!.GetValue<string>())])];

    private JsonObject ArrangeBacktracking()
    {
        ListingValidator.Configure(_variant == Variant.Compiled ? RegexOptions.Compiled : RegexOptions.None);
        if (!ThreadPool.SetMaxThreads(PoolThreads, PoolThreads))
        {
            throw new InvalidOperationException($"The thread pool refused a limit of {PoolThreads} threads.");
        }

        var ids = new int[PoolThreads];
        string[] titles =
        [
            "Premiumstainlesssteelkitchenknifesetwithblock!",
            "Handcraftedwalnutcuttingboardwithjuicegroove!",
            "Enameledcastironovenwithlidandsiliconegrips!",
            "Bamboodishrackwithcutlerycaddyanddripping!",
        ];
        for (int i = 0; i < PoolThreads; i++)
        {
            int request = i;
            Task.Run(() =>
            {
                ids[request] = Environment.CurrentManagedThreadId;
                ListingService.Publish(titles[request]);
            });
        }

        ScenarioContext.WaitUntil(() => ListingValidator.Validating == PoolThreads, "every stuck request checks its title");
        for (int i = 0; i < QueuedRequests; i++)
        {
            Task.Run(() => ListingService.Publish("Oak shelf"));
        }

        // Let the matches leave the runtime's first, unoptimized code.
        Thread.Sleep(500);
        if (ListingService.Published != 0 || ListingValidator.Validating != PoolThreads)
        {
            throw new InvalidOperationException("A request finished or a queued one ran: the pool is not limited to the stuck requests.");
        }

        return new JsonObject
        {
            ["hotMethod"] = "DumpMiner.Corpus.Scenarios.Listings.ListingValidator.HasValidTitle",
            ["hotThreads"] = new JsonArray([.. ids.Select(id => (JsonNode)id)]),
            ["pattern"] = ListingValidator.TitlePattern,
            ["compiled"] = _variant == Variant.Compiled,
            ["inputLengths"] = new JsonArray([.. titles.Select(t => (JsonNode)t.Length)]),
            ["poolThreads"] = PoolThreads,
            ["queuedRequests"] = QueuedRequests,
        };
    }

    private static JsonObject ArrangeScan()
    {
        string feed = FeedImport.BuildFeed(FeedLines);
        int id = 0;
        ScenarioContext.StartThread("Feed import", () =>
        {
            id = Environment.CurrentManagedThreadId;
            FeedImport.CountSkus(feed);
        });
        ScenarioContext.WaitUntil(() => FeedImport.Scanning == 1, "the import scans");

        // The pool measures the process's CPU use every half second while it has work, which the ticks are. The dump holds the
        // last measurement only, and on a machine with other work to do that can miss the scan, so another is waited for.
        int ticks = 0;
        Ticker = new System.Threading.Timer(_ => Interlocked.Increment(ref ticks), null, TimeSpan.Zero, TimeSpan.FromMilliseconds(100));
        Type pool = typeof(ThreadPool).Assembly.GetType("System.Threading.PortableThreadPool", throwOnError: true)!;
        object instance = pool.GetField("ThreadPoolInstance", BindingFlags.Static | BindingFlags.Public)!.GetValue(null)!;
        FieldInfo measured = pool.GetField("_cpuUtilization", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ScenarioContext.WaitUntil(
            () => Volatile.Read(ref ticks) is >= 20 and var passed && (passed >= 100 || (int)measured.GetValue(instance)! * Environment.ProcessorCount >= 85),
            "the pool has measured the CPU use");
        return new JsonObject
        {
            ["scanMethod"] = "DumpMiner.Corpus.Scenarios.Listings.FeedImport.CountSkus",
            ["scanThread"] = id,
            ["pattern"] = FeedImport.SkuPattern,
            ["inputLength"] = feed.Length,
            ["processors"] = Environment.ProcessorCount,
        };
    }
}
