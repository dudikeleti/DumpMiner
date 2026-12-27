// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The scenarios that show one problem in several forms, and their traps: all rules together say each problem once, with the
/// numbers of the labels, and of a trap nothing but what holds its memory.
/// </summary>
public sealed class RuleFormTests
{
    private static readonly string[] Scenarios =
    [
        "aspnetcore-abandoned-requests", "aspnetcore-followed-requests", "async-slow-pipeline", "async-stuck-pipeline", "dedicated-workers", "few-subscribers-in-use", "few-subscribers-leak",
        "finalizer-socket-answer", "growing-structures", "http-clients-used-again", "http-clients-used-once", "limited-structures", "needless-retention", "outlived-timers",
        "own-threads-on-async", "retention-in-use", "stopped-timers", "undisposed-schedulers", "writer-lock-contention",
    ];

    public static TheoryData<string> Cases => CorpusCase.Ids(static c => Scenarios.Contains(c.Scenario));

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_form_is_found_once_and_no_trap(string id)
    {
        var corpusCase = CorpusCase.Load(id);

        AnalysisReport report = AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, new AnalysisOptions { Dump = corpusCase.OpenOptions }, TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisStatus.Complete, report.Status);
        string[] expected = [.. Expected(corpusCase.Scenario, corpusCase.Facts).Order(StringComparer.Ordinal)];
        string[] said = [.. report.Findings.Select(static f => f.Message.Text).Order(StringComparer.Ordinal)];
        Assert.True(
            expected.Length == said.Length && expected.Zip(said).All(static pair => pair.Second.StartsWith(pair.First, StringComparison.Ordinal)),
            $"Expected:{Environment.NewLine}{string.Join(Environment.NewLine, expected)}{Environment.NewLine}Reported:{Environment.NewLine}{string.Join(Environment.NewLine, said)}");
    }

    // The start of each finding's sentence, up to the first number that differs from system to system.
    private static string[] Expected(string scenario, JsonObject facts)
    {
        const string Corpus = "DumpMiner.Corpus.Scenarios.";
        int Number(string fact) => facts[fact]!.GetValue<int>();
        string Text(string fact) => facts[fact]!.GetValue<string>();
        string Count(string fact) => Number(fact).ToString("N0", CultureInfo.InvariantCulture);
        string Waiting(JsonNode contention) => string.Create(
            CultureInfo.InvariantCulture,
            $"{contention["waiters"]!.AsArray().Count} threads wait for the lock on System.Threading.ReaderWriterLockSlim, held by thread {contention["owner"]!["managedThreadId"]!.GetValue<int>()}.");
        return scenario switch
        {
            "aspnetcore-abandoned-requests" => [$"{Count("clientsLeft")} web requests whose clients have gone are still served by {Text("method")}, which awaits a delay in a loop and doesn't end when the request is aborted."],
            "async-stuck-pipeline" =>
            [
                $"{Count("deliveriesWaiting")} calls of {Text("putMethod")} may wait forever: they wait for {Corpus}Belts.Belt._parcels, a Dataflow block that keeps {Count("parcelsOnBelt")} items, since every block it is linked to declined the first of them.",
                $"{Count("weighingsWaiting")} calls of {Text("weighMethod")} may wait forever: each reads the answer from a stream, while ",
            ],
            "few-subscribers-leak" =>
            [
                $"{Count("displays")} {Corpus}Kiosks.Display objects are kept alive only by the event {Corpus}Kiosks.Hall.MinutePassed,",
                $"{Count("editors")} {Corpus}Kiosks.PosterEditor objects are kept alive only by the event {Corpus}Kiosks.HouseStyle.Changed,",
                $"{Count("jobs")} {Corpus}Kiosks.PrintJob objects are kept alive only by GC handles, which nothing freed so far",
            ],
            "finalizer-socket-answer" =>
            [
                $"The finalizer thread is blocked in {Text("finalizer")}, waiting for the other side of a network connection to answer, so no other finalizer can run.",
                "2,0", // The backlog that this causes, with a few objects of .NET's own.
            ],
            "growing-structures" =>
            [
                $"{(Number("revisions") + 1).ToString("N0", CultureInfo.InvariantCulture)} {Corpus}Contracts.Revision objects form one chain, in which each references the next through {Corpus}Contracts.Revision.Before,",
                $"The text in {Corpus}Contracts.Minutes._text was only ever appended to: it is {Count("characters")} characters long",
                $"{Count("questions")} of the {Count("questions")} entries of {Corpus}Contracts.RegistryDesk._asked wait for an answer that nothing waits for any more:",
            ],
            "http-clients-used-once" => [$"{Number("clients") - 1} HttpClient handlers in use each opened a connection of their own to {Text("origin")}, used it for a moment and left it idle since:"],
            "limited-structures" => [$"{Corpus}Contracts.Office.Hall keeps ", $"{Corpus}Contracts.Office.Sales keeps "],
            "needless-retention" =>
            [
                $"{Corpus}Surveys.CleanUp.RunAsync still carries the execution context of the code that started it, in which {Corpus}Surveys.Upload, a value of an AsyncLocal, keeps ",
                $"{Corpus}Surveys.Field.Points has room for {Count("roomForPoints")} items and holds {Count("points")}:",
                $"{Corpus}Surveys.Sheet.Title keeps one System.Xml.Linq.XElement, and through its parent the whole document around it:",
                $"{Corpus}Surveys.Store.LastError keeps an exception, {Corpus}Surveys.StoreFailedException, which alone keeps ",
            ],
            "outlived-timers" => [$"{Count("paid")} objects that nothing in use references stay alive until their timers go off, because nothing stopped those, while {Count("open")} others of their type are kept in {Text("table")}."],
            "own-threads-on-async" =>
            [
                .. facts["blocking"]!.AsArray().Select(static b => $"{b!["method"]!.GetValue<string>()} blocks until {b["asyncForm"]!.GetValue<string>()} completes instead of awaiting it, on {b["ownThreads"]!.AsArray().Count} threads that the program started."),
                $"{facts["poolBlocking"]!["method"]!.GetValue<string>()} blocks on a task instead of awaiting it, on {facts["poolBlocking"]!["threads"]!.GetValue<int>()} of ",
            ],
            "retention-in-use" => [$"{Corpus}Surveys.Field.Points keeps ", $"{Corpus}Surveys.Sheet.Current keeps ", $"{Corpus}Surveys.Store.Main keeps "],
            "undisposed-schedulers" => [$"{Count("schedulers")} threads outside the thread pool run {Text("threadMethod")}, each for a {Text("schedulerType")} that nothing else references,"],
            "writer-lock-contention" => [Waiting(facts), Waiting(facts["upgradeable"]!)],
            _ => [],
        };
    }
}
