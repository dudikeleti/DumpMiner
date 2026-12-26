// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class ReportSerializationTests
{
    private static string Serialize(AnalysisReport report) => JsonSerializer.Serialize(report, AnalysisJsonContext.Default.AnalysisReport);

    private static AnalysisReport Deserialize(string json) => JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.AnalysisReport)!;

    [Fact]
    public void Report_survives_a_round_trip()
    {
        foreach (AnalysisReport report in (AnalysisReport[])[SampleReport.Create(), SampleReport.WithFailFast(), SampleReport.WithComparison(), SampleReport.WithUsage()])
        {
            string json = Serialize(report);

            Assert.Equal(json, Serialize(Deserialize(json)));
        }
    }

    [Fact]
    public void Enum_values_are_kebab_case_strings()
    {
        var json = JsonNode.Parse(Serialize(SampleReport.Create()))!;

        Assert.Equal("linux", json["dump"]!["os"]!.GetValue<string>());
        Assert.Equal("runtime-directory", json["dump"]!["runtimes"]![0]!["dac"]!["source"]!.GetValue<string>());
        Assert.Equal("partial", json["status"]!.GetValue<string>());
        Assert.Equal("contributes-to", json["links"]![0]!["relation"]!.GetValue<string>());
        Assert.Equal("thread-group", json["evidence"]!["E1"]!["kind"]!.GetValue<string>());
        Assert.Equal("threading-lock", json["evidence"]!["E2"]!["locks"]![1]!["kind"]!.GetValue<string>());
        Assert.Equal("loh", json["evidence"]!["E5"]!["generations"]![1]!["generation"]!.GetValue<string>());
        Assert.Equal("object", json["findings"]![0]!["subjects"]![3]!["kind"]!.GetValue<string>());
        Assert.Equal(
            ["found", "found", "ruled-out", "not-applicable", "failed", "skipped", "cancelled", "inconclusive"],
            json["rules"]!.AsArray().Select(r => r!["outcome"]!.GetValue<string>()));
        Assert.Equal("heap-contents-partial", json["rules"]![7]!["reasonCode"]!.GetValue<string>());
    }

    [Fact]
    public void Missing_optional_values_are_written_as_null()
    {
        var json = JsonNode.Parse(Serialize(SampleReport.Create()))!;

        Assert.True(json["findings"]![1]!["message"]!["arguments"]![0]!.AsObject().TryGetPropertyValue("evidenceId", out var evidenceId));
        Assert.Null(evidenceId);
        Assert.True(json["rules"]![0]!.AsObject().TryGetPropertyValue("message", out var message));
        Assert.Null(message);
    }

    [Fact]
    public void Subjects_use_canonical_ids()
    {
        Assert.Equal("4", Subject.Thread(4).Id);
        Assert.Equal("0x7f1000", Subject.HeapObject(0x7f1000).Id);
        Assert.Equal("0x0", Subject.HeapObject(0).Id);
    }

    [Fact]
    public void Numeric_enum_values_are_rejected()
    {
        var json = JsonNode.Parse(Serialize(SampleReport.Create()))!;
        json["findings"]![0]!["role"] = 0;

        Assert.Throws<JsonException>(() => Deserialize(json.ToJsonString()));
    }

    [Fact]
    public void Missing_required_properties_are_rejected()
    {
        var json = JsonNode.Parse(Serialize(SampleReport.Create()))!;
        json["findings"]![0]!.AsObject().Remove("problem");

        Assert.Throws<JsonException>(() => Deserialize(json.ToJsonString()));
    }
}
