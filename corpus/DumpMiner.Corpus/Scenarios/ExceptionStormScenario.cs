// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Ingest;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Many exceptions thrown, caught and dropped, which stay on the heap until the next garbage collection: storms at three
/// places, one of which wraps each exception in another that it throws, and one whose tasks wrap them without throwing,
/// and traps whose exceptions are many but kept, old, scattered or never thrown.
/// </summary>
internal sealed class ExceptionStormScenario : Scenario
{
    private const string FormatException = "System.FormatException";
    private const string IngestNamespace = "DumpMiner.Corpus.Scenarios.Ingest.";

    // The storm: bad lines whose exceptions the import drops, and the first few it keeps.
    private const int Dropped = 20_000;
    private const int KeptErrors = 5;
    private const int BackingOff = 4;
    private const int Retrying = 2;

    // Bad price lines, whose parser's exceptions the import wraps in one of its own, which it drops.
    private const int Wrapped = 1_500;

    // Quote refreshes that fail, whose exceptions are read from their tasks, which wrap them without throwing.
    private const int TimedOut = 1_200;

    // The log: errors that fill it before two collections promote them, and the errors after them, which evict the oldest.
    private const int LoggedBefore = ErrorLog.Capacity;
    private const int LoggedAfter = 1_500;

    // Scattered: each settings row fails five times, at four parsers, and the validator describes each row's problem
    // with an exception it never throws.
    private const int SettingsRows = 600;
    private const int Unthrown = 2_000;

    // Room for the garbage of each case without a garbage collection: a dropped FormatException of int.Parse, with its
    // message and stack trace, takes about 0.6 KiB. A larger region makes a larger dump.
    private const long StormNoGcBytes = 24L * 1024 * 1024;
    private const long TrapNoGcBytes = 8L * 1024 * 1024;

    private readonly Variant _variant;

    private ExceptionStormScenario(string name, string title, string description, Variant variant)
    {
        Name = name;
        Title = title;
        Description = description;
        _variant = variant;
    }

    private enum Variant
    {
        Storm,
        Logged,
        Scattered,
    }

    public static ExceptionStormScenario Storm { get; } = new(
        "exception-storm",
        "An import validates lines by throwing and catching an exception for each bad one",
        "StockImport.Run parses 20,005 bad lines with QuantityParser.Parse, which calls int.Parse, catches the " +
        "FormatException of each one, keeps the first 5 for its report and drops the other 20,000. The process runs " +
        "in a no-GC region, so the dropped exceptions stay on the heap. It then reads 1,500 bad price lines with " +
        "PriceList.Read, which wraps the FormatException of PriceParser.Parse in an InvalidDataException that it " +
        "throws, and drops those too. Then 1,200 calls of the async method QuoteFeed.RefreshAsync fault with a " +
        "TimeoutException, which QuoteFeed.RefreshAll reads from each task's Exception, an AggregateException that is " +
        "never thrown, and drops. Four workers caught the same FormatException thrown in QuantityParser.Parse and " +
        "back off inside their catch block, and two retriers wait inside theirs for a FormatException thrown in " +
        "PriceParser.Parse, so both groups of threads are still throwing.",
        Variant.Storm);

    public static ExceptionStormScenario Logged { get; } = new(
        "exception-log",
        "Trap: many exceptions of one place, kept in a log of recent errors",
        "OrderFeed.Ingest logs the FormatException of each order line that OrderFeed.ParseQuantity cannot parse in " +
        "ErrorLog.Recent, which keeps the last 3,000. It filled the log, two full garbage collections promoted those " +
        "exceptions, and then 1,500 more errors evicted the oldest 1,500 in a no-GC region. The 3,000 exceptions in " +
        "the log are live, and the 1,500 evicted ones are garbage of generation 2, thrown before the last collection: " +
        "no exception was thrown and dropped since then. An exception-storm finding is a false positive.",
        Variant.Logged);

    public static ExceptionStormScenario Scattered { get; } = new(
        "scattered-exceptions",
        "Trap: many exceptions dropped, but of many kinds and places",
        "SettingsImport.Run skips the malformed fields of 600 rows in a no-GC region: FormatException thrown in " +
        "FieldParsers.ParseInt, ParseDecimal, ParseDate and ParseId, and OverflowException thrown in ParseInt, 600 of " +
        "each, 3,000 in all, which it drops. RowValidator.Validate returns 2,000 InvalidDataException objects that " +
        "describe rows and are never thrown, and they are dropped too. No exception type is thrown 1,000 times at one " +
        "place, so an exception-storm finding is a false positive.",
        Variant.Scattered);

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override bool HasAsyncMethods => _variant == Variant.Storm;

    public override string Problem => _variant == Variant.Storm ? "exception-storm" : "none";

    public override IReadOnlyList<string> TrapFor => _variant == Variant.Storm ? [] : ["exception-storm"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts)
    {
        if (_variant != Variant.Storm)
        {
            return [];
        }

        string type = facts["exceptionType"]!.GetValue<string>();
        return
        [
            new("exception-storm", [Subject.Type(type), Subject.Method(facts["throwingMethod"]!.GetValue<string>())]),
            Labelled(facts["wrapped"]!),
            Labelled(facts["timedOut"]!),
            InFlight(type, facts["backingOff"]!),
            InFlight(type, facts["retrying"]!),
        ];
    }

    private static ExpectedFinding Labelled(JsonNode storm) => new(
        "exception-storm",
        [Subject.Type(storm["exceptionType"]!.GetValue<string>()), Subject.Method(storm["throwingMethod"]!.GetValue<string>())]);

    // One finding names every thread that throws the same exception at the same place.
    private static ExpectedFinding InFlight(string type, JsonNode threads) => new(
        "exception-in-flight",
        [
            .. threads["managedThreadIds"]!.AsArray().Select(id => Subject.Thread(id!.GetValue<int>())),
            Subject.Type(type),
            Subject.Method(threads["throwingMethod"]!.GetValue<string>()),
        ]);

    public override JsonObject Arrange(ScenarioContext context) => _variant switch
    {
        Variant.Storm => ArrangeStorm(),
        Variant.Logged => ArrangeLogged(),
        _ => ArrangeScattered(),
    };

    private static JsonObject ArrangeStorm()
    {
        var resume = new ManualResetEventSlim();
        using var backingOff = new CountdownEvent(BackingOff);
        int[] workers = new int[BackingOff];
        for (int i = 0; i < BackingOff; i++)
        {
            int worker = i;
            ScenarioContext.StartThread($"StockWorker{worker + 1}", () =>
            {
                workers[worker] = Environment.CurrentManagedThreadId;
                StockImport.ParseOrBackOff("n/a", backingOff, resume);
            });
        }

        ManualResetEventSlim[] waiting = [.. Enumerable.Range(0, Retrying).Select(_ => new ManualResetEventSlim())];
        int[] retriers = new int[Retrying];
        for (int i = 0; i < Retrying; i++)
        {
            int retrier = i;
            ScenarioContext.StartThread($"PriceRetrier{retrier + 1}", () =>
            {
                retriers[retrier] = Environment.CurrentManagedThreadId;
                Imports.RetryPolicy.ParseOrWaitForRetry("n/a", waiting[retrier], resume);
            });
        }

        backingOff.Wait();
        Array.ForEach(waiting, w => w.Wait());

        bool noGcRegion = StartNoGcRegion(StormNoGcBytes);

        // On a thread that ends, so that no stack keeps the address of a dropped exception.
        ScenarioContext.StartThread("StockImport", () =>
        {
            StockImport.Run(Enumerable.Range(0, Dropped + KeptErrors).Select(static i => string.Create(CultureInfo.InvariantCulture, $"{i} pcs")), KeptErrors);
            PriceList.Import(Enumerable.Repeat("n/a", Wrapped));
            QuoteFeed.RefreshAll(TimedOut);
        }).Join();

        return new JsonObject
        {
            ["exceptionType"] = FormatException,
            ["throwingMethod"] = IngestNamespace + "QuantityParser.Parse",
            ["catchingMethod"] = IngestNamespace + "StockImport.Run",
            ["dropped"] = Dropped,
            ["kept"] = StockImport.FirstErrors.Count,
            ["keptIn"] = IngestNamespace + "StockImport.FirstErrors",
            ["wrapped"] = new JsonObject
            {
                ["exceptionType"] = typeof(InvalidDataException).FullName,
                ["throwingMethod"] = IngestNamespace + "PriceList.Read",
                ["innerType"] = FormatException,
                ["innerThrowingMethod"] = "DumpMiner.Corpus.Scenarios.Imports.PriceParser.Parse",
                ["dropped"] = Wrapped,
            },
            ["timedOut"] = new JsonObject
            {
                ["exceptionType"] = typeof(TimeoutException).FullName,
                ["throwingMethod"] = IngestNamespace + "QuoteFeed.RefreshAsync",
                ["readAs"] = typeof(AggregateException).FullName,
                ["dropped"] = QuoteFeed.Failed,
            },
            ["backingOff"] = Threads(workers, IngestNamespace + "QuantityParser.Parse", IngestNamespace + "StockImport.ParseOrBackOff"),
            ["retrying"] = Threads(retriers, "DumpMiner.Corpus.Scenarios.Imports.PriceParser.Parse", "DumpMiner.Corpus.Scenarios.Imports.RetryPolicy.ParseOrWaitForRetry"),
            ["noGcRegion"] = noGcRegion && GCSettings.LatencyMode == GCLatencyMode.NoGCRegion,
        };
    }

    private static JsonObject Threads(int[] ids, string throwingMethod, string waitingMethod) => new()
    {
        ["managedThreadIds"] = new JsonArray([.. ids.Select(id => (JsonNode)id)]),
        ["throwingMethod"] = throwingMethod,
        ["waitingMethod"] = waitingMethod,
    };

    private static JsonObject ArrangeLogged()
    {
        ScenarioContext.StartThread("OrderFeed", () => OrderFeed.Ingest(BadOrders(0, LoggedBefore))).Join();

        // The two full collections before the region promote the logged exceptions to generation 2, as time does in a
        // service.
        bool noGcRegion = StartNoGcRegion(TrapNoGcBytes);
        ScenarioContext.StartThread("OrderFeed", () => OrderFeed.Ingest(BadOrders(LoggedBefore, LoggedAfter))).Join();

        return new JsonObject
        {
            ["exceptionType"] = FormatException,
            ["throwingMethod"] = IngestNamespace + "OrderFeed.ParseQuantity",
            ["loggedIn"] = IngestNamespace + "ErrorLog.Recent",
            ["logged"] = ErrorLog.Recent.Count,
            ["evicted"] = ErrorLog.Evicted,
            ["loggedSinceCollection"] = LoggedAfter,
            ["noGcRegion"] = noGcRegion && GCSettings.LatencyMode == GCLatencyMode.NoGCRegion,
        };
    }

    private static IEnumerable<string> BadOrders(int first, int count) =>
        Enumerable.Range(first, count).Select(static i => string.Create(CultureInfo.InvariantCulture, $"order {i}: ? units"));

    private static JsonObject ArrangeScattered()
    {
        bool noGcRegion = StartNoGcRegion(TrapNoGcBytes);
        ScenarioContext.StartThread("SettingsImport", () =>
        {
            SettingsImport.Run(SettingsRows);
            for (int row = 0; row < Unthrown; row++)
            {
                _ = RowValidator.Validate(row);
            }
        }).Join();

        return new JsonObject
        {
            ["thrownPerPlace"] = SettingsRows,
            ["thrown"] = new JsonArray(
                Thrown(FormatException, "FieldParsers.ParseInt"),
                Thrown("System.OverflowException", "FieldParsers.ParseInt"),
                Thrown(FormatException, "FieldParsers.ParseDecimal"),
                Thrown(FormatException, "FieldParsers.ParseDate"),
                Thrown(FormatException, "FieldParsers.ParseId")),
            ["unthrownType"] = typeof(InvalidDataException).FullName,
            ["unthrown"] = Unthrown,
            ["unthrownBy"] = IngestNamespace + "RowValidator.Validate",
            ["noGcRegion"] = noGcRegion && GCSettings.LatencyMode == GCLatencyMode.NoGCRegion,
        };
    }

    private static JsonObject Thrown(string type, string method) => new() { ["exceptionType"] = type, ["throwingMethod"] = IngestNamespace + method };

    /// <summary>Collects everything else first, then stops collections, so that the garbage made next stays on the heap.</summary>
    private static bool StartNoGcRegion(long bytes)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return GC.TryStartNoGCRegion(bytes);
    }
}
