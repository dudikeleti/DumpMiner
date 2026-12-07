// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Engine;

namespace DumpMiner.Tests;

/// <summary>An analysis's rule outcomes passed to a recorder as an engine sends them, through the protocol's JSON.</summary>
internal static class EngineProgress
{
    /// <summary>Records each rule outcome of <paramref name="updates"/> after a round trip through an analyze/progress notification.</summary>
    public static AnalysisRecorder Replay(AnalysisRecorder recorder, IEnumerable<AnalysisUpdate> updates)
    {
        foreach (RuleCompleted completed in updates.Select(u => u.Value).OfType<RuleCompleted>())
        {
            var progress = new AnalyzeProgress { RequestId = 1, Run = completed.Run, Findings = completed.Findings, Evidence = completed.Evidence, Links = completed.Links, Ms = completed.Ms };
            string line = JsonSerializer.Serialize(progress, EngineJsonContext.Default.AnalyzeProgress);
            recorder.Add(JsonSerializer.Deserialize(line, EngineJsonContext.Default.AnalyzeProgress)!.ToRuleCompleted()!);
        }

        return recorder;
    }

    /// <summary>The report's JSON with its times zeroed, which differ between two runs.</summary>
    public static string WithoutTimes(AnalysisReport report) =>
        JsonSerializer.Serialize(report with { Timing = new AnalysisTiming { OpenMs = 0, TotalMs = 0, RuleMs = new Dictionary<string, double>() } }, AnalysisJsonContext.Default.AnalysisReport);
}
