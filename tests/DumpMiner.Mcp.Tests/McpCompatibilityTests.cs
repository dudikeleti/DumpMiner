// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using DumpMiner.Analysis;
using DumpMiner.Diff;
using DumpMiner.Mcp;
using DumpMiner.Memory;
using DumpMiner.Modules;
using DumpMiner.Serialization;
using DumpMiner.Tests.Analysis;

namespace DumpMiner.Tests.Mcp;

/// <summary>
/// Keeps a result of each MCP tool from every version, built from the sample report as the server builds it, and
/// checks that later versions of the server's types still read them.
/// </summary>
public sealed class McpCompatibilityTests
{
    private const string Golden = "tests/golden";
    private const string Handle = "abcd-1";

    public static TheoryData<string> Schemas => [.. McpSchemas.All.Select(s => s.Name)];

    [Theory]
    [MemberData(nameof(Schemas))]
    public void The_golden_result_of_this_version_is_what_the_sample_serializes_to(string name)
    {
        string path = $"{Golden}/{AnalysisReport.CurrentSchemaVersion}/{name}.json";
        Directory.CreateDirectory(Path.GetDirectoryName(RepositoryFiles.PathOf(path))!);

        SchemaSnapshot.AssertMatches(Indented(Sample(name)), path);
    }

    [Theory]
    [MemberData(nameof(Schemas))]
    public void Every_golden_result_of_this_major_version_can_be_read(string name)
    {
        JsonTypeInfo strict = TypeInfo(name, McpJsonContext.Default.Options);
        JsonTypeInfo tolerant = TypeInfo(name, TolerantJson.For(McpJsonContext.Default));
        string[] results = [.. Directory.EnumerateFiles(RepositoryFiles.PathOf(Golden), $"{name}.json", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(RepositoryFiles.Root, f).Replace('\\', '/'))];
        Assert.Contains($"{Golden}/{AnalysisReport.CurrentSchemaVersion}/{name}.json", results);

        Assert.All(results.Where(r => Major(VersionOf(r)) == Major(AnalysisReport.CurrentSchemaVersion)), path =>
        {
            string json = RepositoryFiles.ReadText(path);

            Assert.NotNull(JsonSerializer.Deserialize(json, tolerant));
            if (VersionOf(path) == AnalysisReport.CurrentSchemaVersion)
            {
                Assert.Equal(json, Indented(JsonSerializer.SerializeToNode(JsonSerializer.Deserialize(json, strict), strict)!));
            }
        });
    }

    // The first page of the CLI's golden range, with contents withheld but for the pointers that something is at.
    private static MemoryReadView MemoryReadSample(MemoryReadReport range, McpRedactor redactor)
    {
        MemoryRow[] rows = [.. range.Rows.Take(2)];
        string[] named = [.. rows.SelectMany(static r => r.Values).OfType<string>().Where(v => range.Symbols!.Any(s => s.Value == $"0x{v.TrimStart('0')}"))];
        return new MemoryReadView
        {
            SchemaVersion = range.SchemaVersion,
            Handle = Handle,
            Status = range.Status,
            ReasonCode = range.ReasonCode,
            Address = range.Address,
            Length = range.Length,
            Unit = range.Unit,
            UnitSize = range.UnitSize,
            HeldBytes = range.HeldBytes,
            Meanings = redactor.Meanings(range.Meanings),
            Page = new Page { Total = range.Rows.Count, Truncated = true, NextCursor = "c2" },
            Rows = redactor.Rows(rows, named),
            Unreadable = range.Unreadable,
            Symbols = [.. range.Symbols!.Select(s => s with { Meanings = redactor.Meanings(s.Meanings) })],
            Notes = range.Notes,
            Redactions = redactor.Redactions,
            Next =
            [
                Next("read_memory", "More rows follow.", ("address", range.Address), ("length", range.Length), ("unit", "pointers"), ("cursor", "c2"), ("maxItems", 2)),
                Next("get_stack", "The thread's stack.", ("thread", 1)),
                Next("get_object", "Read the object's fields.", ("address", "0x7f3a2c4e1000")),
            ],
        };
    }

    // The CLI's golden document has objects and groups, where a query gives one of them: this one gives objects, and compares no text, as that is withheld.
    private static HeapQueryView HeapQuerySample(HeapQueryReport report, McpRedactor redactor)
    {
        HeapQueryResult result = report.Result!;
        HeapQuery query = report.Query with
        {
            Name = null,
            Description = null,
            Where = [.. report.Query.Where!.Where(static c => c.Op != QueryOperator.StartsWith)],
            GroupBy = null,
            MinCount = null,
            OrderBy = null,
            Descending = null,
            Show = ["Status", "Note", "ExternalKey", "Buyer", "Discount"],
        };
        HeapQueryObject[] objects = [.. result.Objects!.Items.Select(static o => o with { Values = [.. o.Values.Select(static v => v.Kind == QueryValueKind.Text ? v with { Text = null } : v)] })];
        redactor.WithheldValues(objects.SelectMany(static o => o.Values));
        return new HeapQueryView
        {
            SchemaVersion = report.SchemaVersion,
            Handle = Handle,
            Status = report.Status,
            ReasonCode = report.ReasonCode,
            Query = query,
            Heap = report.Heap,
            Examined = result.Examined,
            DerivedNotExamined = result.DerivedNotExamined,
            SimilarTypes = result.SimilarTypes,
            NotRead = result.NotRead,
            Matched = result.Matched,
            Types = result.Types,
            Distinct = null,
            Page = new Page { Total = 42, Truncated = true, NextCursor = "c2" },
            Objects = objects,
            Groups = null,
            Holders = result.Holders,
            Redactions = redactor.Redactions,
            Next =
            [
                Next("query_heap", "More objects follow.", ("type", "Shop.Order"), ("where", new JsonArray([.. query.Where!.Select(static c => (JsonNode)c.Write())])), ("cursor", "c2"), ("maxItems", 1)),
                Next("get_object", "Show the first object on this page.", ("address", objects[0].Address)),
            ],
        };
    }

    // The CLI's golden document of the same data, which the tool's result pages through.
    private static T CliGolden<T>(string name) =>
        (T)JsonSerializer.Deserialize(RepositoryFiles.ReadText($"{Golden}/{AnalysisReport.CurrentSchemaVersion}/{name}.json"), AnalysisJsonContext.Default.GetTypeInfo(typeof(T))!)!;

    private static JsonNode Sample(string name)
    {
        AnalysisReport report = SampleReport.Create();
        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: false);
        Finding finding = report.Findings[0];
        JsonNode result = name switch
        {
            "mcp-opened-dump" => Serialize(
                new OpenedDump
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Dump = redactor.Dump(report.Dump),
                    Redactions = redactor.Redactions,
                    Next = [Next("analyze_dump", "Find the problems in the dump, with evidence.")],
                },
                McpJsonContext.Default.OpenedDump),
            "mcp-closed-dump" => Serialize(new ClosedDump { SchemaVersion = report.SchemaVersion, Handle = Handle }, McpJsonContext.Default.ClosedDump),
            "mcp-analysis-overview" => Serialize(
                new AnalysisOverview
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    Verdict = report.Verdict,
                    Findings = report.Findings,
                    Links = report.Links,
                    Rules = [.. report.Rules.Select(redactor.Rule)],
                    Evidence = report.Evidence.ToDictionary(e => e.Key, e => new EvidenceSummary { Kind = Kind(e.Value), Title = e.Value.Title }),
                    Redactions = redactor.Redactions,
                    Next = [.. report.Verdict.FindingIds.Select(id => Next("get_finding", $"See the evidence behind {id} before explaining it.", ("findingId", id)))],
                },
                McpJsonContext.Default.AnalysisOverview),
            "mcp-finding-detail" => Serialize(
                new FindingDetail
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Finding = finding,
                    Rule = redactor.Rule(report.Rules.First(r => r.RuleId == finding.RuleId)),
                    Evidence = finding.EvidenceIds.ToDictionary(id => id, id => redactor.Evidence(report.Evidence[id], maxFrames: 2)),
                    Links = [.. report.Links.Where(l => l.From == finding.Id || l.To == finding.Id)],
                    Redactions = redactor.Redactions,
                    Next = [],
                },
                McpJsonContext.Default.FindingDetail),
            "mcp-evidence-list" => Serialize(
                new EvidenceList
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Evidence = report.Evidence.ToDictionary(e => e.Key, e => redactor.Evidence(e.Value, maxFrames: 2)),
                    Redactions = redactor.Redactions,
                    Next = [],
                },
                McpJsonContext.Default.EvidenceList),
            "mcp-module-list" => Serialize(
                new ModuleList
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Page = new Page { Total = 5, Truncated = true, NextCursor = "c3" },
                    Modules =
                    [
                        redactor.Module(new DumpModule("System.Private.CoreLib.dll", "/usr/share/dotnet/shared/Microsoft.NETCore.App/11.0.0/System.Private.CoreLib.dll", "0x7f3a2b100000", 18_175_488, InLoaderList: true, InRuntimeList: true) { TimesLoaded = 1 }),
                        redactor.Module(new DumpModule("Shop.dll", "/app/Shop.dll", "0x7f3a40000000", 65_536, InLoaderList: true, InRuntimeList: true) { TimesLoaded = 1 }),
                    ],
                    ModulesWithoutImage = ["Shop.Plugins.Generated"],
                    NativeLibraries =
                    [
                        redactor.Library(new NativeLibrary("libcoreclr.so", "/usr/share/dotnet/shared/Microsoft.NETCore.App/11.0.0/libcoreclr.so", "0x7f3a81400000", 5_630_216, NativeLibraryFormat.Elf)
                        {
                            BuildId = "2e5299ab22fd653a381ea8fe12c9b89646056681",
                            Version = "11.0.26.53018",
                        }),
                    ],
                    Redactions = redactor.Redactions,
                    Next = [Next("list_modules", "More modules follow.", ("cursor", "c3"), ("maxItems", 3))],
                },
                McpJsonContext.Default.ModuleList),
            "mcp-extracted-modules" => Serialize(
                new ExtractedModules
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Folder = redactor.Folder("/srv/extracted/app-modules"),
                    Extractions =
                    [
                        redactor.Extraction(new ModuleExtraction(
                            new DumpModule("Shop.dll", "/app/Shop.dll", "0x7f3a40000000", 65_536, InLoaderList: true, InRuntimeList: true) { TimesLoaded = 1 },
                            "/srv/extracted/app-modules/Shop.dll", ModuleFileSource.Dump, PagesMissing: 0, Error: null)),
                        redactor.Extraction(new ModuleExtraction(
                            new DumpModule("Shop.Data.dll", "/app/Shop.Data.dll", "0x7f3a40100000", 131_072, InLoaderList: true, InRuntimeList: true) { TimesLoaded = 1 },
                            "/srv/extracted/app-modules/Shop.Data.dll", ModuleFileSource.Dump, PagesMissing: 2, Error: null)
                        {
                            Notes = ["The dump lacks 2 of the module's 32 pages.", "No file of the same build was found.", "The missing pages were written as zeros."],
                        }),
                    ],
                    ModulesWithoutImage = ["Shop.Plugins.Generated"],
                    Redactions = redactor.Redactions,
                    Next = [],
                },
                McpJsonContext.Default.ExtractedModules),
            "mcp-thread-list" => Serialize(
                new ThreadList
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Threads = 3,
                    View = "groups",
                    Page = new Page { Total = 2, Truncated = true, NextCursor = "c1" },
                    Groups = [(ThreadGroupEvidence)redactor.Evidence(report.Evidence["E1"], maxFrames: 2)],
                    Rows = null,
                    Redactions = redactor.Redactions,
                    Next = [Next("list_threads", "More groups of threads follow.", ("cursor", "c1"), ("maxItems", 1), ("maxFrames", 2))],
                },
                McpJsonContext.Default.ThreadList),
            "mcp-lock-list" => Serialize(
                new LockList
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Waiting = 1,
                    Page = new Page { Total = 2, Truncated = true, NextCursor = "c1" },
                    Locks = [((LockTableEvidence)report.Evidence["E2"]).Locks[0]],
                    UnknownWaiters = [],
                    Redactions = redactor.Redactions,
                    Next = [Next("list_locks", "More locks follow.", ("cursor", "c1"), ("maxItems", 1))],
                },
                McpJsonContext.Default.LockList),
            "mcp-type-list" => Serialize(
                new TypeList
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Heap = new LiveHeapTotals(LiveObjects: 1_200_000, LiveBytes: 96_000_000, TypeCount: 840, UnscannedThreadStacks: 0),
                    Page = new Page { Total = 840, Truncated = true, NextCursor = "c2" },
                    Types = [new LiveType("System.Byte[]", 78, 67_108_864), new LiveType("Shop.CacheEntry", 4_096, 196_608)],
                    Redactions = redactor.Redactions,
                    Next =
                    [
                        Next("list_types", "More types follow.", ("cursor", "c2"), ("maxItems", 2), ("minBytes", 0)),
                        Next("list_objects", "List the objects of the type with the most bytes on this page.", ("type", "System.Byte[]")),
                    ],
                },
                McpJsonContext.Default.TypeList),
            "mcp-object-list" => Serialize(
                new ObjectListView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Type = "Shop.CacheEntry",
                    MinBytes = 0,
                    Heap = new LiveHeapTotals(LiveObjects: 1_200_000, LiveBytes: 96_000_000, TypeCount: 840, UnscannedThreadStacks: 0),
                    Bytes = 196_608,
                    Page = new Page { Total = 4_096, Truncated = true, NextCursor = "c3" },
                    Objects =
                    [
                        new HeapObject("0x7f3a1c02d6e8", "Shop.CacheEntry", 48, ObjectGeneration.Gen2) { Live = true },
                        new HeapObject("0x7f3a1c02d718", "Shop.CacheEntry", 48, ObjectGeneration.Gen2) { Live = true },
                    ],
                    Redactions = redactor.Redactions,
                    Next =
                    [
                        Next("list_objects", "More objects follow.", ("type", "Shop.CacheEntry"), ("minBytes", 0L), ("cursor", "c3"), ("maxItems", 2)),
                        Next("find_roots", "Find what keeps the largest object on this page alive.", ("address", "0x7f3a1c02d6e8")),
                    ],
                },
                McpJsonContext.Default.ObjectListView),
            "mcp-handle-list" => Serialize(
                new HandleListView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Kinds = CliGolden<HandleReport>("handle-report").Kinds,
                    Page = new Page { Total = 18, Truncated = true, NextCursor = "c3" },
                    Handles = CliGolden<HandleReport>("handle-report").Handles!.Items,
                    Redactions = redactor.Redactions,
                    Next =
                    [
                        Next("list_handles", "More handles follow.", ("kinds", new JsonArray("strong", "pinned", "dependent")), ("cursor", "c3"), ("maxItems", 3)),
                        Next("get_object", "See the object of the first handle on this page.", ("address", "0x7f679d4022e8")),
                    ],
                },
                McpJsonContext.Default.HandleListView),
            "mcp-finalizer-queue" => Serialize(
                new FinalizerQueueView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    FinalizerThread = CliGolden<FinalizerQueueReport>("finalizer-queue-report").FinalizerThread,
                    Ready = 10_001,
                    Registered = 36,
                    Page = new Page { Total = 16, Truncated = true, NextCursor = "c2" },
                    Types = [.. CliGolden<FinalizerQueueReport>("finalizer-queue-report").Types.Take(2)],
                    Objects = null,
                    Redactions = redactor.Redactions,
                    Next =
                    [
                        Next("get_finalizer_queue", "More types follow.", ("list", "types"), ("readyOnly", false), ("cursor", "c2"), ("maxItems", 2)),
                        Next("get_finalizer_queue", "List the objects of the type with the most objects on this page.", ("list", "objects"), ("readyOnly", false), ("type", "Shop.NativeBuffer")),
                        Next("list_threads", "See what the finalizer thread (managed thread 2) is doing while objects wait for it."),
                    ],
                },
                McpJsonContext.Default.FinalizerQueueView),
            "mcp-string-list" => Serialize(
                new StringListView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Thresholds = CliGolden<StringReport>("string-report").Thresholds with { MaxLength = 0 },
                    Heap = CliGolden<StringReport>("string-report").Heap,
                    Strings = CliGolden<StringReport>("string-report").Strings,
                    Page = new Page { Total = 205, Truncated = true, NextCursor = "c2" },
                    Values = new McpRedactor(includePaths: false, includeExceptionMessages: false).Values(CliGolden<StringReport>("string-report").Values!.Items),
                    Redactions = redactor.Redactions with { ObjectContents = 2 },
                    Next =
                    [
                        Next("list_strings", "More values follow.", ("liveness", "live"), ("minCount", 2), ("maxLength", 100), ("cursor", "c2"), ("maxItems", 2)),
                        Next("find_roots", "Find what keeps the first copy of the value that wastes the most bytes alive.", ("address", "0x7f3a2c020a18")),
                    ],
                },
                McpJsonContext.Default.StringListView),
            "mcp-field-list" => Serialize(
                new FieldListView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Type = CliGolden<FieldListReport>("field-list-report").Type,
                    Derived = true,
                    Path = null,
                    Types = CliGolden<FieldListReport>("field-list-report").Types,
                    SimilarTypes = null,
                    Page = new Page { Total = 4, Truncated = true, NextCursor = "c2" },
                    Fields = [.. CliGolden<FieldListReport>("field-list-report").Fields!.Take(3)],
                    ComputedValues = CliGolden<FieldListReport>("field-list-report").ComputedValues,
                    Redactions = redactor.Redactions,
                    Next =
                    [
                        Next("list_fields", "More fields follow.", ("type", "Shop.Order"), ("cursor", "c2"), ("maxItems", 3)),
                        Next("query_heap", "Count the objects by Status.", ("type", "Shop.Order"), ("derived", true), ("groupBy", new JsonArray("Status"))),
                    ],
                },
                McpJsonContext.Default.FieldListView),
            "mcp-heap-query" => Serialize(HeapQuerySample(CliGolden<HeapQueryReport>("heap-query-report"), redactor), McpJsonContext.Default.HeapQueryView),
            "mcp-sync-block-list" => Serialize(
                new SyncBlockListView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Source = SyncBlockSource.DataAccessLibrary,
                    Total = 3,
                    Free = 1,
                    Held = 1,
                    HeldOnly = false,
                    Page = new Page { Total = 3, Truncated = true, NextCursor = "c2" },
                    Entries = [.. CliGolden<SyncBlockReport>("sync-block-report").Entries!.Items.Take(2)],
                    Redactions = redactor.Redactions,
                    Next =
                    [
                        Next("list_sync_blocks", "More entries follow.", ("heldOnly", false), ("cursor", "c2"), ("maxItems", 2)),
                        Next("list_locks", "See which threads wait for the monitors held."),
                    ],
                },
                McpJsonContext.Default.SyncBlockListView),
            "mcp-heap-verification" => Serialize(
                new HeapVerificationView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Objects = 1_702,
                    Segments = 6,
                    SyncBlocks = 2,
                    SyncBlockSource = SyncBlockSource.DataAccessLibrary,
                    Page = new Page { Total = 2, Truncated = false, NextCursor = null },
                    Corruptions = CliGolden<HeapVerificationReport>("heap-verification-report").Corruptions!.Items,
                    Redactions = redactor.Redactions,
                    Next = [Next("what_is", "See what is at the first corrupt object's address.", ("value", "0x7f3a2c0122b8"))],
                },
                McpJsonContext.Default.HeapVerificationView),
            "mcp-out-of-memory" => Serialize(
                new OutOfMemoryView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Heaps = 1,
                    Records = CliGolden<OutOfMemoryReport>("out-of-memory-report").Records,
                    Redactions = redactor.Redactions,
                    Next =
                    [
                        Next("list_segments", "See how much memory each part of the heap had committed."),
                        Next("get_memory", "See where the process's memory went."),
                    ],
                },
                McpJsonContext.Default.OutOfMemoryView),
            "mcp-segment-list" => Serialize(
                new SegmentListView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Server = false,
                    Regions = true,
                    Heaps = 1,
                    Kinds = CliGolden<SegmentReport>("segment-report").Kinds,
                    Page = new Page { Total = 7, Truncated = true, NextCursor = "c2" },
                    Segments = [.. CliGolden<SegmentReport>("segment-report").Segments.Items.Take(2)],
                    Redactions = redactor.Redactions,
                    Next = [Next("list_segments", "More segments follow.", ("cursor", "c2"), ("maxItems", 2))],
                },
                McpJsonContext.Default.SegmentListView),
            "mcp-runtime-view" => Serialize(
                new RuntimeView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Domains = null,
                    CodeManagers = null,
                    Type = CliGolden<RuntimeReport>("runtime-report").Type! with { Slots = [.. CliGolden<RuntimeReport>("runtime-report").Type!.Slots!.Take(2)] },
                    Page = new Page { Total = 148, Truncated = true, NextCursor = "c2" },
                    Notes = [],
                    Redactions = redactor.Redactions,
                    Next = [Next("get_runtime", "More slots follow.", ("type", "0x7f29a5ed3650"), ("cursor", "c2"), ("maxItems", 2))],
                },
                McpJsonContext.Default.RuntimeView),
            "mcp-whatis-view" => Serialize(
                new WhatIsView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Value = CliGolden<WhatIsReport>("whatis-report").Value,
                    Meanings = CliGolden<WhatIsReport>("whatis-report").Meanings,
                    Notes = [],
                    Redactions = redactor.Redactions,
                    Next = [Next("get_method", "The method's IL, exception clauses and native code.", ("address", "0x7f49ac7f7960"))],
                },
                McpJsonContext.Default.WhatIsView),
            "mcp-memory-read-view" => Serialize(
                MemoryReadSample(CliGolden<MemoryReadReport>("memory-read-report"), redactor),
                McpJsonContext.Default.MemoryReadView),
            "mcp-exception-list" => Serialize(
                new ExceptionListView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Types = CliGolden<ExceptionListReport>("exception-list-report").Types,
                    Page = new Page { Total = 4, Truncated = true, NextCursor = "c2" },
                    Exceptions = [.. CliGolden<ExceptionListReport>("exception-list-report").Exceptions!.Items.Select(redactor.Exception)],
                    Redactions = redactor.Redactions,
                    Next =
                    [
                        Next("list_exceptions", "More exceptions follow.", ("liveOnly", false), ("cursor", "c2"), ("maxItems", 2)),
                        Next("get_object", "See the first exception on this page whole, with its fields.", ("address", "0x7f4935c0b440")),
                    ],
                },
                McpJsonContext.Default.ExceptionListView),
            "mcp-threadpool-view" => Serialize(
                new ThreadPoolView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Counters = CliGolden<ThreadPoolReport>("threadpool-report").Counters,
                    Threads = CliGolden<ThreadPoolReport>("threadpool-report").Threads,
                    Queues = CliGolden<ThreadPoolReport>("threadpool-report").Queues,
                    QueuedWorkItems = 3,
                    Callbacks = CliGolden<ThreadPoolReport>("threadpool-report").Callbacks,
                    Page = new Page { Total = 3, Truncated = true, NextCursor = "c2" },
                    WorkItems = [.. CliGolden<ThreadPoolReport>("threadpool-report").WorkItems!.Items.Take(2)],
                    Notes = [],
                    Redactions = redactor.Redactions,
                    Next =
                    [
                        Next("get_threadpool", "More work items follow.", ("cursor", "c2"), ("maxItems", 2)),
                        Next("list_threads", "See what the running workers are doing."),
                    ],
                },
                McpJsonContext.Default.ThreadPoolView),
            "mcp-timer-list" => Serialize(
                new TimerListView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Count = 2,
                    Periodic = 2,
                    Queues = CliGolden<TimerReport>("timer-report").Queues,
                    Callbacks = CliGolden<TimerReport>("timer-report").Callbacks,
                    Page = new Page { Total = 2, Truncated = true, NextCursor = "c1" },
                    Timers = [.. CliGolden<TimerReport>("timer-report").Timers!.Items.Take(1)],
                    Notes = [],
                    Redactions = redactor.Redactions,
                    Next =
                    [
                        Next("list_timers", "More timers follow.", ("cursor", "c1"), ("maxItems", 1)),
                        Next("get_object", "See the object the first timer's callback runs on.", ("address", "0x7fe131c48fa0")),
                    ],
                },
                McpJsonContext.Default.TimerListView),
            "mcp-async-list" => Serialize(
                new AsyncListView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Counts = CliGolden<AsyncReport>("async-report").Counts,
                    Methods = CliGolden<AsyncReport>("async-report").Methods,
                    Page = new Page { Total = 1, Truncated = false, NextCursor = null },
                    Chains = CliGolden<AsyncReport>("async-report").Chains!.Items,
                    Notes = [],
                    Redactions = redactor.Redactions,
                    Next = [Next("find_roots", "See what keeps the first chain's first task alive.", ("address", "0x7f16a9c108b0"))],
                },
                McpJsonContext.Default.AsyncListView),
            "mcp-object-view" => Serialize(
                new ObjectView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Target = new HeapObject("0x7f3a2c01d2e8", "Shop.CacheEntry", 48, ObjectGeneration.Gen2),
                    MethodTable = "0x7f3a3a2071a0",
                    TypeModule = "Shop.dll",
                    TypeToken = "0x0200002a",
                    Header = new ObjectHeader { Address = "0x7f3a2c01d2e0", Value = "0x0d1c7a8c", Content = HeaderContent.HashCode, HashCode = 0x011c7a8c, HashCodeKnown = true, SyncBlockIndex = null, FinalizerSuppressed = false, Monitor = null, SyncBlock = null, StringChars = null },
                    Exception = null,
                    Delegate = null,
                    Retained = null,
                    Fields =
                    [
                        new ObjectField { Name = "Key", StoredName = null, DeclaringType = null, Type = "System.String", TypeMethodTable = "0x7f3a2c4b1e40", Offset = 8, Token = "0x04000081", Kind = ObjectValueKind.Reference, StructNote = null, Value = null, EnumMember = null, Address = "0x7f3a2c01d318", ObjectType = "System.String" },
                        new ObjectField { Name = "_state", StoredName = null, DeclaringType = null, Type = "Shop.EntryState", TypeMethodTable = null, Offset = 24, Token = "0x04000083", Kind = ObjectValueKind.Value, StructNote = null, Value = "2", EnumMember = "Expired", Address = null, ObjectType = null },
                        new ObjectField { Name = "Created._dateData", StoredName = "<Created>k__BackingField._dateData", DeclaringType = null, Type = "System.UInt64", TypeMethodTable = "0x7f3a2c4b2a18", Offset = 32, Token = "0x04000452", Kind = ObjectValueKind.Value, StructNote = null, Value = "5249575839128473600", EnumMember = null, Address = null, ObjectType = null },
                        new ObjectField { Name = "_next", StoredName = null, DeclaringType = null, Type = null, TypeMethodTable = null, Offset = 16, Token = "0x04000082", Kind = ObjectValueKind.Reference, StructNote = null, Value = null, EnumMember = null, Address = null, ObjectType = null },
                    ],
                    Page = null,
                    Elements = null,
                    Text = null,
                    Layout = redactor.Layout(new ObjectLayout
                    {
                        PointerSize = 8,
                        AlignedSize = 48,
                        Boxed = false,
                        HeaderWord = HeaderWordLayout.Wide,
                        Parts =
                        [
                            new LayoutPart(-8, 4, LayoutPartKind.HeaderPadding, null, null),
                            new LayoutPart(-4, 4, LayoutPartKind.HeaderWord, null, null),
                            new LayoutPart(0, 8, LayoutPartKind.MethodTable, null, null),
                            new LayoutPart(8, 8, LayoutPartKind.Field, "Key", null),
                            new LayoutPart(16, 8, LayoutPartKind.Field, "_next", null),
                            new LayoutPart(24, 4, LayoutPartKind.Field, "_state", null),
                            new LayoutPart(28, 4, LayoutPartKind.Padding, null, null),
                            new LayoutPart(32, 8, LayoutPartKind.Field, "Created._dateData", null),
                        ],
                        Bytes = "000000008c7a1c0da071203a3a7f000018d3012c3a7f00000000000000000000020000000000000000d0b988693dda48",
                        Element = null,
                    }),
                    Redactions = redactor.Redactions,
                    Next = [],
                },
                McpJsonContext.Default.ObjectView),
            "mcp-object-comparison" => Serialize(
                new ObjectComparisonView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Left = new ComparedObject("0x7f3a2c4e1000", "System.Byte[]", "0x7f3a3a1b9cd0", 4_120, ObjectGeneration.Gen2),
                    Right = new ComparedObject("0x7f3a2c4e2018", "System.Byte[]", "0x7f3a3a1b9cd0", 4_120, ObjectGeneration.Gen0),
                    SameType = true,
                    Compared = ComparedContent.Elements,
                    Equal = false,
                    Differences = 1_204,
                    NotCompared = 0,
                    Fields = null,
                    Page = new Page { Total = 1_204, Truncated = true, NextCursor = "c2" },
                    Elements = redactor.Elements(
                        new ElementComparison(4_096, 4_096, 1_204, 0, true, 17,
                        [
                            new ElementDifference(3, Byte(3, "0"), Byte(3, "128"), false),
                            new ElementDifference(9, Byte(9, "17"), Byte(9, "0"), false),
                        ]),
                        "System.Byte[]"),
                    Text = null,
                    Redactions = redactor.Redactions,
                    Next = [Next("compare_objects", "More differing elements follow.", ("left", "0x7f3a2c4e1000"), ("right", "0x7f3a2c4e2018"), ("cursor", "c2"), ("maxItems", 2))],
                },
                McpJsonContext.Default.ObjectComparisonView),
            "mcp-stack" => Serialize(
                new StackView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Thread = new StackThread
                    {
                        ManagedThreadId = 7,
                        OSThreadId = 1_526,
                        Address = "0x55c41f503050",
                        IsAlive = true,
                        IsFinalizer = false,
                        IsGc = false,
                        StackBase = null,
                        StackLimit = null,
                        CurrentException = null,
                    },
                    ThreadDetails = redactor.Thread(new ThreadDetails
                    {
                        ManagedThreadId = 7,
                        OSThreadId = 1_526,
                        DebuggerIndex = 9,
                        Address = "0x55c41f503050",
                        Name = ".NET TP Worker",
                        Roles = [ThreadRole.ThreadPoolWorker],
                        IsAlive = true,
                        State = "0x3021220",
                        StateFlags = [ThreadStateBit.LegalToJoin, ThreadStateBit.Background, ThreadStateBit.ClrOwns, ThreadStateBit.FullyInitialized, ThreadStateBit.ThreadPoolWorker, ThreadStateBit.Interruptible],
                        GcMode = ThreadGcMode.Preemptive,
                        LockCount = -1,
                        Apartment = ThreadApartment.None,
                        IsBackground = true,
                        CurrentException = null,
                        StackBase = null,
                        StackLimit = null,
                        AllocationContext = new ThreadAllocationContext("0x7f16a9c174f0", "0x7f16a9c19050"),
                        Domain = "0x55dd81f5a5b0",
                        StackSignature = "0f1e2d3c4b5a6978",
                    }),
                    ThreadNote = null,
                    Page = new Page { Total = 14, Truncated = true, NextCursor = "c1" },
                    TotalIsLowerBound = false,
                    Frames =
                    [
                        redactor.Frame(new ThreadFrame
                        {
                            Index = 0,
                            Kind = FrameKind.Managed,
                            Name = "Shop.Banking.Account.Transfer",
                            Module = "Shop.dll",
                            InstructionPointer = "0x7f3a39b3d4f2",
                            StackPointer = "0x7f3a24ffdbd0",
                            Method = new MethodRef { Name = "Shop.Banking.Account.Transfer", Signature = "Shop.Banking.Account.Transfer(Shop.Banking.Account, Int32)", Module = "Shop.dll", MetadataToken = "0x06000012", MethodDesc = "0x7f3a3a2071c8" },
                            IlOffset = 42,
                            IlOffsetNote = null,
                            Source = new SourceLocation("/src/Shop/Banking/Account.cs", 28, 13),
                            SourceNote = null,
                            Roots = [new StackRoot("0x7f3a24ffdc00", "rbp-0x30", new ObjectRef { Address = "0x7f3a29c0b088", Type = "Shop.Banking.Account" }, Interior: false, Pinned: false, InteriorAddress: null)],
                            RootsNote = null,
                            Arguments =
                            [
                                new FrameVariable
                                {
                                    Index = 0,
                                    Name = "this",
                                    Type = "Shop.Banking.Account",
                                    Kind = ObjectValueKind.Reference,
                                    Available = true,
                                    Home = "0x7f3a24ffdc08",
                                    InRegister = false,
                                    Value = null,
                                    EnumMember = null,
                                    Address = "0x7f3a29c0b088",
                                    ObjectType = "Shop.Banking.Account",
                                    Fields = null,
                                },
                                new FrameVariable
                                {
                                    Index = 2,
                                    Name = "amount",
                                    Type = "System.Int32",
                                    Kind = ObjectValueKind.Value,
                                    Available = true,
                                    Home = null,
                                    InRegister = true,
                                    Value = "25",
                                    EnumMember = null,
                                    Address = null,
                                    ObjectType = null,
                                    Fields = null,
                                },
                            ],
                            Locals = [],
                            VariablesNote = null,
                            ModuleOffset = null,
                            Symbol = null,
                            SymbolOffset = null,
                            SymbolIsExact = null,
                            SymbolFrom = null,
                            FoundBy = null,
                            UnwindNote = null,
                        }),
                        redactor.Frame(new ThreadFrame
                        {
                            Index = 1,
                            Kind = FrameKind.Native,
                            Name = "libcoreclr.so+0x3b1e69",
                            Module = "libcoreclr.so",
                            InstructionPointer = "0x7f4a11db1e69",
                            StackPointer = "0x7f3a24ffdd10",
                            Method = null,
                            IlOffset = null,
                            IlOffsetNote = null,
                            Source = null,
                            SourceNote = null,
                            Roots = [],
                            RootsNote = null,
                            Arguments = null,
                            Locals = null,
                            VariablesNote = null,
                            ModuleOffset = "0x3b1e69",
                            Symbol = null,
                            SymbolOffset = null,
                            SymbolIsExact = null,
                            SymbolFrom = null,
                            FoundBy = NativeFrameSource.RuntimeFrame,
                            UnwindNote = null,
                        }),
                    ],
                    RootsNote = null,
                    VariablesNote = null,
                    NativeFramesNote = null,
                    Redactions = redactor.Redactions,
                    Next = [Next("get_stack", "More frames follow, toward the thread's start.", ("thread", 7), ("cursor", "c1"), ("maxItems", 1))],
                },
                McpJsonContext.Default.StackView),
            "mcp-saved-object" => Serialize(
                new SavedObjectView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Target = new HeapObject("0x7f3a2c4e1000", "System.Byte[]", 65_560, ObjectGeneration.Large),
                    Saved = redactor.Saved(new SavedObject("/srv/saved/app-objects/0x7f3a2c4e1000-Byte.bin", SavedContent.Elements, 65_536)),
                    Redactions = redactor.Redactions,
                    Next = [],
                },
                McpJsonContext.Default.SavedObjectView),
            "mcp-saved-memory" => Serialize(
                new SavedMemoryView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Address = "0x7ffd5e3a1f80",
                    Length = 32,
                    Unreadable = CliGolden<MemoryReadReport>("memory-read-report").Unreadable,
                    Saved = redactor.Saved(new SavedMemory("/srv/saved/app-objects/0x7ffd5e3a1f80-32-bytes.bin", 32, 8)),
                    Redactions = redactor.Redactions,
                    Next = [],
                },
                McpJsonContext.Default.SavedMemoryView),
            "mcp-method-view" => Serialize(
                new MethodView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Address = "0x7f3a80586868",
                    FoundBy = MethodFoundBy.InstructionPointer,
                    Method = new MethodRef { Name = "Shop.CacheEntry.Refresh", Signature = "Shop.CacheEntry.Refresh(Int32)", Module = "Shop.dll", MetadataToken = "0x0600002a", MethodDesc = "0x7f3a80a1c3d8" },
                    Compilation = MethodCompilation.Jit,
                    Code = [new CodeRegion(CodeRegionKind.Hot, "0x7f3a80586820", 112)],
                    CodeNote = null,
                    Page = new Page { Total = 6, Truncated = true, NextCursor = "c4" },
                    IL = new MethodIL
                    {
                        Source = ModuleFileSource.Dump,
                        Origin = MethodILOrigin.Profiler,
                        OriginNote = null,
                        RejitId = null,
                        MetadataChange = MetadataChange.Read,
                        MetadataNote = null,
                        Address = "0x7f3a9c0d2250",
                        SizeBytes = 21,
                        MaxStack = 2,
                        InitLocals = true,
                        LocalSignature = "0x11000007",
                        LocalSignatureBytes = "07011208",
                        Header = new MethodBodyHeader(MethodBodyFormat.Fat, "1b3002001500000007000011", 0x1b),
                        MetadataSource = ModuleFileSource.Dump,
                        Instructions =
                        [
                            new ILInstruction(0, "ldarg.0", null, null, "02"),
                            new ILInstruction(1, "ldstr", null, "0x70000123", "7223010070"),
                            new ILInstruction(6, "call", "void [System.Console]System.Console::WriteLine(string)", "0x0a000019", "281900000a"),
                            new ILInstruction(11, "leave.s", "IL_0014", null, "de07"),
                        ],
                        ExceptionClauses = [new ExceptionClause(ExceptionClauseKind.Catch, 0, 13, 13, 7, "[System.Runtime]System.IO.IOException", null, 0, "0x01000015", Fat: false, "000000000d0d000715000001")],
                        Locals = [new LocalVariable(0, "class Shop.CacheEntry", Pinned: false, ByRef: false, "1208")],
                    },
                    ILNote = null,
                    ModuleIL = null,
                    ModuleILNote = "Ask with list module-il for the IL the method's module defines.",
                    ILCheck = new ILCheck { Problems = [], Limits = null },
                    ILCheckNote = null,
                    ILToNative =
                    [
                        new ILToNative(null, ILToNativeKind.Prolog, "0x7f3a80586820", "0x7f3a80586830"),
                        new ILToNative(0, ILToNativeKind.IL, "0x7f3a80586830", "0x7f3a80586868"),
                        new ILToNative(null, ILToNativeKind.Epilog, "0x7f3a80586868", "0x7f3a80586890"),
                    ],
                    ILToNativeNote = null,
                    Disassembly = null,
                    DisassemblyNote = "Ask with list native for the native instructions.",
                    CodeHeader = new NativeCodeHeader(
                        "0x7f3a80586820",
                        112,
                        NativeCodeMaker.Jit,
                        "0x7f3a80a91c40",
                        new GCStopPoints(["0x7f3a80586862"], [new CodeRange("0x7f3a80586830", "0x7f3a80586848")]),
                        StopPointsNote: null),
                    CodeHeaderNote = null,
                    CodeVersions = [new CodeVersion("0x7f3a80586820", 112, CodeTier.QuickJitted, Current: true, HoldsAddress: true)],
                    CodeVersionsNote = null,
                    NativeExceptionClauses = [new NativeExceptionClause(ExceptionClauseKind.Catch, "0x7f3a80586830", "0x7f3a80586868", "0x7f3a80586878", "0x7f3a80586890", null, "System.IO.IOException", CatchesAll: false, Duplicate: false, ILClause: 0)],
                    NativeExceptionClausesNote = null,
                    Redactions = redactor.Redactions with { ObjectContents = 1 },
                    Next = [Next("get_method", "More IL instructions follow.", ("address", "0x7f3a80586868"), ("cursor", "c4"), ("maxItems", 4))],
                },
                McpJsonContext.Default.MethodView),
            "mcp-decompile-view" => Serialize(
                new DecompileView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Target = "0x7f3a80586868",
                    Item = new CodeItem(
                        CodeItemKind.Method,
                        "Shop.CacheEntry.Refresh",
                        "Shop.dll",
                        "0x0600002a",
                        new MethodRef { Name = "Shop.CacheEntry.Refresh", Signature = "Shop.CacheEntry.Refresh(Int32)", Module = "Shop.dll", MetadataToken = "0x0600002a", MethodDesc = "0x7f3a80a1c3d8" }),
                    Source = ModuleFileSource.Dump,
                    Decompiler = new DecompilerInfo("ICSharpCode.Decompiler", "11.3.0.10298"),
                    Page = new Page { Total = 14, Truncated = true, NextCursor = "c5" },
                    Code = "public void Refresh(int attempts)\n{\n\ttry\n\t{\n\t\tConsole.WriteLine(\"<withheld>\");",
                    SequencePoints = [new CodeSequencePoint("0x0600002a", 0, 11, 5, 3, 5, 35)],
                    Notes = ["Neither the dump nor this machine holds the assembly Shop.Pricing, which the module needs, so its types are known only by the names the module gives them, and declarations and code that use them may read less well."],
                    ReadOnThisMachine =
                    [
                        new LocalAssembly(
                            "System.Collections.Concurrent",
                            "11.0.0.0",
                            "10.0.0.0",
                            "System.Collections.Concurrent.dll",
                            LocalAssemblyFolder.Runtime,
                            Direct: true,
                            ReferencedBy: [],
                            ForwardedTypes: 0,
                            ForwardsTo: [],
                            ForwardedTypesUsed: []),
                    ],
                    Redactions = redactor.Redactions with { ObjectContents = 1 },
                    Next =
                    [
                        Next("decompile", "More lines follow.", ("target", "0x7f3a80586868"), ("cursor", "c5"), ("maxLines", 5)),
                        Next("get_method", "The method's IL, exception clauses and native code.", ("address", "0x7f3a80a1c3d8")),
                    ],
                },
                McpJsonContext.Default.DecompileView),
            "mcp-metadata-view" => Serialize(
                new MetadataView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Target = "Shop.dll!Shop.CacheEntry",
                    Item = new CodeItem(CodeItemKind.Type, "Shop.CacheEntry", "Shop.dll", "0x02000011", null),
                    Source = ModuleFileSource.Dump,
                    Module = null,
                    References = null,
                    Page = new Page { Total = 9, Truncated = true, NextCursor = "c4" },
                    Types = null,
                    Type = new MetadataType
                    {
                        Token = "0x02000011",
                        Name = "Shop.CacheEntry",
                        Kind = MetadataTypeKind.Class,
                        Declaration = "public sealed class CacheEntry",
                        BaseType = "System.Object",
                        Interfaces = ["System.IDisposable"],
                        Attributes = [new AttributeUse("System.Diagnostics.DebuggerDisplayAttribute", "\"<withheld>\"")],
                        Layout = new MetadataLayout(MetadataLayoutKind.Auto, 0, 0),
                        MethodTable = "0x7f3a80a1c450",
                        Members = new MetadataMembers(
                            Total: 9,
                            Skip: 0,
                            Truncated: true,
                            Fields:
                            [
                                new MetadataField { Token = "0x04000031", Name = "Prefix", Declaration = "public const string Prefix", Constant = "\"<withheld>\"", Offset = null, Attributes = [] },
                                new MetadataField { Token = "0x04000032", Name = "_value", Declaration = "private byte[] _value", Constant = null, Offset = null, Attributes = [] },
                            ],
                            Methods:
                            [
                                new MetadataMethod
                                {
                                    Token = "0x0600002a",
                                    Name = "Refresh",
                                    Declaration = "public void Refresh(int attempts)",
                                    Rva = "0x2104",
                                    Attributes = [],
                                    MethodDesc = "0x7f3a80a1c3d8",
                                    Compiled = true,
                                },
                            ],
                            Properties:
                            [
                                new MetadataProperty { Token = "0x17000009", Name = "Size", Declaration = "public int Size { get; }", Getter = "0x0600002c", Setter = null, Attributes = [] },
                            ],
                            Events: [],
                            NestedTypes: []),
                    },
                    Notes = [],
                    Redactions = redactor.Redactions with { ObjectContents = 2 },
                    Next =
                    [
                        Next("get_metadata", "More members follow.", ("target", "Shop.dll!Shop.CacheEntry"), ("cursor", "c4"), ("maxItems", 4)),
                        Next("decompile", "The type's C#.", ("target", "Shop.dll!Shop.CacheEntry")),
                    ],
                },
                McpJsonContext.Default.MetadataView),
            "mcp-usage-view" => Serialize(
                new UsageView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Target = "Shop.Account.Owner",
                    Page = new Page { Total = 14, Truncated = true, NextCursor = "c6" },
                    Members = [redactor.Usage(SampleReport.Usage)],
                    Redactions = redactor.Redactions,
                    Next =
                    [
                        Next("find_usages", "More places follow.", ("target", "Shop.Account.Owner"), ("cursor", "c6"), ("maxItems", 2)),
                        Next("decompile", "The C# of Shop.Ledger.Release.", ("target", "Shop.dll!0x06000021")),
                    ],
                },
                McpJsonContext.Default.UsageView),
            "mcp-root-path-view" => Serialize(
                new RootPathView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Target = new HeapObject("0x7f3a2c01d2e8", "Shop.CacheEntry", 48, ObjectGeneration.Gen2),
                    Live = true,
                    UnscannedThreadStacks = 0,
                    Page = new Page { Total = 3, Truncated = true, NextCursor = "c2" },
                    Roots =
                    [
                        new RootPath
                        {
                            Root = new PathRoot { Kind = RootKind.StaticField, Name = "Shop.Cache.Entries" },
                            Length = 3,
                            Steps =
                            [
                                new PathStep { Address = "0x7f3a2c000100", Type = "System.Collections.Generic.Dictionary<System.String, Shop.CacheEntry>", Field = null },
                                new PathStep { Address = "0x7f3a2c004000", Type = "System.Collections.Generic.Dictionary<System.String, Shop.CacheEntry>+Entry[]", Field = "_entries" },
                                new PathStep { Address = "0x7f3a2c01d2e8", Type = "Shop.CacheEntry", Field = null },
                            ],
                            OmittedAfter = null,
                            Signature = "05a8be1074ad9528",
                            Thread = null,
                            StackSlots = null,
                            StackSlotsNote = null,
                            UnreportedFrames = null,
                        },
                        new RootPath
                        {
                            Root = new PathRoot { Kind = RootKind.Stack, Name = "stack of thread 4" },
                            Length = 1,
                            Steps = [new PathStep { Address = "0x7f3a2c01d2e8", Type = "Shop.CacheEntry", Field = null }],
                            OmittedAfter = null,
                            Signature = "9c696bb08c07918e",
                            Thread = new ThreadRef { ManagedThreadId = 4, OSThreadId = 0x6d5 },
                            StackSlots =
                            [
                                new StackRootSlot
                                {
                                    FrameIndex = 4,
                                    Frame = "Shop.Ledger.Transfer",
                                    Method = new MethodRef { Name = "Shop.Ledger.Transfer", Signature = "Shop.Ledger.Transfer(Shop.Account, Shop.Account)", Module = "Shop.dll", MetadataToken = "0x06000012", MethodDesc = "0x7f2baa738bd0" },
                                    StackPointer = "0x7f1eee119b10",
                                    InstructionPointer = "0x7f2baa0b4492",
                                    Root = new StackRoot("0x7f1eee119b80", "rbp-0x30", new ObjectRef { Address = "0x7f3a2c01d2e8", Type = "Shop.CacheEntry" }, Interior: false, Pinned: false, InteriorAddress: null),
                                    RootsNote = null,
                                    Length = 1,
                                },
                            ],
                            StackSlotsNote = null,
                            UnreportedFrames = [],
                        },
                    ],
                    Redactions = redactor.Redactions,
                    Next = [Next("find_roots", "More roots follow.", ("address", "0x7f3a2c01d2e8"), ("cursor", "c2"), ("maxItems", 1), ("maxSteps", 30))],
                },
                McpJsonContext.Default.RootPathView),
            "mcp-referrer-view" => Serialize(
                new ReferrerView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Target = new HeapObject("0x7f3a2c01d2e8", "System.String", 42, ObjectGeneration.Gen0),
                    Live = true,
                    UnscannedThreadStacks = 0,
                    Roots = [new PathRoot { Kind = RootKind.Stack, Name = "local in thread 1" }],
                    Total = 3,
                    ByType = [new ReferrerTypeCount("Shop.Sessions.SessionState", 2), new ReferrerTypeCount("System.Collections.Generic.Dictionary<System.String, Shop.Sessions.SessionState>+Entry[]", 1)],
                    Type = null,
                    Page = new Page { Total = 3, Truncated = true, NextCursor = "c2" },
                    Referrers =
                    [
                        new Referrer { Address = "0x7f3a2c01d310", Type = "Shop.Sessions.SessionState", Size = 32, Generation = ObjectGeneration.Gen0, Kind = ReferenceKind.Field, Field = "Id", Index = null, Slots = 1 },
                        new Referrer { Address = "0x7f3a2c01d348", Type = "Shop.Sessions.SessionState", Size = 32, Generation = ObjectGeneration.Gen0, Kind = ReferenceKind.Field, Field = "Owner.Name", Index = null, Slots = 2 },
                    ],
                    Redactions = redactor.Redactions,
                    Next = [Next("find_referrers", "More referrers follow.", ("address", "0x7f3a2c01d2e8"), ("cursor", "c2"), ("maxItems", 2))],
                },
                McpJsonContext.Default.ReferrerView),
            "mcp-memory-view" => Serialize(
                new MemoryView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = AnalysisStatus.Complete,
                    ReasonCode = null,
                    Note = null,
                    Source = MemoryMapKind.MinidumpMemoryInfo,
                    Totals = new MemoryTotals { CommittedBytes = 515_899_392, PrivateBytes = 411_041_792, ReservedBytes = 2_147_483_648, ResidentBytes = 398_458_880 },
                    ProcessCounters = new ProcessMemoryCounters(PrivateBytes: 423_624_704, WorkingSetBytes: 398_458_880, VirtualBytes: 2_663_383_040),
                    Categories =
                    [
                        Category(MemoryCategory.ManagedHeap, 314_572_800, freeBytes: 15_728_640, children:
                        [
                            Category(MemoryCategory.Gen2, 209_715_200, freeBytes: 10_485_760),
                            Category(MemoryCategory.LargeObjectHeap, 67_108_864, freeBytes: 4_194_304),
                            Category(MemoryCategory.Gen0, 25_165_824, freeBytes: 1_048_576),
                            Category(MemoryCategory.CommittedUnused, 8_388_608),
                            Category(MemoryCategory.Bookkeeping, 2_097_152),
                            Category(MemoryCategory.Gen1, 1_048_576, freeBytes: 0),
                            Category(MemoryCategory.Handles, 1_048_576),
                            Category(MemoryCategory.PinnedObjectHeap, 0, freeBytes: 0),
                            Category(MemoryCategory.FrozenObjects, 0, freeBytes: 0),
                            Category(MemoryCategory.FreeRegions, 0),
                        ]),
                        Category(MemoryCategory.Images, 104_857_600, children:
                        [
                            Category(MemoryCategory.NativeImages, 62_914_560, count: 48),
                            Category(MemoryCategory.ManagedImages, 41_943_040, count: 96),
                        ]),
                        Category(MemoryCategory.NativeUnclaimed, 52_428_800) with { WrittenBytes = 20_971_520, MissingBytes = 0 },
                        Category(MemoryCategory.Runtime, 31_457_280, children:
                        [
                            Category(MemoryCategory.LoaderHeaps, 16_777_216),
                            Category(MemoryCategory.Code, 10_485_760),
                            Category(MemoryCategory.Stubs, 4_194_304),
                            Category(MemoryCategory.OtherRuntimeHeaps, 0),
                        ]),
                        Category(MemoryCategory.Stacks, 12_582_912, count: 24),
                        Category(MemoryCategory.MappedFiles, 0),
                    ],
                    NativeShare = new NativeShare { NativeBytes = 52_428_800, PrivateBytes = 411_041_792, Percent = 12 },
                    Redactions = redactor.Redactions,
                    Next = [Next("get_retained", "The managed heap holds the most memory; list who keeps its objects alive.")],
                },
                McpJsonContext.Default.MemoryView),
            "mcp-retained-view" => Serialize(
                new RetainedView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Heap = new RetainedHeap(LiveObjects: 1_200_000, LiveBytes: 96_000_000, RootCount: 3_150, SharedBytes: 2_400_000),
                    SignatureVersion = "dumpminer-owner-1",
                    Page = new Page { Total = 12, Truncated = true, NextCursor = "c2" },
                    Owners =
                    [
                        new RetainedOwner(
                            "05a8be1074ad9528",
                            null,
                            new OwnerRoot(RootKind.StaticField, "Shop.Cache.Entries"),
                            [new OwnerStep("System.Collections.Generic.Dictionary<System.String, Shop.CacheEntry>", null)],
                            RetainedBytes: 64_000_000,
                            ShallowBytes: 4_200_000,
                            ObjectCount: 52_000),
                    ],
                    Roots = null,
                    Redactions = redactor.Redactions,
                    Next =
                    [
                        Next("get_retained", "More owners follow.", ("list", "owners"), ("cursor", "c2"), ("maxItems", 1), ("minBytes", 1_048_576)),
                        Next("what_if", "Measure what the largest owner on this page would free, and who would keep the rest alive.", ("cuts", new JsonArray("owner:05a8be1074ad9528"))),
                    ],
                },
                McpJsonContext.Default.RetainedView),
            "mcp-whatif-view" => Serialize(
                new WhatIfView
                {
                    SchemaVersion = report.SchemaVersion,
                    Handle = Handle,
                    Status = report.Status,
                    ReasonCode = null,
                    Cuts = [new WhatIfCut("owner:05a8be1074ad9528", 1)],
                    Before = new HeapTotals(LiveObjects: 1_200_000, LiveBytes: 96_000_000),
                    After = new HeapTotals(LiveObjects: 1_148_000, LiveBytes: 32_000_000),
                    Freed = new FreedObjects(52_000, 64_000_000, new FreedTypes(3, 0, true, [new FreedType("System.Byte[]", 1_998, 61_000_000), new FreedType("Shop.CacheEntry", 50_000, 2_400_000)])),
                    Owners = new RetainedOwners("dumpminer-owner-1", 1, 0, false,
                    [
                        new RetainedOwner(
                            "1b7c0e5f2a9d4c61",
                            null,
                            new OwnerRoot(RootKind.Stack, null),
                            [new OwnerStep("Shop.Worker", null)],
                            RetainedBytes: 2_000_000,
                            ShallowBytes: 2_000_000,
                            ObjectCount: 900),
                    ]),
                    Redactions = redactor.Redactions,
                    Next = [],
                },
                McpJsonContext.Default.WhatIfView),
            "mcp-diff-view" => Serialize(
                new DiffView
                {
                    SchemaVersion = report.SchemaVersion,
                    Status = DiffStatus.Complete,
                    Verdict = new DiffVerdict
                    {
                        Kind = DiffVerdictKind.Growth,
                        Text = "The static field Shop.Cache.Entries kept more and more objects alive over the 3 dumps compared: 3.8 MiB and 2,000 objects more. 1 type grew; the most, Shop.CacheEntry, by 3.8 MiB and 2,000 objects. The chain, each holding the next: System.Collections.Generic.List<Shop.CacheEntry>.",
                        ExactText = "The static field Shop.Cache.Entries kept more and more objects alive over the 3 dumps compared: 4,000,000 bytes and 2,000 objects more. 1 type grew; the most, Shop.CacheEntry, by 4,000,000 bytes and 2,000 objects. The chain, each holding the next: System.Collections.Generic.List<Shop.CacheEntry>.",
                    },
                    SameProcess = true,
                    Thresholds = new DiffThresholds { MinBytes = DiffOptions.DefaultMinBytes, MinCount = DiffOptions.DefaultMinCount },
                    Dumps =
                    [
                        .. new (long Objects, long Bytes)[] { (1_100_000, 90_000_000), (1_150_000, 93_000_000), (1_200_000, 96_000_000) }.Select((heap, i) => new DiffDumpView
                        {
                            Handle = $"{Handle[..^1]}{i + 1}",
                            ProcessId = 4242,
                            Compared = true,
                            LiveObjects = heap.Objects,
                            LiveBytes = heap.Bytes,
                            UnscannedStacks = 0,
                            ReasonCode = null,
                            Note = null,
                        }),
                    ],
                    SignatureVersion = "dumpminer-owner-1",
                    Page = new Page { Total = 1, Truncated = false },
                    Types = null,
                    Owners =
                    [
                        new OwnerChange
                        {
                            Signature = "05a8be1074ad9528",
                            Parent = null,
                            Root = new OwnerRoot(RootKind.StaticField, "Shop.Cache.Entries"),
                            Steps = [new OwnerStep("System.Collections.Generic.List<Shop.CacheEntry>", null)],
                            Counts = [1_000, 2_000, 3_000],
                            Bytes = [2_000_000, 4_000_000, 6_000_000],
                            CountDelta = 2_000,
                            BytesDelta = 4_000_000,
                            BytesTrend = Trend.Grew,
                            CountTrend = Trend.Grew,
                            Growing = true,
                        },
                    ],
                    Redactions = redactor.Redactions,
                    Next =
                    [
                        Next("what_if", "Measure what letting go of the first growing owner on this page would free in the last dump.", ("handle", $"{Handle[..^1]}3"), ("cuts", new JsonArray("owner:05a8be1074ad9528"))),
                    ],
                },
                McpJsonContext.Default.DiffView),
            "mcp-reproduction" => Serialize(Reproduction(CliGolden<ReproduceReport>("reproduce-report"), redactor), McpJsonContext.Default.ReproductionView),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No sample for this schema."),
        };
        return redactor.Finish(result);
    }

    private static JsonNode Serialize<T>(T document, JsonTypeInfo<T> type) => JsonSerializer.SerializeToNode(document, type)!;

    private static ReproductionView Reproduction(ReproduceReport report, McpRedactor redactor) => new()
    {
        SchemaVersion = report.SchemaVersion,
        Handle = Handle,
        Status = report.Status,
        ReasonCode = report.ReasonCode,
        Reproduced = report.Reproduced,
        FixConfirmed = report.FixConfirmed,
        Thread = report.Thread,
        Exception = redactor.Exception(report.Exception),
        Frames = [.. report.Frames.Select(redactor.Reproduced)],
        Program = [.. report.Program.Select(redactor.Assembly)],
        Runtimes = report.Runtimes,
        Sandbox = report.Sandbox,
        Notes = [.. report.Notes.Select(redactor.ProgramText)],
        Redactions = redactor.Redactions,
        Next = [Next("decompile", "Read the code of the innermost frame that threw the exception again.", ("target", report.Frames[0].Method.MethodDesc))],
    };

    private static MemoryCategoryNode Category(MemoryCategory category, ulong bytes, int? count = null, ulong? freeBytes = null, IReadOnlyList<MemoryCategoryNode>? children = null) =>
        new() { Category = category, Bytes = bytes, Count = count, FreeBytes = freeBytes, WrittenBytes = null, MissingBytes = null, Children = children ?? [] };

    private static ArrayElement Byte(int index, string value) =>
        new() { Index = index, Kind = ObjectValueKind.Value, Value = value, EnumMember = null, Address = null, ObjectType = null, Fields = null, StructNote = null };

    private static NextCall Next(string tool, string reason, params (string Name, JsonNode? Value)[] arguments)
    {
        var values = new JsonObject { ["handle"] = Handle };
        foreach ((string name, JsonNode? value) in arguments)
        {
            values[name] = value;
        }

        return new NextCall { Tool = tool, Arguments = values, Reason = reason };
    }

    private static string Kind(Evidence evidence) =>
        JsonSerializer.SerializeToNode(evidence, AnalysisJsonContext.Default.Evidence)!["kind"]!.GetValue<string>();

    private static JsonTypeInfo TypeInfo(string name, JsonSerializerOptions options) =>
        options.GetTypeInfo(McpSchemas.All.Single(s => s.Name == name).Root);

    // As the server writes results, with LF line endings on every platform.
    private static string Indented(JsonNode node)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            node.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    private static string VersionOf(string path) => path.Split('/')[^2];

    private static int Major(string version) => Version.Parse(version).Major;
}
