// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.ClinicRecords;
using static DumpMiner.Corpus.HeapQuestions;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Held out: heap queries over a program that was written before the query engine and not looked at while it was built,
/// so that its answers measure the engine rather than how well it was fitted to the other scenarios.
/// </summary>
internal sealed class ClinicRecordsScenario : Scenario
{
    private const string Program = "DumpMiner.Corpus.Scenarios.ClinicRecords.";
    private const int Seed = 20260322;

    private static readonly string s_visit = typeof(Visit).FullName!;

    public override string Name => "clinic-records";

    public override string Title => "Heap queries held out from tuning (control)";

    public override string Description =>
        "A clinic keeps visits of three types under a generic base type, with random values: a composite patient code, a " +
        "room with a nullable bed inside a nested struct, enums stored as long and ushort, nullable numbers and times, and " +
        "references to other visits. It caches scans again and again under keys that are never equal, keeps some " +
        "monitors after disposing them, and rings an alarm with many listeners. The facts list queries with the answers " +
        "the program worked out itself. Nothing in this case was used to tune the query engine. Nothing is wrong.";

    public override string Problem => "none";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var random = new Random(Seed);
        Visit[] visits = AddVisits(random);
        AddResults(random);
        AddTheRest(random);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var questions = new HeapQuestions();
        AskVisits(questions, visits);
        AskResults(questions);
        AskTheRest(questions);
        AskReady(questions, visits);
        var fields = new FieldLabels();
        fields.Add(typeof(Visit), visits);
        fields.Add(typeof(UrgentCheckup), visits.OfType<UrgentCheckup>());
        fields.Add(typeof(CachedResult), Records.Results.Values);
        fields.Add(typeof(Visit), visits.Select(static v => v.FollowUpOf).OfType<Visit>().Distinct(), "FollowUpOf");
        fields.Add(typeof(Visit), visits.Select(static v => v.Author.Practice).OfType<Practice>(), "Author.Practice");
        return new JsonObject { ["queries"] = questions.ToJson(), ["fields"] = fields.ToJson() };
    }

    private static void AskVisits(HeapQuestions questions, Visit[] visits)
    {
        List("key-in-generic-base", static _ => true);
        List("struct-text", static v => v.Patient.Text == "PT-004", Where("Patient.Text", "eq", "PT-004"));
        List("struct-text-contains", static v => v.Patient.Text.Contains("-01"), Where("Patient.Text", "contains", "-01"));
        List("check-digit", static v => v.Patient.CheckDigit is >= 3 and < 6, Where("Patient.CheckDigit", "ge", 3), Where("Patient.CheckDigit", "lt", 6));
        List("long-enum", static v => v.Room.Ward == Ward.South, Where("Room.Ward", "eq", "South"));
        List("long-enum-order", static v => v.Room.Ward > Ward.None, Where("Room.Ward", "gt", "None"));
        List("ushort-enum", static v => v.Urgency == Urgency.High, Where("Urgency", "eq", "High"));
        List("nested-nullable-struct", static v => v.Room.Bed is { Letter: (byte)'B' }, Where("Room.Bed.Letter", "eq", (int)'B'));
        List("nested-nullable-null", static v => v.Room.Bed is null, Where("Room.Bed", "eq", null));
        List("cost-between", static v => v.Cost is > 99.95m and <= 200m, Where("Cost", "gt", 99.95), Where("Cost", "le", 200));
        List("cost-unknown", static v => v.Cost is null, Where("Cost", "eq", null));
        List("started-after", static v => v.Started > new DateTimeOffset(2026, 1, 10, 0, 0, 0, TimeSpan.Zero), Where("Started", "gt", "2026-01-10T00:00:00Z"));
        List("long-visit", static v => v.Length > TimeSpan.FromHours(1.5), Where("Length", "gt", "01:30:00"));
        List("steps", static v => v.Steps > int.MaxValue, Where("Steps", "gt", int.MaxValue));
        List("port", static v => v.Port != 65_535, Where("Port", "ne", 65_535));
        List("fever", static v => v.Fever >= 38.5f, Where("Fever", "ge", 38.5));
        List("no-notes", static v => v.Notes is null, Where("Notes", "eq", null));
        List("follow-up-chain", static v => v.FollowUpOf?.FollowUpOf?.Author.Name == "Dr. A", Where("FollowUpOf.FollowUpOf.Author.Name", "eq", "Dr. A"));
        List("practice", static v => v.Author.Practice?.Name != "Harbour", Where("Author.Practice.Name", "ne", "Harbour"));
        void List(string name, Func<Visit, bool> matches, params JsonObject[] conditions) =>
            questions.List(name, Query(s_visit, true, conditions, ["_key"]), visits.Where(matches), static v => [v.Key]);

        // The field a derived type hides, asked of the derived type: its own, not the base type's.
        questions.List("hidden-by-derived", Query(typeof(UrgentCheckup).FullName!, true, [Where("Urgency", "eq", "Medium")], ["_key"]),
            visits.OfType<UrgentCheckup>().Where(static v => v.Urgency == Urgency.Medium), static v => [v.Key]);
        questions.List("middle-type-exact", Query(typeof(Checkup).FullName!, false, [], ["_key"]), visits.Where(static v => v.GetType() == typeof(Checkup)), static v => [v.Key]);
        questions.List("middle-type-derived", Query(typeof(Checkup).FullName!, true, [], ["_key"]), visits.OfType<Checkup>(), static v => [v.Key]);

        Group("by-patient", static v => [v.Patient.Text], "Patient.Text");
        Group("by-ward-and-urgency", static v => [v.Room.Ward, v.Urgency], "Room.Ward", "Urgency");
        Group("by-cost", static v => [v.Cost], "Cost");
        Group("by-bed-taken", static v => [v.Room.Bed?.Taken], "Room.Bed.Taken");
        Group("by-physician", static v => [v.Author.Name, v.Author.Practice?.Name], "Author.Name", "Author.Practice.Name");
        Group("by-started", static v => [v.Started], "Started");
        Group("by-type", static v => [v.GetType()], "type()");
        void Group(string name, Func<Visit, object?[]> keys, params string[] by) => questions.Groups(name, GroupQuery(s_visit, by), visits, keys);

        JsonObject steps = GroupQuery(s_visit, ["Urgency"]);
        steps["sum"] = "Steps";
        questions.Groups("steps-by-urgency", steps, visits, static v => [v.Urgency], static v => v.Steps);
    }

    private static void AskResults(HeapQuestions questions)
    {
        CachedResult[] results = [.. Records.Results.Values];
        JsonObject repeated = GroupQuery(typeof(CachedResult).FullName!, ["Patient", "Year"]);
        repeated["minCount"] = 3;
        questions.Groups("repeated-composite-key", repeated, results, static r => [r.Patient, r.Year], minCount: 3);
        questions.List("large-scans", Query(typeof(CachedResult).FullName!, false, [Where("Scan.length()", "ge", 900)], ["Patient", "Scan.length()"]),
            results.Where(static r => r.Scan.Length >= 900), static r => [r.Patient, r.Scan.Length]);
    }

    private static void AskTheRest(HeapQuestions questions)
    {
        ClinicRecords.Monitor[] off = [.. Records.Monitors.Values.Where(static m => m.IsOff)];
        questions.List("disposed", Query(null, true, [Where("disposed()", "eq", true)], ["Number"], holders: true), off, static m => [m.Number],
            holders: new Dictionary<string, int> { [Program + "Records.Monitors"] = off.Length }, among: Program);

        questions.List("listeners", Query(null, true, [Where("subscribers()", "ge", 50)], ["subscribers()"], holders: true), [Records.FireAlarm.Listeners], static n => [n],
            holders: new Dictionary<string, int> { [Program + "Alarm<System.Int32>.Raised"] = 1 }, among: Program);

        int[] schedules = [.. Records.Schedules.Values.Select(static s => s.Count).Where(static n => n >= 300)];
        questions.List("large-schedules", Query("System.Collections.Generic.HashSet<System.Guid>", false, [Where("count()", "ge", 300)], ["count()"], holders: true), schedules, static n => [n],
            holders: new Dictionary<string, int> { [Program + "Records.Schedules"] = schedules.Length }, among: Program);

        string[] messages = [.. Records.Messages.Where(static m => m.Contains("allergic to"))];
        questions.List("messages", Query(typeof(string).FullName!, false, [Where("value()", "contains", "allergic to")], ["length()"], holders: true), messages, static m => [m.Length],
            holders: new Dictionary<string, int> { [Program + "Records.Messages"] = messages.Length }, among: Program);
    }

    private static void AskReady(HeapQuestions questions, Visit[] visits)
    {
        questions.List("ready-objects-by-field", Ready("objects-by-field", ("type", s_visit), ("field", "Room.Bed.Letter"), ("op", "gt"), ("value", (int)'A')),
            visits.Where(static v => v.Room.Bed is { Letter: > (byte)'A' }), static v => [v.Room.Bed!.Value.Letter]);
        questions.Groups("ready-group-by-field", Ready("group-by-field", ("type", s_visit), ("field", "Author.Practice.Name"), ("minCount", 2)), visits, static v => [v.Author.Practice?.Name], minCount: 2);
        CachedResult[] results = [.. Records.Results.Values];
        questions.Groups("ready-repeated-keys", Ready("repeated-keys", ("type", typeof(CachedResult).FullName), ("key", "Patient"), ("copies", 20)), results, static r => [r.Patient], minCount: 20);
        questions.List("ready-biggest-collections", Ready("biggest-collections", ("items", 1_000)), [Records.Visits.Count], static n => [n],
            holders: new Dictionary<string, int> { [Program + "Records.Visits"] = 1 }, among: Program);
        questions.List("ready-disposed-objects", Ready("disposed-objects"), Records.Monitors.Values.Where(static m => m.IsOff), static _ => [true], among: Program);
        questions.List("ready-text-in-strings", Ready("text-in-strings", ("text", "allergic to")), Records.Messages, static m => [m.Length, m], among: Program);
        questions.List("ready-event-subscribers", Ready("event-subscribers"), [Records.FireAlarm.Listeners], static n => [n], among: Program);
    }

    private static Visit[] AddVisits(Random random)
    {
        Practice[] practices = [new("Harbour"), new("Hillside"), new(Copy("Harbour"))];
        Physician[] physicians = [new("Dr. A", practices[0]), new("Dr. B", practices[1]), new("Dr. C", null), new(Copy("Dr. A"), practices[2])];
        List<Visit> visits = [];
        for (int i = 0; i < 1_100; i++)
        {
            byte[] key = new byte[16];
            random.NextBytes(key);
            Physician author = physicians[random.Next(physicians.Length)];
            Visit visit = random.Next(4) switch
            {
                0 => new Surgery(new Guid(key), author) { Preparation = visits.LastOrDefault() },
                1 => new UrgentCheckup(new Guid(key), author) { Urgency = random.Next(2) == 0 ? Urgency.Medium : Urgency.Low },
                _ => new Checkup(new Guid(key), author),
            };
            visit.Patient = new PatientCode(Copy($"PT-{random.Next(25):D3}"), random.Next(10));
            Bed? bed = random.Next(3) == 0 ? null : new Bed((byte)('A' + random.Next(3)), random.Next(2) == 0);
            visit.Room = new Room(random.Next(3) switch { 0 => Ward.None, 1 => Ward.North, _ => Ward.South }, (short)random.Next(-5, 40), bed);
            visit.Urgency = random.Next(3) switch { 0 => Urgency.Low, 1 => Urgency.Medium, _ => Urgency.High };
            visit.Cost = random.Next(5) == 0 ? null : random.Next(0, 30) * 9.995m;
            visit.Started = random.Next(6) == 0 ? null : new DateTimeOffset(2026, 1, 1 + random.Next(20), random.Next(24), 0, 0, TimeSpan.FromMinutes(random.Next(-4, 5) * 30));
            visit.Length = TimeSpan.FromMinutes(random.Next(0, 200));
            visit.Steps = random.Next(10) == 0 ? uint.MaxValue - (uint)random.Next(5) : (uint)random.Next(9_000);
            visit.Port = (ushort)(random.Next(8) == 0 ? 65_535 : random.Next(65_535));
            visit.Fever = random.Next(3) == 0 ? null : 36 + (random.Next(16) / 4f);
            visit.Notes = random.Next(2) == 0 ? null : [Copy("rest"), Copy("water")];
            visit.FollowUpOf = visits.Count == 0 || random.Next(2) == 0 ? null : visits[random.Next(visits.Count)];
            visits.Add(visit);
            Records.Visits[visit.Key] = visit;
        }

        return [.. visits];
    }

    // The cache's key is an array, which is equal only to itself, so every lookup misses and loads the scan again.
    private static void AddResults(Random random)
    {
        for (int i = 0; i < 260; i++)
        {
            string patient = Copy($"PT-{random.Next(12):D3}");
            int year = 2020 + random.Next(5);
            Records.Results[new object[] { patient, year }] = new CachedResult(Copy(patient), year, new byte[random.Next(1_000)]);
        }
    }

    private static void AddTheRest(Random random)
    {
        for (int i = 0; i < 45; i++)
        {
            var monitor = new ClinicRecords.Monitor(i);
            Records.Monitors.Add(i * 11, monitor);
            if (random.Next(3) == 0)
            {
                monitor.Dispose();
            }
        }

        for (int group = 0; group < 7; group++)
        {
            Records.Listeners.Add([.. Enumerable.Range(0, 11).Select(static _ => new Listener())]);
            foreach (Listener listener in Records.Listeners[group])
            {
                Records.FireAlarm.Raised += listener.Hear;
            }
        }

        for (int day = 0; day < 9; day++)
        {
            HashSet<Guid> schedule = [.. Enumerable.Range(0, random.Next(600)).Select(static _ => Guid.NewGuid())];
            Records.Schedules.Add("day " + day, schedule);
        }

        for (int i = 0; i < 50; i++)
        {
            Records.Messages.Enqueue(random.Next(4) == 0 ? $"patient {i} is allergic to latex" : $"patient {i} is Allergic To nothing");
        }
    }

    private static JsonObject Query(string? type, bool derived, JsonObject[] conditions, string[] show, bool holders = false)
    {
        var query = new JsonObject { ["where"] = new JsonArray([.. conditions]), ["show"] = Strings(show) };
        if (type is not null)
        {
            query["from"] = new JsonObject { ["type"] = type, ["derived"] = derived };
        }

        if (holders)
        {
            query["holders"] = true;
        }

        return query;
    }

    private static JsonObject GroupQuery(string type, string[] by) =>
        new() { ["from"] = new JsonObject { ["type"] = type, ["derived"] = true }, ["groupBy"] = Strings(by) };

    private static JsonArray Strings(string[] values) => new([.. values.Select(static v => (JsonNode)v)]);

    private static string Copy(string text) => new(text.ToCharArray());
}
