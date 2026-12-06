// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;
using DumpMiner.Tests.Analysis;

namespace DumpMiner.Tests.Reporting;

public sealed class SarifReportWriterTests
{
    [Fact]
    public void Findings_are_failures_and_checked_problems_are_passes()
    {
        JsonNode run = Write(SampleReport.Create())["runs"]![0]!;

        var results = run["results"]!.AsArray();
        Assert.Equal(
            [("DM9001", "fail", "error"), ("DM9002", "fail", "warning"), ("DM9003", "pass", "none"), ("DM9004", "notApplicable", "none"), ("DM9008", "open", "none")],
            results.Select(r => (r!["ruleId"]!.GetValue<string>(), r["kind"]!.GetValue<string>(), r["level"]!.GetValue<string>())));
        Assert.All(results, r => Assert.Equal(r!["ruleId"]!.GetValue<string>(), run["tool"]!["driver"]!["rules"]![r["ruleIndex"]!.GetValue<int>()]!["id"]!.GetValue<string>()));
        Assert.Equal("heap-contents-partial", results[^1]!["properties"]!["reasonCode"]!.GetValue<string>());
    }

    [Fact]
    public void Finding_keeps_its_message_arguments_and_contract_properties()
    {
        JsonNode result = Write(SampleReport.Create(), [Rule("DM9001", "Threads {0} are deadlocked on two {1} locks.")])["runs"]![0]!["results"]![0]!;

        Assert.Equal("default", result["message"]!["id"]!.GetValue<string>());
        Assert.Equal(["4 and 5", "Shop.Account"], result["message"]!["arguments"]!.AsArray().Select(a => a!.GetValue<string>()));
        Assert.Equal(("F1", "cause", "high"), (result["properties"]!["findingId"]!.GetValue<string>(), result["properties"]!["role"]!.GetValue<string>(), result["properties"]!["confidence"]!.GetValue<string>()));
        Assert.Equal("object", result["properties"]!["subjects"]![3]!["kind"]!.GetValue<string>());
        Assert.Equal("Shop.Ledger.Transfer", result["stacks"]![0]!["frames"]![2]!["location"]!["logicalLocations"]![0]!["fullyQualifiedName"]!.GetValue<string>());
        Assert.Empty(result["properties"]!["notChecked"]!.AsArray());
    }

    [Fact]
    public void A_finding_names_the_message_string_of_the_template_it_used()
    {
        JsonNode run = Write(SampleReport.Create(), [Rule("DM9001", "{0} and {1}.", "Threads {0} are deadlocked on two {1} locks.")])["runs"]![0]!;

        Assert.Equal("variant1", run["results"]![0]!["message"]!["id"]!.GetValue<string>());
        JsonNode strings = run["tool"]!["driver"]!["rules"]![0]!["messageStrings"]!;
        Assert.Equal(("{0} and {1}.", "Threads {0} are deadlocked on two {1} locks."), (strings["default"]!["text"]!.GetValue<string>(), strings["variant1"]!["text"]!.GetValue<string>()));
    }

    [Fact]
    public void Without_its_rule_a_finding_keeps_only_its_text()
    {
        JsonNode message = Write(SampleReport.Create())["runs"]![0]!["results"]![0]!["message"]!;

        Assert.Equal("Threads 4 and 5 are deadlocked on two Shop.Account locks.", message["text"]!.GetValue<string>());
        Assert.Null(message["id"]);
        Assert.Null(message["arguments"]);
    }

    [Fact]
    public void Finding_keeps_the_problems_its_rule_did_not_check()
    {
        JsonNode notChecked = Write(SampleReport.Create())["runs"]![0]!["results"]![1]!["properties"]!["notChecked"]![0]!;

        Assert.Equal(("memory-leak", "search-limit"), (notChecked["problem"]!.GetValue<string>(), notChecked["reasonCode"]!.GetValue<string>()));
    }

    [Fact]
    public void Rules_that_did_not_conclude_are_notifications()
    {
        JsonNode invocation = Write(SampleReport.Create())["runs"]![0]!["invocations"]![0]!;

        Assert.False(invocation["executionSuccessful"]!.GetValue<bool>());
        Assert.Equal(
            [("DM9005", "error"), ("DM9006", "note"), ("DM9007", "warning")],
            invocation["toolExecutionNotifications"]!.AsArray().Select(n => (n!["associatedRule"]!["id"]!.GetValue<string>(), n["level"]!.GetValue<string>())));
        Assert.Equal("cost-limit", invocation["toolExecutionNotifications"]![1]!["properties"]!["reasonCode"]!.GetValue<string>());
    }

    [Fact]
    public void A_runtime_that_could_not_be_opened_is_a_notification()
    {
        AnalysisReport sample = SampleReport.Create();
        RuntimeSummary failed = sample.Dump.Runtimes[0] with { RuntimeModulePath = "/other/libcoreclr.so", Error = "No DAC was found." };
        AnalysisReport report = sample with { Dump = sample.Dump with { Runtimes = [sample.Dump.Runtimes[0], failed] } };

        JsonNode notification = Write(report)["runs"]![0]!["invocations"]![0]!["toolExecutionNotifications"]![0]!;

        Assert.Equal("The runtime /other/libcoreclr.so could not be opened: No DAC was found.", notification["message"]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void Rule_metadata_comes_from_the_descriptors()
    {
        RuleDescriptor descriptor = new FakeRule("DM9001", RuleCost.Stacks, (_, _) => new RuledOut("x")).Descriptor;

        JsonNode rule = Write(SampleReport.Create(), [descriptor])["runs"]![0]!["tool"]!["driver"]!["rules"]![0]!;

        Assert.Equal("Deadlock", rule["name"]!.GetValue<string>());
        Assert.Equal("Problem with {0}.", rule["messageStrings"]!["default"]!["text"]!.GetValue<string>());
        Assert.Equal("A rule for tests.", rule["fullDescription"]!["text"]!.GetValue<string>());
    }

    // CI validates these files against the published schema and the SARIF schema; locally the test only writes them.
    [Fact]
    public void Sample_outputs_are_written_for_schema_validation()
    {
        string? root = Environment.GetEnvironmentVariable("DUMPMINER_SAMPLE_OUTPUT");
        Assert.SkipWhen(root is null, "Set DUMPMINER_SAMPLE_OUTPUT to a directory to write the sample outputs.");

        string directory = Directory.CreateDirectory(Path.Combine(root, "analysis")).FullName;
        AnalysisReport report = SampleReport.Create();
        File.WriteAllText(Path.Combine(directory, "sample.json"), JsonSerializer.Serialize(report, AnalysisJsonContext.Default.AnalysisReport));
        using FileStream sarif = File.Create(Path.Combine(directory, "sample.sarif"));
        SarifReportWriter.Write(report, [], sarif);
    }

    private static RuleDescriptor Rule(string id, string main, params string[] others)
    {
        var rule = new FakeRule(id, RuleCost.Stacks, (_, _) => new RuledOut("x"), otherMessageFormats: [.. others.Select(CompositeFormat.Parse)]);
        return rule.Descriptor with { MessageFormat = CompositeFormat.Parse(main) };
    }

    private static JsonNode Write(AnalysisReport report, IEnumerable<RuleDescriptor>? rules = null)
    {
        using var stream = new MemoryStream();
        SarifReportWriter.Write(report, rules ?? [], stream);
        return JsonNode.Parse(Encoding.UTF8.GetString(stream.ToArray()))!;
    }
}
