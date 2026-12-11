// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Engine;
using DumpMiner.Tests.AI;

namespace DumpMiner.Tests.Desktop;

/// <summary>
/// The host's <c>explain</c> on corpus dumps: it explains the report the page was given, sends what the command-line
/// tool sends, and nothing until asked.
/// </summary>
public sealed class HostExplainTests(HostFixture fixture) : IClassFixture<HostFixture>
{
    // A port nothing listens on: a preview must not connect to it.
    private const string Unreachable = "http://127.0.0.1:9";

    // A finding no report of the corpus has.
    private static readonly string[] NoSuchFinding = ["F99"];

    [Fact]
    public async Task Preview_sends_nothing_and_is_what_the_command_line_tool_would_send()
    {
        string dump = HostCorpusTests.Dump("deadlock.net11.0");
        HostProcess host = fixture.Host;
        (string handle, JsonElement report) = await OpenAndAnalyzeAsync(host, dump);

        JsonElement preview = await host.ResultAsync("explain", new { handle, endpoint = Unreachable });
        JsonElement cli = await DryRunWithCliAsync(dump);

        Assert.Equal("not-sent", preview.GetProperty("status").GetString());
        Assert.Equal(report.GetProperty("verdict").GetRawText(), preview.GetProperty("report").GetProperty("verdict").GetRawText());
        Assert.Equal(Messages(cli), Messages(preview));
        Assert.Equal(cli.GetProperty("sent").GetProperty("withheldExceptionMessages").GetInt32(), preview.GetProperty("sent").GetProperty("withheldExceptionMessages").GetInt32());
        Assert.DoesNotContain(Path.GetDirectoryName(dump)!, string.Concat(Messages(preview)), StringComparison.Ordinal);
        Assert.True(preview.GetProperty("model").GetProperty("isLocal").GetBoolean());
    }

    [Fact]
    public async Task A_model_on_this_machine_gets_the_report_and_its_statements_are_checked()
    {
        string dump = HostCorpusTests.Dump("event-handler-leak.net11.0");
        HostProcess host = fixture.Host;
        (string handle, JsonElement report) = await OpenAndAnalyzeAsync(host, dump);
        string lead = report.GetProperty("verdict").GetProperty("findingIds")[0].GetString()!;
        string answer = JsonSerializer.Serialize(new
        {
            statements = new[]
            {
                new { kind = "fact", citations = new[] { lead }, text = $"{lead} is the lead finding." },
                new { kind = "inference", citations = NoSuchFinding, text = "F99 explains it." },
            },
        });
        await using FakeModelServer server = await FakeModelServer.StartAsync(answer);

        JsonElement explanation = await host.ResultAsync("explain", new { handle, findingIds = new[] { lead.ToLowerInvariant() }, question = "Why?", endpoint = server.Address.ToString(), send = true });

        Assert.Equal("complete", explanation.GetProperty("status").GetString());
        Assert.Equal(["accepted", "rejected"], explanation.GetProperty("statements").EnumerateArray().Select(s => s.GetProperty("status").GetString()));
        Assert.Equal("unknown-citation", explanation.GetProperty("statements")[1].GetProperty("rejection").GetProperty("code").GetString());
        Assert.Equal([lead], explanation.GetProperty("request").GetProperty("findingIds").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal("Why?", explanation.GetProperty("request").GetProperty("question").GetString());
        (string path, _, var body) = Assert.Single(server.Requests);
        Assert.Equal("/api/chat", path);
        Assert.DoesNotContain(Path.GetDirectoryName(dump)!, body.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(Messages(explanation), body["messages"]!.AsArray().Select(m => m!["content"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Explain_needs_the_dumps_analysis_and_ends_with_its_close()
    {
        string dump = HostCorpusTests.Dump("busy-lock.net11.0");
        HostProcess host = fixture.Host;
        string handle = (await host.ResultAsync("open", new { path = dump })).GetProperty("handle").GetString()!;

        Assert.Contains("analyze the dump first", (await host.ErrorAsync("explain", new { handle, endpoint = Unreachable })).GetProperty("message").GetString(), StringComparison.Ordinal);
        await host.ResultAsync("analyze", new { handle });
        Assert.Equal("not-sent", (await host.ResultAsync("explain", new { handle, endpoint = Unreachable })).GetProperty("status").GetString());
        Assert.Contains("no finding F99", (await host.ErrorAsync("explain", new { handle, endpoint = Unreachable, findingIds = NoSuchFinding })).GetProperty("message").GetString(), StringComparison.Ordinal);

        await host.ResultAsync("close", new { handle });

        Assert.Contains("analyze the dump first", (await host.ErrorAsync("explain", new { handle, endpoint = Unreachable })).GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stopped_analysis_is_the_one_explained()
    {
        string dump = HostCorpusTests.Dump("finalizer-lock-wait.net11.0");
        string firstRule = AnalysisRunner.CreateDefault().Rules.First().Id;
        await using HostProcess host = HostProcess.Start(new Dictionary<string, string?>(HostProtocolTests.NoAIEnvironment) { [EngineProtocol.HangOnVariable] = firstRule });
        string handle = (await host.ResultAsync("open", new { path = dump })).GetProperty("handle").GetString()!;
        long analysis = await host.SendAsync("analyze", new { handle });
        var watch = Stopwatch.StartNew();
        while (!host.Errors.Any(line => line.StartsWith(EngineProtocol.HangOnVariable, StringComparison.Ordinal)))
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), "The engine never reached the rule it hangs on.");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        await host.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", method = EngineProtocol.CancelRequest, @params = new { id = analysis } }));
        JsonElement report = (await host.AnswerAsync(analysis)).GetProperty("result");

        JsonElement preview = await host.ResultAsync("explain", new { handle, endpoint = Unreachable });

        Assert.Equal("partial", report.GetProperty("status").GetString());
        Assert.Equal(report.GetProperty("rules").GetRawText(), preview.GetProperty("report").GetProperty("rules").GetRawText());
    }

    [Fact]
    public async Task Stopping_the_request_stops_waiting_for_the_model()
    {
        string dump = HostCorpusTests.Dump("idle.net11.0");
        HostProcess host = fixture.Host;
        (string handle, _) = await OpenAndAnalyzeAsync(host, dump);

        // Takes the connection and never answers, like a model that is still thinking.
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        var stopwatch = Stopwatch.StartNew();
        long request = await host.SendAsync("explain", new { handle, endpoint = $"http://127.0.0.1:{((IPEndPoint)silent.LocalEndpoint).Port}", send = true });
        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        await host.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", method = EngineProtocol.CancelRequest, @params = new { id = request } }));
        JsonElement answer = await host.AnswerAsync(request);

        Assert.Equal("cancelled", answer.GetProperty("error").GetProperty("data").GetProperty("code").GetString());
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30), $"The request ended after {stopwatch.Elapsed}.");
    }

    private static async Task<(string Handle, JsonElement Report)> OpenAndAnalyzeAsync(HostProcess host, string dump)
    {
        string handle = (await host.ResultAsync("open", new { path = dump })).GetProperty("handle").GetString()!;
        return (handle, await host.ResultAsync("analyze", new { handle }));
    }

    private static string[] Messages(JsonElement explanation) =>
        [.. explanation.GetProperty("sent").GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("text").GetString()!)];

    private static async Task<JsonElement> DryRunWithCliAsync(string dump)
    {
        var start = new ProcessStartInfo(HostProcess.Executable) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in (string[])["explain", dump, "--dry-run", "--json", "--offline", "--endpoint", Unreachable])
        {
            start.ArgumentList.Add(argument);
        }

        foreach ((string name, string? value) in HostProtocolTests.NoAIEnvironment)
        {
            start.Environment[name] = value;
        }

        using Process process = Process.Start(start)!;
        Task<string> error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        string output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken);
        Assert.True(process.ExitCode == 0, $"explain --dry-run exited with {process.ExitCode}: {await error}");
        return JsonElement.Parse(output);
    }
}
