// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Diff;
using DumpMiner.Mcp;

namespace DumpMiner.Tests.Mcp;

/// <summary>
/// <c>diff_dumps</c> on every series of the corpus through a real server, as an agent pages it: what the CLI's diff
/// compares, and hints that lead to a cut of the growing owner.
/// </summary>
public sealed class DiffToolTests(McpServerFixture fixture) : IClassFixture<McpServerFixture>
{
    public static TheoryData<string> Series()
    {
        var data = new TheoryData<string>();
        foreach (string folder in SeriesFolders())
        {
            data.Add(Path.GetFileName(folder));
        }

        if (data.Count == 0)
        {
            data.Add("(no corpus)");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Series))]
    public async Task Diff_dumps_pages_what_the_cli_compares(string id)
    {
        string folder = SeriesFolders().SingleOrDefault(f => Path.GetFileName(f) == id) ?? throw CorpusToolTests.SkipNoCorpus();
        string[] steps = Steps(folder);
        McpServerProcess server = fixture.Server;
        string[] handles = await OpenAsync(steps);
        try
        {
            // Small pages, so that most series take several, each asked for as the hint of the page before says.
            (JsonElement[] typePages, List<TypeChange> types) = await PagesAsync(handles, "types", 2, Types);
            (JsonElement[] ownerPages, List<OwnerChange> owners) = await PagesAsync(handles, "owners", 3, Owners);
            JsonElement firstTypes = typePages[0];
            JsonElement firstOwners = ownerPages[0];
            if (firstTypes.GetProperty("page").GetProperty("nextCursor").GetString() is { } next)
            {
                // A cursor only continues the query it came from: the list and the dumps are part of it.
                Assert.Equal("invalid-arguments", await server.CallFailingAsync("diff_dumps", new { handles, list = "owners", maxItems = 2, cursor = next }));
                Assert.Equal("invalid-arguments", await server.CallFailingAsync("diff_dumps", new { handles = handles[..2], list = "types", maxItems = 2, cursor = next }));
            }

            DiffReport report = CliDiff(steps);
            OwnerChanges ownerChanges = report.Owners ?? throw new Xunit.Sdk.XunitException($"The CLI measured no owners of {id}.");
            Assert.Equal(Serialize(report.Types.Items), Serialize(types));
            Assert.Equal(Serialize(ownerChanges.Items), Serialize(owners));
            Assert.Equal(report.Types.Total, firstTypes.GetProperty("page").GetProperty("total").GetInt32());
            Assert.Equal(ownerChanges.Total, firstOwners.GetProperty("page").GetProperty("total").GetInt32());
            foreach (JsonElement page in typePages)
            {
                Assert.True(IsNull(page, "owners") && IsNull(page, "signatureVersion"), "A page of types lists owners.");
            }

            foreach (JsonElement page in ownerPages)
            {
                Assert.True(IsNull(page, "types"), "A page of owners lists types.");
                Assert.Equal(ownerChanges.SignatureVersion, page.GetProperty("signatureVersion").GetString());
            }

            foreach (JsonElement page in typePages.Concat(ownerPages))
            {
                Assert.Equal(
                    (report.SchemaVersion, report.Status, report.SameProcess, report.Verdict, report.Thresholds),
                    (page.GetProperty("schemaVersion").GetString(), page.GetProperty("status").Deserialize(AnalysisJsonContext.Default.DiffStatus), page.GetProperty("sameProcess").Deserialize<bool?>(), page.GetProperty("verdict").Deserialize(AnalysisJsonContext.Default.DiffVerdict), page.GetProperty("thresholds").Deserialize(AnalysisJsonContext.Default.DiffThresholds)));
            }

            Assert.Equal(
                report.Dumps.Select((d, i) => (handles[i], d.ProcessId, d.Compared, d.LiveObjects, d.LiveBytes, d.UnscannedStacks, d.ReasonCode, d.Note)),
                firstTypes.GetProperty("dumps").EnumerateArray().Select(d => (
                    d.GetProperty("handle").GetString()!,
                    d.GetProperty("processId").Deserialize<int?>(),
                    d.GetProperty("compared").GetBoolean(),
                    d.GetProperty("liveObjects").Deserialize<long?>(),
                    d.GetProperty("liveBytes").Deserialize<long?>(),
                    d.GetProperty("unscannedStacks").Deserialize<int?>(),
                    d.GetProperty("reasonCode").Deserialize(AnalysisJsonContext.Default.NullableNotComparedReason),
                    d.GetProperty("note").GetString())));

            // A growing owner leads from the types to the owners, and from the owners to a cut in the last dump.
            bool ownerGrows = ownerChanges.Items is [{ Growing: true }, ..];
            JsonObject? listOwners = Hints(firstTypes).SingleOrDefault(h => h.Tool == "diff_dumps" && h.Arguments["list"]?.GetValue<string>() == "owners").Arguments;
            Assert.Equal(ownerGrows, listOwners is not null);
            if (listOwners is not null)
            {
                Assert.Equal(Serialize([.. owners.Take(2)]), Serialize(Owners(await server.CallOkAsync("diff_dumps", listOwners))));
            }

            JsonObject? cut = Hints(firstOwners).SingleOrDefault(h => h.Tool == "what_if").Arguments;
            Assert.Equal(ownerGrows, cut is not null);
            if (cut is not null)
            {
                Assert.Equal(handles[^1], cut["handle"]!.GetValue<string>());
                Assert.Equal($"owner:{ownerChanges.Items.First(o => o.Growing).Signature}", Assert.Single(cut["cuts"]!.AsArray())!.GetValue<string>());
                JsonElement whatIf = await server.CallOkAsync("what_if", cut);
                Assert.True(whatIf.GetProperty("freed").GetProperty("bytes").GetInt64() > 0, $"Cutting the growing owner of {id} frees nothing.");
            }
        }
        finally
        {
            await CloseAsync(handles);
        }
    }

    /// <summary>Thresholds other than the defaults, and owners left out, compare what the CLI's flags do.</summary>
    [Fact]
    public async Task Thresholds_and_types_alone_match_the_cli()
    {
        string folder = SeriesFolders().FirstOrDefault(f => Path.GetFileName(f).StartsWith("static-collection-growth.", StringComparison.Ordinal)) ?? throw CorpusToolTests.SkipNoCorpus();
        string[] steps = Steps(folder);
        string[] handles = await OpenAsync(steps);
        try
        {
            JsonElement diff = await fixture.Server.CallOkAsync("diff_dumps", new { handles, owners = false, minBytes = 64 * 1024, minCount = 100, maxItems = Limits.MaxItems });

            DiffReport report = CliDiff([.. steps, "--min-bytes", "65536", "--min-count", "100", "--no-owners"]);
            Assert.Null(report.Owners);
            Assert.Equal((DiffVerdictKind.Growth, new DiffThresholds { MinBytes = 64 * 1024, MinCount = 100 }), (report.Verdict.Kind, report.Thresholds));
            Assert.True(report.Types.Total <= Limits.MaxItems, "One page no longer holds every changed type.");
            Assert.Equal(Serialize(report.Types.Items), Serialize(Types(diff)));
            Assert.Equal((report.Verdict, report.Thresholds), (diff.GetProperty("verdict").Deserialize(AnalysisJsonContext.Default.DiffVerdict), diff.GetProperty("thresholds").Deserialize(AnalysisJsonContext.Default.DiffThresholds)));

            // Owners that were not measured cannot be listed, so nothing points to them.
            Assert.DoesNotContain(Hints(diff), h => h.Tool is "diff_dumps" or "what_if");
        }
        finally
        {
            await CloseAsync(handles);
        }
    }

    /// <summary>A dump compared with itself: nothing changed, so nothing grew.</summary>
    [Fact]
    public async Task A_dump_compared_with_itself_shows_no_change()
    {
        string step = SeriesFolders().Select(f => Steps(f)[0]).FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        string[] handles = await OpenAsync([step]);
        try
        {
            JsonElement diff = await fixture.Server.CallOkAsync("diff_dumps", new { handles = (string[])[handles[0], handles[0]] });
            Assert.Equal(("complete", "no-growth"), (diff.GetProperty("status").GetString(), diff.GetProperty("verdict").GetProperty("kind").GetString()));

            // Null where the dump does not record its process, as macOS cores do not.
            Assert.NotEqual(false, diff.GetProperty("sameProcess").Deserialize<bool?>());
            Assert.Equal(0, diff.GetProperty("page").GetProperty("total").GetInt32());
            Assert.Empty(diff.GetProperty("types").EnumerateArray());
            Assert.Empty(diff.GetProperty("next").EnumerateArray());
        }
        finally
        {
            await CloseAsync(handles);
        }
    }

    /// <summary>A minidump holds no whole heap: it is not compared, and one dump left cannot show growth.</summary>
    [Fact]
    public async Task A_minidump_is_not_compared()
    {
        string mini = CorpusToolTests.CorpusDumps().Select(d => Path.Combine(Path.GetDirectoryName(d)!, "dump.mini.dmp")).FirstOrDefault(File.Exists) ?? throw CorpusToolTests.SkipNoCorpus();
        string[] handles = await OpenAsync([mini, Path.Combine(Path.GetDirectoryName(mini)!, "dump.dmp")]);
        try
        {
            JsonElement diff = await fixture.Server.CallOkAsync("diff_dumps", new { handles });
            Assert.Equal(("partial", "inconclusive"), (diff.GetProperty("status").GetString(), diff.GetProperty("verdict").GetProperty("kind").GetString()));
            JsonElement[] dumps = [.. diff.GetProperty("dumps").EnumerateArray()];
            Assert.Equal((false, "heap-not-in-dump"), (dumps[0].GetProperty("compared").GetBoolean(), dumps[0].GetProperty("reasonCode").GetString()));
            Assert.Equal((true, JsonValueKind.Null), (dumps[1].GetProperty("compared").GetBoolean(), dumps[1].GetProperty("reasonCode").ValueKind));
            Assert.Equal(0, diff.GetProperty("page").GetProperty("total").GetInt32());
            Assert.Empty(diff.GetProperty("next").EnumerateArray());
        }
        finally
        {
            await CloseAsync(handles);
        }
    }

    // Every page of one list, the first asked for directly and each later one through the hint of the page before.
    private async Task<(JsonElement[] Pages, List<T> Items)> PagesAsync<T>(string[] handles, string list, int maxItems, Func<JsonElement, IReadOnlyList<T>> items)
    {
        List<JsonElement> pages = [await fixture.Server.CallOkAsync("diff_dumps", new { handles, list, maxItems })];
        while (Hints(pages[^1]).SingleOrDefault(h => h.Tool == "diff_dumps" && h.Arguments.ContainsKey("cursor")).Arguments is { } more)
        {
            Assert.Equal(list, more["list"]!.GetValue<string>());
            pages.Add(await fixture.Server.CallOkAsync("diff_dumps", more));
        }

        Assert.Null(pages[^1].GetProperty("page").GetProperty("nextCursor").GetString());
        return ([.. pages], [.. pages.SelectMany(items)]);
    }

    private async Task<string[]> OpenAsync(string[] paths) =>
        [.. await Task.WhenAll(paths.Select(async path => (await fixture.Server.CallOkAsync("open_dump", new { path })).GetProperty("handle").GetString()!))];

    // Closes without failing, so that a failure to close hides no failure of the test.
    private async Task CloseAsync(string[] handles)
    {
        foreach (string handle in handles.Distinct())
        {
            await fixture.Server.CallAsync("close_dump", new { handle });
        }
    }

    // The CLI's diff of the same dumps, every changed type and owner listed.
    private static DiffReport CliDiff(string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["diff", .. arguments, "--json", "--top", "0"], output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error.ToString());
        return JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.DiffReport)!;
    }

    private static IEnumerable<(string Tool, JsonObject Arguments)> Hints(JsonElement page) =>
        page.GetProperty("next").EnumerateArray().Select(n => (n.GetProperty("tool").GetString()!, JsonNode.Parse(n.GetProperty("arguments").GetRawText())!.AsObject()));

    private static bool IsNull(JsonElement page, string property) => !page.TryGetProperty(property, out JsonElement value) || value.ValueKind == JsonValueKind.Null;

    private static string Serialize(IReadOnlyList<TypeChange> types) => JsonSerializer.Serialize(types, AnalysisJsonContext.Default.IReadOnlyListTypeChange);

    private static string Serialize(IReadOnlyList<OwnerChange> owners) => JsonSerializer.Serialize(owners, AnalysisJsonContext.Default.IReadOnlyListOwnerChange);

    private static IReadOnlyList<TypeChange> Types(JsonElement page) => page.GetProperty("types").Deserialize(AnalysisJsonContext.Default.IReadOnlyListTypeChange)!;

    private static IReadOnlyList<OwnerChange> Owners(JsonElement page) => page.GetProperty("owners").Deserialize(AnalysisJsonContext.Default.IReadOnlyListOwnerChange)!;

    private static IEnumerable<string> SeriesFolders() =>
        Environment.GetEnvironmentVariable(CorpusToolTests.CorpusVariable) is { Length: > 0 } root
            ? Directory.EnumerateFiles(root, "series.json", SearchOption.AllDirectories).Select(Path.GetDirectoryName).OfType<string>().Order(StringComparer.Ordinal)
            : [];

    // The steps in the order they were written, as the series lists them.
    private static string[] Steps(string folder)
    {
        using JsonDocument series = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "series.json")));
        return [.. series.RootElement.GetProperty("steps").EnumerateArray().Select(s => Path.Combine(folder, s.GetProperty("file").GetString()!))];
    }
}
