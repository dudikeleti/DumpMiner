// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Mcp;
using DumpMiner.Privacy;

namespace DumpMiner.Tests.Mcp;

/// <summary>
/// Every tool on every corpus dump through a real server, as an agent calls them: results are what the published
/// schemas describe (CI validates the samples), the analysis is the CLI's after redaction, and no path leaves.
/// </summary>
public sealed class CorpusToolTests(McpServerFixture fixture) : IClassFixture<McpServerFixture>
{
    public const string CorpusVariable = "DUMPMINER_CORPUS";
    public const string SampleVariable = "DUMPMINER_SAMPLE_OUTPUT";

    public static TheoryData<string> Cases()
    {
        var data = new TheoryData<string>();
        foreach (string dump in CorpusDumps())
        {
            data.Add(Path.GetFileName(Path.GetDirectoryName(dump))!);
        }

        if (data.Count == 0)
        {
            data.Add("(no corpus)");
        }

        return data;
    }

    /// <summary>The main dump of every case of the corpus in <see cref="CorpusVariable"/>.</summary>
    public static IEnumerable<string> CorpusDumps() =>
        Environment.GetEnvironmentVariable(CorpusVariable) is { Length: > 0 } root
            ? Directory.EnumerateFiles(root, "dump.dmp", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            : [];

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Every_tool_works_and_matches_the_cli(string id)
    {
        string dump = CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == id) ?? throw SkipNoCorpus();
        McpServerProcess server = fixture.Server;
        var results = new List<(string Schema, string Text)>();

        async Task<JsonElement> Call(string tool, string schema, object arguments)
        {
            var result = await server.CallAsync(tool, arguments);
            string text = McpServerProcess.TextOf(result);
            Assert.False(result.IsError == true, $"{tool} failed on {id}: {text}");
            results.Add((schema, text));
            return result.StructuredContent!.Value;
        }

        JsonElement opened = await Call("open_dump", McpSchemas.OpenedDump.Name, new { path = dump });
        string handle = opened.GetProperty("handle").GetString()!;
        Assert.Equal("dump.dmp", opened.GetProperty("dump").GetProperty("path").GetString());

        JsonElement overview = await Call("analyze_dump", McpSchemas.AnalysisOverview.Name, new { handle });
        AssertSameAnalysisAsCli(dump, overview);
        string[] nextTools = [.. overview.GetProperty("next").EnumerateArray().Select(n => n.GetProperty("tool").GetString()!)];
        Assert.Equal(overview.GetProperty("verdict").GetProperty("findingIds").GetArrayLength() > 0 ? "get_finding" : "list_threads", nextTools.Distinct().Single());

        foreach (JsonElement finding in overview.GetProperty("findings").EnumerateArray())
        {
            JsonElement detail = await Call("get_finding", McpSchemas.FindingDetail.Name, new { handle, findingId = finding.GetProperty("id").GetString() });
            Assert.True(JsonElement.DeepEquals(finding, detail.GetProperty("finding")));
        }

        string[] evidenceIds = [.. overview.GetProperty("evidence").EnumerateObject().Select(p => p.Name)];
        var objects = new List<string>();
        var pathEnds = new List<string>();
        foreach (string[] chunk in evidenceIds.Chunk(50))
        {
            JsonElement evidence = await Call("get_evidence", McpSchemas.EvidenceList.Name, new { handle, evidenceIds = chunk });
            Assert.Equal(chunk, evidence.GetProperty("evidence").EnumerateObject().Select(p => p.Name));
            Assert.All(evidence.GetProperty("evidence").EnumerateObject(), item => AssertExceptionMessagesWithheld(item.Value));
            JsonElement[] objectPaths = [.. evidence.GetProperty("evidence").EnumerateObject().Select(item => item.Value).Where(item => item.GetProperty("kind").GetString() == "object-path")];
            objects.AddRange(objectPaths.SelectMany(path => path.GetProperty("steps").EnumerateArray().Select(step => step.GetProperty("address").GetString()!)));
            pathEnds.AddRange(objectPaths.Select(path => path.GetProperty("steps")[path.GetProperty("steps").GetArrayLength() - 1].GetProperty("address").GetString()!));
        }

        int modules = 0;
        string? cursor = null;
        int total;
        do
        {
            JsonElement page = await Call("list_modules", McpSchemas.ModuleList.Name, cursor is null ? new { handle, maxItems = 100 } : new { handle, maxItems = 100, cursor });
            modules += page.GetProperty("modules").GetArrayLength();
            total = page.GetProperty("page").GetProperty("total").GetInt32();
            cursor = page.GetProperty("page").GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);
        Assert.Equal(total, modules);

        // Two groups a page, so that most dumps take more than one.
        var groups = new JsonArray();
        cursor = null;
        JsonElement threads;
        do
        {
            threads = await Call("list_threads", McpSchemas.ThreadList.Name, cursor is null ? new { handle, maxItems = 2, maxFrames = Limits.MaxFrames } : new { handle, maxItems = 2, maxFrames = Limits.MaxFrames, cursor });
            foreach (JsonElement group in threads.GetProperty("groups").EnumerateArray())
            {
                groups.Add(JsonNode.Parse(group.GetRawText()));
            }

            cursor = threads.GetProperty("page").GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);
        AssertSameThreadsAsCli(dump, threads, groups);

        var types = new List<LiveType>();
        cursor = null;
        JsonElement typePage;
        do
        {
            typePage = await Call("list_types", McpSchemas.TypeList.Name, cursor is null ? new { handle, maxItems = Limits.MaxItems } : new { handle, maxItems = Limits.MaxItems, cursor });
            types.AddRange(typePage.GetProperty("types").Deserialize(McpJsonContext.Default.IReadOnlyListLiveType)!);
            cursor = typePage.GetProperty("page").GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);
        AssertSameTypesAsCli(dump, typePage, types);

        // The objects on the paths the analysis cites, an array's elements two pages of 50 at most.
        foreach (string address in objects.Distinct().Take(10))
        {
            var elements = new List<ArrayElement>();
            JsonElement view = default;
            cursor = null;
            for (int page = 0; page < 2 && (page == 0 || cursor is not null); page++)
            {
                view = await Call("get_object", McpSchemas.ObjectView.Name, cursor is null ? new { handle, address, maxItems = 50 } : new { handle, address, maxItems = 50, cursor });
                if (view.GetProperty("elements").ValueKind == JsonValueKind.Object)
                {
                    elements.AddRange(view.GetProperty("elements").GetProperty("items").Deserialize(AnalysisJsonContext.Default.IReadOnlyListArrayElement)!);
                    cursor = view.GetProperty("page").GetProperty("nextCursor").GetString();
                }
            }

            AssertSameObjectAsCli(dump, address, view, elements);
        }

        // What keeps the objects at the end of the first cited paths alive, one root a page, so that most take pages.
        foreach (string address in pathEnds.Distinct().Take(2))
        {
            var found = new List<RootPath>();
            JsonElement rootPage;
            cursor = null;
            do
            {
                rootPage = await Call("find_roots", McpSchemas.RootPathView.Name, cursor is null ? new { handle, address, maxItems = 1 } : new { handle, address, maxItems = 1, cursor });
                found.AddRange(rootPage.GetProperty("roots").Deserialize(AnalysisJsonContext.Default.IReadOnlyListRootPath)!);
                cursor = rootPage.GetProperty("page").GetProperty("nextCursor").GetString();
                if (found.Count == 1 && cursor is not null)
                {
                    // A cursor only continues the query it came from, and the chains' length is part of it.
                    Assert.Equal("invalid-arguments", await server.CallFailingAsync("find_roots", new { handle, address, maxItems = 1, maxSteps = 5, cursor }));
                }
            }
            while (cursor is not null);
            AssertSameRootsAsCli(dump, address, rootPage, found);
        }

        await Call("list_rules", PublishedSchema.RuleCatalog.Name, new { });
        await Call("close_dump", McpSchemas.ClosedDump.Name, new { handle });
        Assert.Equal("unknown-handle", await server.CallFailingAsync("analyze_dump", new { handle }));

        string corpus = Path.GetDirectoryName(Path.GetDirectoryName(dump))!;
        foreach ((string schema, string text) in results)
        {
            Assert.False(Redaction.HasPath(text), $"A {schema} result on {id} holds a path: {text}");
            Assert.DoesNotContain(corpus, text, StringComparison.OrdinalIgnoreCase);
        }

        SaveSamples(id, results);
    }

    // The MCP analysis must be the CLI's: same Core call, same report, only redacted.
    private static void AssertSameAnalysisAsCli(string dump, JsonElement overview)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["analyze", dump, "--json"], output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error.ToString());
        AnalysisReport report = JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.AnalysisReport)!;

        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: false);
        JsonNode expected = redactor.Finish(new JsonObject
        {
            ["status"] = JsonSerializer.SerializeToNode(report.Status, AnalysisJsonContext.Default.AnalysisStatus),
            ["verdict"] = JsonSerializer.SerializeToNode(report.Verdict, AnalysisJsonContext.Default.Verdict),
            ["findings"] = JsonSerializer.SerializeToNode(report.Findings, AnalysisJsonContext.Default.IReadOnlyListFinding),
            ["links"] = JsonSerializer.SerializeToNode(report.Links, AnalysisJsonContext.Default.IReadOnlyListCausalLink),
            ["rules"] = JsonSerializer.SerializeToNode<IReadOnlyList<RuleRun>>([.. report.Rules.Select(redactor.Rule)], AnalysisJsonContext.Default.IReadOnlyListRuleRun),
        });
        var actual = new JsonObject();
        foreach (string name in (string[])["status", "verdict", "findings", "links", "rules"])
        {
            actual[name] = JsonNode.Parse(overview.GetProperty(name).GetRawText());
        }

        Assert.Equal(expected.ToJsonString(), actual.ToJsonString());
        Assert.Equal(report.Evidence.Keys, overview.GetProperty("evidence").EnumerateObject().Select(p => p.Name));
    }

    // list_threads pages the report of the CLI's threads command, redacted as evidence is.
    private static void AssertSameThreadsAsCli(string dump, JsonElement lastPage, JsonArray groups)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["threads", dump, "--json"], output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error.ToString());
        ThreadReport report = JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.ThreadReport)!;

        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: false);
        IReadOnlyList<ThreadGroupEvidence> redacted = [.. report.Groups.Select(g => (ThreadGroupEvidence)redactor.Evidence(g, Limits.MaxFrames))];
        JsonNode expected = redactor.Finish(JsonSerializer.SerializeToNode(redacted, McpJsonContext.Default.IReadOnlyListThreadGroupEvidence)!);

        Assert.Equal(expected.ToJsonString(), groups.ToJsonString());
        Assert.Equal(report.Threads, lastPage.GetProperty("threads").GetInt32());
        Assert.Equal(report.Groups.Count, lastPage.GetProperty("page").GetProperty("total").GetInt32());
        Assert.Equal(JsonSerializer.Serialize(report.Status, AnalysisJsonContext.Default.AnalysisStatus), lastPage.GetProperty("status").GetRawText());
    }

    // list_types pages the census of the CLI's types command; type names are sent as the dump names them.
    private static void AssertSameTypesAsCli(string dump, JsonElement lastPage, List<LiveType> types)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["types", dump, "--json", "--top", "0"], output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error.ToString());
        TypeReport report = JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.TypeReport)!;

        Assert.Equal(report.Types?.Items ?? [], types);
        Assert.Equal(report.Heap, lastPage.GetProperty("heap").Deserialize(AnalysisJsonContext.Default.LiveHeapTotals));
        Assert.Equal(JsonSerializer.Serialize(report.Status, AnalysisJsonContext.Default.AnalysisStatus), lastPage.GetProperty("status").GetRawText());
    }

    // find_roots finds what the CLI's roots command finds, page by page.
    private static void AssertSameRootsAsCli(string dump, string address, JsonElement lastPage, List<RootPath> paths)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["roots", dump, address, "--json", "--max-paths", "0"], output, error, TestContext.Current.CancellationToken);
        Assert.Equal(CliApp.Success, exitCode);
        RootPathReport report = JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.RootPathReport)!;

        Assert.Equal(report.Target, lastPage.GetProperty("target").Deserialize(AnalysisJsonContext.Default.HeapObject));
        Assert.Equal((report.Live, report.UnscannedThreadStacks), (lastPage.GetProperty("live").GetBoolean(), lastPage.GetProperty("unscannedThreadStacks").GetInt32()));
        Assert.Equal(report.Roots!.Total, lastPage.GetProperty("page").GetProperty("total").GetInt32());
        Assert.Equal(
            JsonSerializer.Serialize(report.Roots.Items, AnalysisJsonContext.Default.IReadOnlyListRootPath),
            JsonSerializer.Serialize<IReadOnlyList<RootPath>>(paths, AnalysisJsonContext.Default.IReadOnlyListRootPath));
    }

    // get_object reads what the CLI's object command reads; string text and the elements of arrays of primitives are withheld.
    private static void AssertSameObjectAsCli(string dump, string address, JsonElement lastPage, List<ArrayElement> elements)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["object", dump, address, "--json", "--max-elements", "100"], output, error, TestContext.Current.CancellationToken);
        Assert.Equal(CliApp.Success, exitCode);
        ObjectReport report = JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.ObjectReport)!;
        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: false);

        Assert.Equal(report.Target, lastPage.GetProperty("target").Deserialize(AnalysisJsonContext.Default.HeapObject));
        Assert.Equal(
            JsonSerializer.Serialize(report.Fields, AnalysisJsonContext.Default.IReadOnlyListObjectField),
            JsonSerializer.Serialize(lastPage.GetProperty("fields").Deserialize(AnalysisJsonContext.Default.IReadOnlyListObjectField), AnalysisJsonContext.Default.IReadOnlyListObjectField));
        Assert.Equal(
            JsonSerializer.Serialize(redactor.Elements(report.Elements)?.Items ?? [], AnalysisJsonContext.Default.IReadOnlyListArrayElement),
            JsonSerializer.Serialize<IReadOnlyList<ArrayElement>>(elements, AnalysisJsonContext.Default.IReadOnlyListArrayElement));
        Assert.Equal(redactor.Text(report.Text), lastPage.GetProperty("text").Deserialize(AnalysisJsonContext.Default.StringText));
        Assert.Equal(redactor.Redactions.ObjectContents, lastPage.GetProperty("redactions").GetProperty("objectContents").GetInt32());
    }

    // Exception messages are free text the dumped program wrote; the server withholds them by default.
    private static void AssertExceptionMessagesWithheld(JsonElement evidence)
    {
        JsonElement exception = evidence.TryGetProperty("exception", out JsonElement value) ? value : default;
        while (exception.ValueKind == JsonValueKind.Object)
        {
            Assert.Equal(JsonValueKind.Null, exception.GetProperty("message").ValueKind);
            exception = exception.TryGetProperty("innerException", out value) ? value : default;
        }
    }

    private static void SaveSamples(string id, List<(string Schema, string Text)> results)
    {
        if (Environment.GetEnvironmentVariable(SampleVariable) is not { Length: > 0 } root)
        {
            return;
        }

        foreach (var (group, index) in results.GroupBy(r => r.Schema).SelectMany(g => g.Select((r, i) => (r, i))))
        {
            string folder = Path.Combine(root, "mcp", group.Schema);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, $"{id}.{index}.json"), group.Text[(DumpMinerTools.Preamble.Length + 1)..]);
        }
    }

    internal static Exception SkipNoCorpus() => Xunit.Sdk.SkipException.ForSkip($"Set {CorpusVariable} to a generated corpus to run this test.");
}

/// <summary>One server for every corpus case, as one agent session would use it.</summary>
public sealed class McpServerFixture : IAsyncLifetime
{
    public McpServerProcess Server { get; private set; } = null!;

    public async ValueTask InitializeAsync() => Server = await DumpMinerProcess.StartServerAsync();

    public ValueTask DisposeAsync() => Server.DisposeAsync();
}
