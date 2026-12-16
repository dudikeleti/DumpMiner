// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using DumpMiner.Engine;
using DumpMiner.Tests.AI;

namespace DumpMiner.Tests.Desktop;

/// <summary>
/// The host's <c>ask</c> on corpus dumps: a question opens with the report the page shows and the place it is about,
/// runs on the dump's own engine, tells the page of each step, and continues as a conversation.
/// </summary>
public sealed class HostAskTests(HostFixture fixture) : IClassFixture<HostFixture>
{
    // A port nothing listens on: a preview must not connect to it.
    private const string Unreachable = "http://127.0.0.1:9";

    [Fact]
    public async Task A_preview_opens_with_the_report_the_page_shows_and_the_place_and_is_what_the_command_line_tool_would_send()
    {
        string dump = HostCorpusTests.Dump("deadlock.net11.0");
        HostProcess host = fixture.Host;
        (string handle, JsonElement report) = await OpenAndAnalyzeAsync(host, dump);
        string address = (await host.ResultAsync("locks", new { handle })).GetProperty("locks").GetProperty("items")[0].GetProperty("lockObject").GetProperty("address").GetString()!;

        JsonElement preview = await host.ResultAsync("ask", new { handle, question = "Who holds this lock?", place = new { kind = "lock", value = address }, endpoint = Unreachable });
        JsonElement cli = await DryRunWithCliAsync(dump, "--question", "Who holds this lock?", "--about", $"lock:{address}");

        Assert.Equal("not-sent", preview.GetProperty("status").GetString());
        Assert.Equal(["analyze_dump", "list_locks", "get_object"], preview.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("tool").GetString()));
        Assert.All(preview.GetProperty("steps").EnumerateArray(), s => Assert.Equal(JsonValueKind.Null, s.GetProperty("error").ValueKind));
        Assert.Equal(report.GetProperty("verdict").GetRawText(), preview.GetProperty("rulesVerdict").GetRawText());
        Assert.Equal(Messages(cli), Messages(preview));
        Assert.DoesNotContain(Path.GetDirectoryName(dump)!, string.Concat(Messages(preview)), StringComparison.Ordinal);
        Assert.Equal("dump.dmp", preview.GetProperty("dump").GetString());
    }

    [Fact]
    public async Task A_question_is_answered_with_its_steps_as_they_happen_and_continues_as_a_conversation()
    {
        string dump = HostCorpusTests.Dump("deadlock.net11.0");
        await using HostProcess host = HostProcess.Start(HostProtocolTests.NoAIEnvironment);
        (string handle, JsonElement report) = await OpenAndAnalyzeAsync(host, dump);
        string lead = report.GetProperty("verdict").GetProperty("findingIds")[0].GetString()!;
        string answer = JsonSerializer.Serialize(new
        {
            answer = new { text = $"{lead} is the finding this is about.", citations = new[] { lead }, cannotTell = false },
            statements = Array.Empty<object>(),
            nextCapture = Array.Empty<object>(),
        });
        await using FakeModelServer server = await FakeModelServer.StartAsync(answer);
        string endpoint = server.Address.ToString();

        long first = await host.SendAsync("ask", new { handle, question = "What is this finding?", place = new { kind = "finding", value = lead }, maxToolCalls = 0, endpoint, send = true });
        JsonElement answered = (await host.AnswerAsync(first)).GetProperty("result");
        JsonElement next = await host.ResultAsync("ask", new { handle, question = "And what should I do?", place = new { kind = "finding", value = lead }, @continue = true, maxToolCalls = 0, endpoint, send = true });

        Assert.Equal("complete", answered.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, answered.GetProperty("conclusion").ValueKind);
        JsonElement summary = answered.GetProperty("answer").GetProperty("summary");
        Assert.Equal("accepted", summary.GetProperty("status").GetString());
        Assert.Equal((lead, "finding", lead), (summary.GetProperty("mentions")[0].GetProperty("text").GetString(), summary.GetProperty("mentions")[0].GetProperty("kind").GetString(), summary.GetProperty("mentions")[0].GetProperty("value").GetString()));
        Assert.Equal(["O1", "O2"], answered.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("observationId").GetString()));

        // Each step as it starts and ends, then the request to the model, before the answer.
        string[] progress = [.. host.Notifications
            .Where(n => n.GetProperty("method").GetString() == "ask/progress" && n.GetProperty("params").GetProperty("requestId").GetInt64() == first)
            .Select(n => n.GetProperty("params"))
            .Select(p => p.GetProperty("calling").ValueKind == JsonValueKind.Object ? $"calling {p.GetProperty("calling").GetProperty("observationId").GetString()} {p.GetProperty("calling").GetProperty("tool").GetString()}"
                : p.GetProperty("called").ValueKind == JsonValueKind.Object ? $"called {p.GetProperty("called").GetProperty("observationId").GetString()}"
                : $"asking {p.GetProperty("asking").GetInt32()}")];
        Assert.Equal(["calling O1 analyze_dump", "called O1", "calling O2 get_finding", "called O2", "asking 1"], progress);

        // The follow-up cites what the first question showed, without calling again, after all that was sent before.
        Assert.Empty(next.GetProperty("steps").EnumerateArray());
        string[] before = Messages(answered);
        string[] after = Messages(next);
        Assert.Equal(before, after[..before.Length]);
        Assert.StartsWith("Next question: And what should I do?", after[before.Length], StringComparison.Ordinal);
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public async Task A_conversation_continues_only_with_its_own_terms_and_ends_with_the_dump()
    {
        string dump = HostCorpusTests.Dump("idle.net11.0");
        await using HostProcess host = HostProcess.Start(HostProtocolTests.NoAIEnvironment);
        (string handle, _) = await OpenAndAnalyzeAsync(host, dump);
        string answer = """{"answer":{"text":"The results cannot tell.","citations":["O1"],"cannotTell":true},"statements":[],"nextCapture":[]}""";
        await using FakeModelServer server = await FakeModelServer.StartAsync(answer);
        string endpoint = server.Address.ToString();

        Assert.Contains("no conversation", await MessageAsync(host, new { handle, question = "Why?", @continue = true, maxToolCalls = 0, endpoint, send = true }), StringComparison.Ordinal);
        await host.ResultAsync("ask", new { handle, question = "Why?", maxToolCalls = 0, endpoint, send = true });
        Assert.Contains("privacy settings it started with", await MessageAsync(host, new { handle, question = "Why?", @continue = true, includePaths = true, maxToolCalls = 0, endpoint, send = true }), StringComparison.Ordinal);
        Assert.Contains("Only a new conversation can be prepared", await MessageAsync(host, new { handle, question = "Why?", @continue = true, endpoint }), StringComparison.Ordinal);
        Assert.Equal("complete", (await host.ResultAsync("ask", new { handle, question = "Why not?", @continue = true, maxToolCalls = 0, endpoint, send = true })).GetProperty("status").GetString());

        await host.ResultAsync("close", new { handle });

        Assert.Contains("analyze the dump first", await MessageAsync(host, new { handle, question = "Why?", @continue = true, maxToolCalls = 0, endpoint, send = true }), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"question":" "}""", "question is empty")]
    [InlineData("""{"question":"Why?","maxToolCalls":25}""", "maxToolCalls must be from 0 to 24")]
    [InlineData("""{"question":"Why?","place":{"kind":"object","value":"the cache"}}""", "place: An object is named by its address")]
    [InlineData("""{"question":"Why?","place":{"kind":"thread","value":"main"}}""", "place: A thread is named by its managed thread ID")]
    [InlineData("""{"question":"Why?","endpoint":"https://example.com/v1"}""", "not to example.com")]
    public async Task A_question_the_host_cannot_ask_is_refused_with_why(string parameters, string message)
    {
        string dump = HostCorpusTests.Dump("idle.net11.0");
        HostProcess host = fixture.Host;
        (string handle, _) = await OpenAndAnalyzeAsync(host, dump);
        var given = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(parameters)!;
        given["handle"] = JsonSerializer.SerializeToElement(handle);

        Assert.Contains(message, await MessageAsync(host, given), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_question_about_a_dump_at_a_time_and_stopping_it_stops_waiting_for_the_model()
    {
        string dump = HostCorpusTests.Dump("idle.net11.0");
        await using HostProcess host = HostProcess.Start(HostProtocolTests.NoAIEnvironment);
        (string handle, _) = await OpenAndAnalyzeAsync(host, dump);

        // Takes the connection and never answers, like a model that is still thinking.
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        string endpoint = $"http://127.0.0.1:{((IPEndPoint)silent.LocalEndpoint).Port}";
        var stopwatch = Stopwatch.StartNew();
        long asking = await host.SendAsync("ask", new { handle, question = "Why?", maxToolCalls = 0, endpoint, send = true });
        while (!host.Notifications.Any(n => n.GetProperty("method").GetString() == "ask/progress" && n.GetProperty("params").GetProperty("asking").ValueKind == JsonValueKind.Number))
        {
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(60), "The question never reached the model.");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        string refused = await MessageAsync(host, new { handle, question = "Why not?", maxToolCalls = 0, endpoint, send = true });
        await host.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", method = EngineProtocol.CancelRequest, @params = new { id = asking } }));
        JsonElement stopped = await host.AnswerAsync(asking);

        Assert.Contains("still being answered", refused, StringComparison.Ordinal);
        Assert.Equal("cancelled", stopped.GetProperty("error").GetProperty("data").GetProperty("code").GetString());
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(90), $"The request ended after {stopwatch.Elapsed}.");
        Assert.Equal("not-sent", (await host.ResultAsync("ask", new { handle, question = "Why?", endpoint = Unreachable })).GetProperty("status").GetString());
    }

    private static async Task<(string Handle, JsonElement Report)> OpenAndAnalyzeAsync(HostProcess host, string dump)
    {
        string handle = (await host.ResultAsync("open", new { path = dump })).GetProperty("handle").GetString()!;
        return (handle, await host.ResultAsync("analyze", new { handle }));
    }

    private static async Task<string> MessageAsync(HostProcess host, object parameters) =>
        (await host.ErrorAsync("ask", parameters)).GetProperty("message").GetString()!;

    private static string[] Messages(JsonElement investigation) =>
        [.. investigation.GetProperty("sent").GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("text").GetString()!)];

    private static async Task<JsonElement> DryRunWithCliAsync(string dump, params string[] options)
    {
        var start = new ProcessStartInfo(HostProcess.Executable) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in (string[])["investigate", dump, .. options, "--dry-run", "--json", "--offline", "--endpoint", Unreachable])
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
        Assert.True(process.ExitCode == 0, $"investigate --dry-run exited with {process.ExitCode}: {await error}");
        return JsonElement.Parse(output);
    }
}
