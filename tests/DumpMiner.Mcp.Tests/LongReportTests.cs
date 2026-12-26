// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Engine;
using DumpMiner.Mcp;
using DumpMiner.Tests.Analysis;

namespace DumpMiner.Tests.Mcp;

/// <summary>What a model gets of an analysis that is longer than it reads at once, such as that of hundreds of threads in exceptions.</summary>
public sealed class LongReportTests
{
    private const int MostReadAtOnce = 50_000;

    [Fact]
    public async Task The_most_important_findings_are_given_and_the_rest_counted()
    {
        AnalysisReport report = SampleReport.WithManyThrown(findings: 300, threadsEach: 1);
        report = report with { Findings = [.. report.Findings.SkipLast(1).Select(static f => f with { Severity = Severity.Medium }), report.Findings[^1]] };

        (JsonNode overview, int length) = await CallAsync(report, "analyze_dump", new JsonObject { ["handle"] = "a-1" });

        string[] given = [.. overview["findings"]!.AsArray().Select(static f => f!["id"]!.GetValue<string>())];
        Assert.InRange(length, MostReadAtOnce * 9 / 10, MostReadAtOnce);
        Assert.Equal(["F300", .. report.Findings.Take(given.Length - 1).Select(static f => f.Id)], given);
        Assert.Equal(300 - given.Length, overview["findingsLeftOut"]!.GetValue<int>());
        Assert.Equal(given.Length, overview["evidence"]!.AsObject().Count);
        Assert.Equal(300 - given.Length, overview["evidenceLeftOut"]!.GetValue<int>());

        // The way to those left out.
        Assert.Equal(300, overview["rules"]![0]!["findingIds"]!.AsArray().Count);
        (JsonNode another, _) = await CallAsync(report, "get_finding", new JsonObject { ["handle"] = "a-1", ["findingId"] = "F150" });
        Assert.Equal("F150", another["finding"]!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_finding_with_hundreds_of_threads_is_given_with_the_evidence_that_fits()
    {
        AnalysisReport report = SampleReport.WithManyThrown(findings: 1, threadsEach: 400);

        (JsonNode detail, int length) = await CallAsync(report, "get_finding", new JsonObject { ["handle"] = "a-1", ["findingId"] = "F1" });

        string[] given = [.. detail["evidence"]!.AsObject().Select(static e => e.Key)];
        Assert.InRange(length, MostReadAtOnce * 9 / 10, MostReadAtOnce);
        Assert.Equal(report.Findings[0].EvidenceIds.Take(given.Length), given);
        Assert.Equal(400 - given.Length, detail["evidenceLeftOut"]!.GetValue<int>());
        Assert.Equal(400, detail["finding"]!["evidenceIds"]!.AsArray().Count);
    }

    [Fact]
    public async Task A_report_that_fits_is_given_whole()
    {
        AnalysisReport report = SampleReport.Create();

        (JsonNode overview, _) = await CallAsync(report, "analyze_dump", new JsonObject { ["handle"] = "a-1" });

        Assert.Equal(report.Findings.Select(static f => f.Id), overview["findings"]!.AsArray().Select(static f => f!["id"]!.GetValue<string>()));
        Assert.Equal(report.Evidence.Count, overview["evidence"]!.AsObject().Count);
        Assert.Equal((0, 0), (overview["findingsLeftOut"]!.GetValue<int>(), overview["evidenceLeftOut"]!.GetValue<int>()));
    }

    private static async Task<(JsonNode Document, int Length)> CallAsync(AnalysisReport report, string tool, JsonObject arguments)
    {
        var settings = new McpServerSettings { Engine = new EngineLaunch("dumpminer", []), Log = static _ => { } };
        await using var dumps = new DumpRegistry(settings.ToRegistrySettings());
        await using var tools = new DumpMinerTools(settings, dumps, _ => report);

        ToolResult result = Assert.IsType<ToolResult>(await tools.CallAsync(tool, JsonSerializer.SerializeToElement(arguments), progress: null, TestContext.Current.CancellationToken));

        Assert.False(result.IsError, result.Text);
        return (Assert.IsAssignableFrom<JsonNode>(result.Document), result.Text.Length);
    }
}
