// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Workrooms;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Async calls that wait to write to full channels whose readers are over; next to full channels that something still
/// reads, or can.
/// </summary>
internal sealed class AsyncFullChannelsScenario : Scenario
{
    private const string Types = "DumpMiner.Corpus.Scenarios.Workrooms.";
    private const int Meters = 12;
    private const int Tills = 6;

    private static readonly List<Task> InFlight = [];
    private static readonly CancellationTokenSource Closing = new();
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    public override string Name => "async-full-channels";

    public override string Title => "Async calls wait to write to full channels that nothing reads";

    public override string Description =>
        "The loop of MeterLog.SaveAsync failed on a line that is no number, so 12 calls of Meter.ReportAsync wait to write " +
        "to the log's full channel. SalesBook.FileAsync returned when the book was full, and 6 calls of " +
        "SaleQueue.EnqueueAsync wait for the queue that it read. FilePreview.FirstRowsAsync read ten rows and returned, and " +
        "FilePreview.ReadFileAsync waits to write the next. PictureLine.UploadAsync failed, so PictureLine.ResizeAsync waits " +
        "to write to its channel, and PictureLine.ScanAsync to the one that ResizeAsync reads. A token that a static field " +
        "holds reaches every call, but only the end of the program cancels it. The rest can end, so a finding that names " +
        "them is a false positive: the slow last step of ParcelLine reads both of its channels, one through the other; " +
        "OrderDesk ships an order for an hour and holds nothing of its static channel meanwhile; PrintJobs waits for a " +
        "printer that asks for a job; a thread of LabelPrinter prints for an hour, a timer of HourlyCount empties its channel " +
        "every hour, and 3 visits of a ReadingRoom hold its places for an hour while 5 wait.";

    public override bool HasAsyncMethods => true;

    public override string Problem => "async-hang";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        .. facts["channels"]!.AsArray().Select(channel => new ExpectedFinding(Problem,
        [
            Subject.Method(channel!["method"]!.GetValue<string>()),
            .. channel["field"] is { } field ? [Subject.Field(field.GetValue<string>())] : Array.Empty<Subject>(),
        ])),
    ];

    // The tasks of the two calls that failed are never awaited.
    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) => [new("unobserved-task-exception", [])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        CancellationToken stop = Closing.Token;
        var printer = new LabelPrinter(Hour);
        ScenarioContext.StartThread("Labels", printer.Work);

        // On a thread that ends, so no stack in the dump keeps what the calls hold.
        ScenarioContext.StartThread("Shop", () =>
        {
            var log = new MeterLog();
            MeterLog.Current = log;
            InFlight.AddRange(Enumerable.Range(1, Meters).Select(i => new Meter(log, i).ReportAsync(stop)));
            InFlight.Add(SalesBook.RunAsync(Tills, stop));
            if (FilePreview.FirstRowsAsync(10, InFlight, stop).GetAwaiter().GetResult() != 10)
            {
                throw new InvalidOperationException("The preview must read 10 rows.");
            }

            PictureLine.Current = new PictureLine();
            InFlight.AddRange(PictureLine.Current.Start(stop));
            InFlight.AddRange(new ParcelLine(Hour).Start(stop));

            InFlight.Add(OrderDesk.ShipAllAsync(Hour, stop));
            InFlight.AddRange(Enumerable.Range(1, 9).Select(i => OrderDesk.PlaceAsync(i, stop)));
            InFlight.AddRange(Enumerable.Range(1, 5).Select(i => PrintJobs.SubmitAsync(i, stop)));
            InFlight.AddRange(Enumerable.Range(1, 9).Select(i => printer.PrintAsync(i, stop)));
            var count = new HourlyCount(Hour);
            InFlight.AddRange(Enumerable.Range(1, 8).Select(i => count.AddAsync(i, stop)));
            var room = new ReadingRoom(places: 3);
            InFlight.AddRange(Enumerable.Range(1, 8).Select(_ => room.VisitAsync(Hour, stop)));
        }).Join();

        ScenarioContext.WaitUntil(static () => MeterLog.Current!.Failed && PictureLine.Current!.Failed, "the calls that read two of the channels have failed");
        ScenarioContext.WaitUntil(() => printer.IsPrinting, "the printer's thread took a label");
        ScenarioContext.WaitUntilPoolIsIdle("every call on the thread pool waits");
        InFlight.RemoveAll(static t => t.IsCompleted);
        if (InFlight.Count != Meters + 1 + 1 + 2 + 3 + 1 + 4 + 3 + 4 + 4 + 8)
        {
            throw new InvalidOperationException($"{InFlight.Count} calls wait.");
        }

        GC.Collect();
        return new JsonObject
        {
            // The most calls first, then by method.
            ["channels"] = new JsonArray(
                Channel(Meters, "Meter.ReportAsync", "MeterLog._lines", ended: "MeterLog.SaveAsync", failed: "System.FormatException"),
                Channel(Tills, "SaleQueue.EnqueueAsync", "SaleQueue._sales", ended: "SalesBook.FileAsync"),
                Channel(1, "FilePreview.ReadFileAsync"),
                Channel(1, "PictureLine.ResizeAsync", "PictureLine._resized", ended: "PictureLine.UploadAsync", failed: "System.IO.IOException"),
                Channel(1, "PictureLine.ScanAsync", "PictureLine._scanned", ended: "PictureLine.UploadAsync", failed: "System.IO.IOException")),
            ["canEnd"] = new JsonObject
            {
                [Types + "ParcelLine.WeighAsync"] = 1,
                [Types + "ParcelLine.LabelAsync"] = 1,
                [Types + "OrderDesk.PlaceAsync"] = 4,
                [Types + "PrintJobs.SubmitAsync"] = 3,
                [Types + "LabelPrinter.PrintAsync"] = 4,
                [Types + "HourlyCount.AddAsync"] = 4,
                [Types + "ReadingRoom.VisitAsync"] = 5,
            },
            ["lookedUpLater"] = new JsonObject { [Types + "OrderDesk.PlaceAsync"] = 4, [Types + "PrintJobs.SubmitAsync"] = 3 },
            ["inFlight"] = new JsonObject { [$"{GetType().FullName}.{nameof(InFlight)}"] = InFlight.Count },
        };
    }

    private static JsonObject Channel(int calls, string method, string? field = null, string? ended = null, string? failed = null) => new()
    {
        ["method"] = Types + method,
        ["calls"] = calls,
        ["field"] = field is null ? null : Types + field,
        ["ended"] = ended is null ? null : Types + ended,
        ["failed"] = failed,
    };
}
