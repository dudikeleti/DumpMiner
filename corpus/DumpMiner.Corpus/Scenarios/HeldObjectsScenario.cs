// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Newsroom;
using static DumpMiner.Corpus.HeapQuestions;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Control case for the heap queries whose answer is who holds an object: disposed objects that are still alive, text
/// inside strings, and events with many subscribers.
/// </summary>
internal sealed class HeldObjectsScenario : Scenario
{
    // The runtime and its libraries keep strings, delegates and disposed objects of their own.
    private const string Program = "DumpMiner.Corpus.Scenarios.Newsroom.";
    private const string Desk = Program + "Desk.";
    private const string Wire = Program + "Wire.";

    // A query reads a long string in parts of this many characters.
    private const int Part = 32 * 1024;

    // Built at run time, so that no literal of the program matches.
    private static readonly string s_needle = string.Concat("Flood", "gate-", 7);

    public override string Name => "held-objects";

    public override string Title => "Disposed objects, texts and subscribers with known holders (control)";

    public override string Description =>
        "Desk.Current keeps connections, resources and uploads, some of them disposed, whose types name and store the flag " +
        "in three ways, and DisposalLog, whose _disposed field is no flag. Wire's events have 40, 25 and 3 subscribers, " +
        "one of them after 24 left, and a callback field has 12 targets. A needle is in texts held by fields, a list, an " +
        "array and a dictionary, once across the parts a reader takes a long text in; a string with another case, a string " +
        "builder and a character array are near misses. The facts list queries with the answers the program worked out " +
        "itself. Nothing is wrong.";

    public override string Problem => "none";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        Desk desk = Newsroom.Desk.Current = Fill(new Desk());
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var questions = new HeapQuestions();
        AskDisposed(questions, desk);
        AskTexts(questions, desk);
        AskSubscribers(questions, desk);
        var fields = new FieldLabels();
        fields.Add(typeof(Resource), desk.Resources.Values);
        fields.Add(typeof(DisposalLog), desk.Logs);
        fields.Add(typeof(Desk), [desk]);
        return new JsonObject { ["queries"] = questions.ToJson(), ["fields"] = fields.ToJson() };
    }

    private static void AskDisposed(HeapQuestions questions, Desk desk)
    {
        FeedConnection[] connections = [.. desk.Connections.Where(static c => c.Disposed)];
        Resource[] resources = [.. desk.Resources.Values.Where(static r => r.Disposed)];
        Upload[] uploads = [.. desk.Uploads.Where(static u => u.Disposed)];
        questions.List("disposed",
            Query(["type()", "Id"], Where("disposed()", "eq", true)),
            connections.Select(static c => (Type: c.GetType(), c.Id)).Concat(resources.Select(static r => (Type: r.GetType(), r.Id))).Concat(uploads.Select(static u => (Type: u.GetType(), u.Id))),
            static o => [o.Type, o.Id],
            holders: new Dictionary<string, int> { [Desk + "Connections"] = connections.Length, [Desk + "Resources"] = resources.Length, [Desk + "Uploads"] = uploads.Length },
            among: Program);

        questions.List("ready-disposed-objects", Ready("disposed-objects"),
            connections.Cast<object>().Concat(resources).Concat(uploads), static _ => [true],
            holders: new Dictionary<string, int> { [Desk + "Connections"] = connections.Length, [Desk + "Resources"] = resources.Length, [Desk + "Uploads"] = uploads.Length },
            among: Program);

        // A flag the user names instead.
        questions.List("ready-disposed-objects-all-given", Ready("disposed-objects", ("flag", "disposedValue")), resources, static _ => [true],
            holders: new Dictionary<string, int> { [Desk + "Resources"] = resources.Length }, among: Program);
        questions.List("disposed-by-field",
            Query(["Id"], Where("disposedValue", "eq", true)), resources, static r => [r.Id],
            holders: new Dictionary<string, int> { [Desk + "Resources"] = resources.Length }, among: Program);
    }

    private static void AskTexts(HeapQuestions questions, Desk desk)
    {
        string[] headlines = [.. Newsroom.Desk.s_headlines.Where(Holds)];
        string[] values = [.. desk.Archive.Values.Where(Holds)];
        string[] keys = [.. desk.Archive.Keys.Where(Holds)];
        string[] tags = [.. desk.Tags.Where(Holds)];
        questions.List("text-inside",
            StringQuery(["length()"], Where("value()", "contains", s_needle)),
            headlines.Concat(values).Concat(keys).Concat(tags).Concat([desk.Lead!, desk.LongRead!]), static s => [s.Length],
            holders: new Dictionary<string, int>
            {
                [Desk + "s_headlines"] = headlines.Length,
                [Desk + "Archive"] = values.Length + keys.Length,
                [Desk + "Tags"] = tags.Length,
                [Desk + "Lead"] = 1,
                [Desk + "LongRead"] = 1,
            },
            among: Program);
        questions.List("text-inside-any-case",
            StringQuery(["length()"], Where("value()", "contains", s_needle.ToUpperInvariant(), ignoreCase: true), Where("length()", "lt", 1_000)),
            Newsroom.Desk.s_headlines.Concat(desk.Archive.Values).Concat(desk.Archive.Keys).Concat(desk.Tags).Concat([desk.Lead!])
                .Where(HoldsAnyCase),
            static s => [s.Length], among: Program);

        // The ready-made query looks for text without regard to case unless told otherwise.
        string[] anyCase = [.. Newsroom.Desk.s_headlines.Concat(desk.Archive.Values).Concat(desk.Archive.Keys).Concat(desk.Tags).Concat([desk.Lead!, desk.LongRead!]).Where(HoldsAnyCase)];
        questions.List("ready-text-in-strings", Ready("text-in-strings", ("text", s_needle.ToUpperInvariant())), anyCase, static s => [s.Length, s], among: Program);
        questions.List("ready-text-in-strings-all-given", Ready("text-in-strings", ("text", s_needle), ("ignoreCase", false)), anyCase.Where(Holds), static s => [s.Length, s], among: Program);

        static bool Holds(string text) => text.Contains(s_needle);

        static bool HoldsAnyCase(string text) =>
#if NETFRAMEWORK
            text.IndexOf(s_needle, StringComparison.OrdinalIgnoreCase) >= 0;
#else
            text.Contains(s_needle, StringComparison.OrdinalIgnoreCase);
#endif
    }

    private static void AskSubscribers(HeapQuestions questions, Desk desk)
    {
        (string Holder, int Count)[] events =
        [
            (Wire + "Broadcast", Newsroom.Wire.BroadcastHandlers),
            (Wire + "Published", desk.Reuters.PublishedHandlers),
            (Wire + "Published", desk.Local.PublishedHandlers),
            (Wire + "Corrected", desk.Reuters.CorrectedHandlers),
            (Wire + "OnIdle", desk.Local.OnIdle!.GetInvocationList().Length),
        ];
        AskReady("ready-event-subscribers", 10, Ready("event-subscribers"));
        AskReady("ready-event-subscribers-all-given", 40, Ready("event-subscribers", ("subscribers", 40)));
        void AskReady(string name, int least, JsonObject query)
        {
            (string Holder, int Count)[] matches = [.. events.Where(e => e.Count >= least)];
            questions.List(name, query, matches, static e => [e.Count], holders: matches.GroupBy(static e => e.Holder).ToDictionary(static g => g.Key, static g => g.Count()), among: Program);
        }

        foreach (int least in new[] { 2, 12, 26 })
        {
            (string Holder, int Count)[] matches = [.. events.Where(e => e.Count >= least)];
            questions.List($"subscribers-from-{least}",
                Query(["subscribers()"], Where("subscribers()", "ge", least)), matches, static e => [e.Count],
                holders: matches.GroupBy(static e => e.Holder).ToDictionary(static g => g.Key, static g => g.Count()), among: Program);
        }
    }

    private static Desk Fill(Desk desk)
    {
        for (int i = 0; i < 30; i++)
        {
            var connection = new FeedConnection(i);
            desk.Connections.Add(connection);
            var font = new FontResource(100 + i);
            desk.Resources.Add(i, font);
            if (i % 3 == 0)
            {
                connection.Dispose();
            }

            if (i % 5 == 1)
            {
                font.Dispose();
            }
        }

        desk.Uploads = [.. Enumerable.Range(200, 8).Select(static id => new Upload(id))];
        desk.Uploads[2].Dispose();
        desk.Uploads[7].Dispose();
        desk.Logs.AddRange([new DisposalLog(300, null), new DisposalLog(301, new object()), new DisposalLog(302, true)]);

        Reader[] readers = [.. Enumerable.Range(0, 49).Select(static id => new Reader(id))];
        desk.Readers.AddRange(readers);
        foreach (Reader reader in readers)
        {
            desk.Reuters.Published += reader.OnPublished;
        }

        // Those who left: the array of handlers keeps its length and only the count tells how many there are.
        foreach (Reader reader in readers.Take(24))
        {
            desk.Reuters.Published -= reader.OnPublished;
        }

        foreach (Reader reader in readers.Take(40))
        {
            Newsroom.Wire.Broadcast += reader.OnPublished;
        }

        foreach (Reader reader in readers.Take(3))
        {
            desk.Reuters.Corrected += reader.OnCorrected;
        }

        // One subscriber: a delegate with no list of handlers.
        desk.Local.Published += readers[0].OnPublished;
        foreach (Reader reader in readers.Take(12))
        {
            desk.Local.OnIdle += reader.OnIdle;
        }

        Newsroom.Desk.s_headlines.AddRange(["Rain", "Rain at " + s_needle, s_needle + s_needle, s_needle.Substring(1), s_needle.ToLowerInvariant()]);
        desk.Archive.Add("a-" + s_needle, "nothing");
        desk.Archive.Add("b", s_needle);
        desk.Archive.Add("c", "Flood gate-7");
        desk.Tags = ["x", "<" + s_needle + ">", string.Concat("Flood", "gate-", 70), string.Concat("Flood", "gate-", 8)];
        desk.Lead = "Lead: " + s_needle;

        // The needle lies across the end of the first part a reader takes, and the text is long enough for the large object heap.
        desk.LongRead = new string('.', Part - 3) + s_needle + new string('.', 2 * Part);
        desk.Draft.Append("draft ").Append(s_needle);
        desk.Typed = s_needle.ToCharArray();
        return desk;
    }

    private static JsonObject Query(string[] show, params JsonObject[] conditions) => new()
    {
        ["where"] = new JsonArray([.. conditions]),
        ["show"] = new JsonArray([.. show.Select(static s => (JsonNode)s)]),
        ["holders"] = true,
    };

    private static JsonObject StringQuery(string[] show, params JsonObject[] conditions)
    {
        JsonObject query = Query(show, conditions);
        query["from"] = new JsonObject { ["type"] = typeof(string).FullName };
        return query;
    }
}
