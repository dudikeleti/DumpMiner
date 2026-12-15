// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Text.Json;
using ModelContextProtocol;

namespace DumpMiner.Tests.Mcp;

/// <summary>
/// <c>analyze_dump</c> with a progress token on a deadlock from the corpus: one notification per rule out of every rule,
/// and the verdict of the stack rules, which already names the deadlock, before the heap rules run.
/// </summary>
public sealed class AnalyzeProgressTests
{
    private const string Case = "deadlock.net11.0";

    [Fact]
    public async Task Progress_counts_every_rule_and_brings_the_verdict_of_each_stage()
    {
        string dump = CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == Case) ?? throw CorpusToolTests.SkipNoCorpus();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--offline"]);
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        int rules = (await server.CallOkAsync("list_rules")).GetProperty("rules").GetArrayLength();

        var notifications = new ConcurrentQueue<ProgressNotificationValue>();
        var result = await server.Client.CallToolAsync(
            "analyze_dump",
            new Dictionary<string, object?> { ["handle"] = handle },
            new Collector(notifications),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(result.IsError == true, McpServerProcess.TextOf(result));
        JsonElement report = result.StructuredContent!.Value;

        // The server sends every notification before the result, but the client may hand them over later, and out of order.
        for (int i = 0; i < 100 && notifications.Count < rules; i++)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        ProgressNotificationValue[] received = [.. notifications.OrderBy(n => n.Progress)];
        string[] ruleIds = [.. report.GetProperty("rules").EnumerateArray().Select(r => r.GetProperty("ruleId").GetString()!)];
        Assert.Equal(rules, ruleIds.Length);
        Assert.Equal(Enumerable.Range(1, rules).Select(n => (float)n), received.Select(n => n.Progress));
        Assert.All(received, n => Assert.Equal(rules, n.Total));
        Assert.Equal(ruleIds, received.Select(n => n.Message!.Split(' ')[0]));

        // The stack rules come first, and the last of them carries their verdict; the last heap rule carries the report's.
        string[] verdicts = [.. received.Select(n => n.Message!).Where(m => m.Contains(". Verdict after the ", StringComparison.Ordinal))];
        Assert.Equal(2, verdicts.Length);
        Assert.Contains(". Verdict after the stacks rules: ", verdicts[0], StringComparison.Ordinal);
        Assert.Contains("wait for each other's locks", verdicts[0], StringComparison.Ordinal);
        Assert.EndsWith($". Verdict after the heap rules: {report.GetProperty("verdict").GetProperty("text").GetString()}", verdicts[1], StringComparison.Ordinal);
        Assert.Equal(verdicts[1], received[^1].Message);
    }

    private sealed class Collector(ConcurrentQueue<ProgressNotificationValue> received) : IProgress<ProgressNotificationValue>
    {
        public void Report(ProgressNotificationValue value) => received.Enqueue(value);
    }
}
