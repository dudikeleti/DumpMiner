// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Reporting;

/// <summary>
/// Writes a report as SARIF 2.1.0, for tools that collect static-analysis results. Findings are <c>fail</c>
/// results; ruled-out, not-applicable and inconclusive rules are <c>pass</c>, <c>notApplicable</c> and <c>open</c>
/// results; failed, skipped and cancelled rules are tool notifications. Role, confidence, subjects and the reason
/// code of a rule that was skipped or inconclusive are properties.
/// </summary>
public static class SarifReportWriter
{
    private const string SchemaUri = "https://json.schemastore.org/sarif-2.1.0.json";

    private static readonly JsonWriterOptions Options = new() { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Writes <paramref name="report"/> to <paramref name="output"/>.</summary>
    /// <param name="report">The report.</param>
    /// <param name="rules">Descriptors of the report's rules, for their descriptions and message templates.</param>
    /// <param name="output">The stream to write UTF-8 JSON to.</param>
    public static void Write(AnalysisReport report, IEnumerable<RuleDescriptor> rules, Stream output)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(output);

        Dictionary<string, RuleDescriptor> descriptors = rules.ToDictionary(r => r.Id, StringComparer.Ordinal);
        Dictionary<string, int> ruleIndex = report.Rules.Select((r, i) => (r.RuleId, i)).ToDictionary(p => p.RuleId, p => p.i, StringComparer.Ordinal);

        using var json = new Utf8JsonWriter(output, Options);
        json.WriteStartObject();
        json.WriteString("$schema", SchemaUri);
        json.WriteString("version", "2.1.0");
        json.WriteStartArray("runs");
        json.WriteStartObject();

        WriteTool(json, report, descriptors);
        WriteInvocation(json, report, ruleIndex);
        if (Uri.TryCreate(report.Dump.Path, UriKind.Absolute, out Uri? dump))
        {
            json.WriteStartArray("artifacts");
            json.WriteStartObject();
            json.WriteStartObject("location");
            json.WriteString("uri", dump.AbsoluteUri);
            json.WriteEndObject();
            WriteStrings(json, "roles", ["analysisTarget"]);
            json.WriteEndObject();
            json.WriteEndArray();
        }

        WriteResults(json, report, ruleIndex, descriptors);

        json.WriteStartObject("properties");
        json.WriteString("reportSchemaVersion", report.SchemaVersion);
        json.WriteString("status", AnalysisJsonContext.Wire(report.Status));
        json.WriteStartObject("verdict");
        json.WriteString("kind", AnalysisJsonContext.Wire(report.Verdict.Kind));
        json.WriteString("text", report.Verdict.Text);
        WriteStrings(json, "findingIds", report.Verdict.FindingIds);
        json.WriteEndObject();
        json.WriteEndObject();

        json.WriteEndObject();
        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static void WriteTool(Utf8JsonWriter json, AnalysisReport report, Dictionary<string, RuleDescriptor> descriptors)
    {
        json.WriteStartObject("tool");
        json.WriteStartObject("driver");
        json.WriteString("name", report.Tool.Name);
        json.WriteString("version", report.Tool.Version);
        json.WriteString("informationUri", "https://github.com/dudikeleti/DumpMiner");
        json.WriteStartArray("rules");
        foreach (RuleRun run in report.Rules)
        {
            descriptors.TryGetValue(run.RuleId, out RuleDescriptor? descriptor);
            json.WriteStartObject();
            json.WriteString("id", run.RuleId);
            json.WriteString("name", string.Concat(run.Problem.Split('-').Select(w => char.ToUpperInvariant(w[0]) + w[1..])));
            WriteMessage(json, "shortDescription", run.Title);
            if (descriptor is not null)
            {
                WriteMessage(json, "fullDescription", descriptor.Description);
                json.WriteStartObject("messageStrings");
                foreach ((int index, CompositeFormat format) in descriptor.MessageFormats.Index())
                {
                    WriteMessage(json, MessageId(index), format.Format);
                }

                json.WriteEndObject();
            }

            json.WriteString("helpUri", run.HelpUri.AbsoluteUri);
            json.WriteStartObject("properties");
            json.WriteString("problem", run.Problem);
            json.WriteString("cost", AnalysisJsonContext.Wire(run.Cost));
            json.WriteEndObject();
            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteEndObject();
        json.WriteEndObject();
    }

    private static void WriteInvocation(Utf8JsonWriter json, AnalysisReport report, Dictionary<string, int> ruleIndex)
    {
        json.WriteStartArray("invocations");
        json.WriteStartObject();
        json.WriteBoolean("executionSuccessful", report.Status == AnalysisStatus.Complete);
        json.WriteStartArray("toolExecutionNotifications");
        if (report.Verdict.Kind == VerdictKind.NotAnalyzed)
        {
            json.WriteStartObject();
            json.WriteString("level", "error");
            WriteMessage(json, "message", report.Verdict.Text);
            json.WriteEndObject();
        }

        foreach (RuntimeSummary runtime in report.Dump.Runtimes.Where(r => r.Error is not null))
        {
            json.WriteStartObject();
            json.WriteString("level", "error");
            WriteMessage(json, "message", $"The runtime {runtime.RuntimeModulePath} could not be opened: {runtime.Error}");
            json.WriteEndObject();
        }

        foreach (RuleRun run in report.Rules)
        {
            string? level = run.Outcome switch
            {
                RuleOutcome.Failed => "error",
                RuleOutcome.Cancelled => "warning",
                RuleOutcome.Skipped => "note",
                _ => null,
            };
            if (level is null)
            {
                continue;
            }

            json.WriteStartObject();
            json.WriteString("level", level);
            WriteMessage(json, "message", $"{run.RuleId} {AnalysisJsonContext.Wire(run.Outcome)}: {run.Message}");
            WriteRuleReference(json, "associatedRule", run.RuleId, ruleIndex);
            WriteReasonCode(json, run);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteEndObject();
        json.WriteEndArray();
    }

    private static void WriteResults(Utf8JsonWriter json, AnalysisReport report, Dictionary<string, int> ruleIndex, Dictionary<string, RuleDescriptor> descriptors)
    {
        json.WriteStartArray("results");
        foreach (Finding finding in report.Findings)
        {
            json.WriteStartObject();
            json.WriteString("ruleId", finding.RuleId);
            json.WriteNumber("ruleIndex", ruleIndex[finding.RuleId]);
            json.WriteString("kind", "fail");
            json.WriteString("level", finding.Severity switch
            {
                Severity.Critical or Severity.High => "error",
                Severity.Medium => "warning",
                _ => "note",
            });
            json.WriteStartObject("message");
            json.WriteString("text", finding.Message.Text);
            if (descriptors.TryGetValue(finding.RuleId, out RuleDescriptor? descriptor)
                && descriptor.MessageFormats.Index().FirstOrDefault(f => f.Item.Format == finding.Message.Template) is { Item: not null } used)
            {
                json.WriteString("id", MessageId(used.Index));
                WriteStrings(json, "arguments", [.. finding.Message.Arguments.Select(a => a.Text)]);
            }

            json.WriteEndObject();
            WriteStacks(json, finding, report.Evidence);
            json.WriteStartObject("properties");
            json.WriteString("findingId", finding.Id);
            json.WriteString("problem", finding.Problem);
            json.WriteString("role", AnalysisJsonContext.Wire(finding.Role));
            json.WriteString("severity", AnalysisJsonContext.Wire(finding.Severity));
            json.WriteString("confidence", AnalysisJsonContext.Wire(finding.Confidence));
            json.WriteStartArray("subjects");
            foreach (Subject subject in finding.Subjects)
            {
                json.WriteStartObject();
                json.WriteString("kind", AnalysisJsonContext.Wire(subject.Kind));
                json.WriteString("id", subject.Id);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            WriteStrings(json, "evidenceIds", finding.EvidenceIds);
            json.WriteStartArray("notChecked");
            foreach (NotCheckedProblem problem in finding.NotChecked)
            {
                json.WriteStartObject();
                json.WriteString("problem", problem.Problem);
                json.WriteString("reasonCode", AnalysisJsonContext.Wire(problem.ReasonCode));
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
            json.WriteEndObject();
        }

        foreach (RuleRun run in report.Rules)
        {
            string? kind = run.Outcome switch
            {
                RuleOutcome.RuledOut => "pass",
                RuleOutcome.NotApplicable => "notApplicable",
                RuleOutcome.Inconclusive => "open",
                _ => null,
            };
            if (kind is null)
            {
                continue;
            }

            json.WriteStartObject();
            json.WriteString("ruleId", run.RuleId);
            json.WriteNumber("ruleIndex", ruleIndex[run.RuleId]);
            json.WriteString("kind", kind);
            json.WriteString("level", "none");
            WriteMessage(json, "message", run.Message ?? run.Title);
            WriteReasonCode(json, run);
            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    private static void WriteReasonCode(Utf8JsonWriter json, RuleRun run)
    {
        if (run.ReasonCode is { } code)
        {
            json.WriteStartObject("properties");
            json.WriteString("reasonCode", AnalysisJsonContext.Wire(code));
            json.WriteEndObject();
        }
    }

    private static void WriteStacks(Utf8JsonWriter json, Finding finding, IReadOnlyDictionary<string, Evidence> evidence)
    {
        json.WriteStartArray("stacks");
        foreach (string id in finding.EvidenceIds)
        {
            switch (evidence[id])
            {
                case ExceptionEvidence exception:
                    WriteStack(json, exception.Title, exception.Exception.Frames, exception.Thread?.ManagedThreadId);
                    break;
                case ThreadGroupEvidence group:
                    WriteStack(json, group.Title, group.Frames, group.Threads.Count == 1 ? group.Threads[0].ManagedThreadId : null);
                    break;
            }
        }

        json.WriteEndArray();
    }

    private static void WriteStack(Utf8JsonWriter json, string title, IReadOnlyList<Frame> frames, int? threadId)
    {
        json.WriteStartObject();
        WriteMessage(json, "message", title);
        json.WriteStartArray("frames");
        foreach (Frame frame in frames)
        {
            json.WriteStartObject();
            json.WriteStartObject("location");
            json.WriteStartArray("logicalLocations");
            json.WriteStartObject();
            json.WriteString("fullyQualifiedName", frame.Name);
            json.WriteString("kind", "function");
            json.WriteEndObject();
            json.WriteEndArray();
            json.WriteEndObject();
            if (frame.Module is not null)
            {
                json.WriteString("module", frame.Module);
            }

            if (threadId is { } thread)
            {
                json.WriteNumber("threadId", thread);
            }

            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static void WriteRuleReference(Utf8JsonWriter json, string name, string ruleId, Dictionary<string, int> ruleIndex)
    {
        json.WriteStartObject(name);
        json.WriteString("id", ruleId);
        json.WriteNumber("index", ruleIndex[ruleId]);
        json.WriteEndObject();
    }

    // SARIF names a rule's message strings; the main template keeps the conventional "default".
    private static string MessageId(int index) => index == 0 ? "default" : string.Create(CultureInfo.InvariantCulture, $"variant{index}");

    private static void WriteMessage(Utf8JsonWriter json, string name, string text)
    {
        json.WriteStartObject(name);
        json.WriteString("text", text);
        json.WriteEndObject();
    }

    private static void WriteStrings(Utf8JsonWriter json, string name, IEnumerable<string> values)
    {
        json.WriteStartArray(name);
        foreach (string value in values)
        {
            json.WriteStringValue(value);
        }

        json.WriteEndArray();
    }
}
