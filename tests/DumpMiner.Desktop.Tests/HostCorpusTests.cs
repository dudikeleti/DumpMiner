// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Engine;

namespace DumpMiner.Tests.Desktop;

/// <summary>The host on the generated dump corpus: the same analysis as the command-line tool, its progress, and engines that fail.</summary>
public sealed class HostCorpusTests(HostFixture fixture) : IClassFixture<HostFixture>
{
    private const string CorpusVariable = "DUMPMINER_CORPUS";

    // The cases of one runtime: the command-line tool's own tests cover every case, and this compares the host with it.
    public static TheoryData<string> Cases()
    {
        var data = new TheoryData<string>();
        foreach (string id in CorpusDumps().Select(d => Path.GetFileName(Path.GetDirectoryName(d))!).Where(id => id.EndsWith(".net11.0", StringComparison.Ordinal)))
        {
            data.Add(id);
        }

        if (data.Count == 0)
        {
            data.Add("(no corpus)");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task The_analysis_is_the_command_line_tools_and_its_progress_comes_first_in_rule_order(string id)
    {
        string dump = CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == id) ?? throw SkipNoCorpus();
        HostProcess host = fixture.Host;
        string handle = (await host.ResultAsync("open", new { path = dump })).GetProperty("handle").GetString()!;

        long request = await host.SendAsync("analyze", new { handle });
        JsonElement report = (await host.AnswerAsync(request)).GetProperty("result");

        // The host writes progress before the answer, and the test reads its output in order.
        JsonElement[] progress = [.. host.Notifications.Select(n => n.GetProperty("params")).Where(p => p.GetProperty("requestId").GetInt64() == request)];
        JsonElement cli = await AnalyzeWithCliAsync(dump);

        Assert.Equal(cli.GetProperty("status").GetString(), report.GetProperty("status").GetString());
        Assert.Equal(cli.GetProperty("verdict").GetProperty("kind").GetString(), report.GetProperty("verdict").GetProperty("kind").GetString());
        Assert.Equal(cli.GetProperty("verdict").GetProperty("text").GetString(), report.GetProperty("verdict").GetProperty("text").GetString());
        Assert.Equal(Outcomes(cli), Outcomes(report));

        Assert.All(progress, p => Assert.Equal(handle, p.GetProperty("handle").GetString()));
        Assert.Equal(
            report.GetProperty("rules").EnumerateArray().Select(r => r.GetProperty("ruleId").GetString()),
            progress.Where(p => p.GetProperty("run").ValueKind == JsonValueKind.Object).Select(p => p.GetProperty("run").GetProperty("ruleId").GetString()));
        JsonElement[] stages = [.. progress.Where(p => p.GetProperty("verdict").ValueKind == JsonValueKind.Object)];
        Assert.NotEmpty(stages);
        Assert.Equal(report.GetProperty("verdict").GetProperty("kind").GetString(), stages[^1].GetProperty("verdict").GetProperty("kind").GetString());

        await host.ResultAsync("close", new { handle });
        Assert.Equal("unknown-handle", (await host.ErrorAsync("threads", new { handle })).GetProperty("data").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Engine_methods_return_the_engines_documents()
    {
        string dump = Dump("deadlock.net11.0");
        HostProcess host = fixture.Host;
        string handle = (await host.ResultAsync("open", new { path = dump })).GetProperty("handle").GetString()!;

        JsonElement threads = await host.ResultAsync("threads", new { handle });
        JsonElement types = await host.ResultAsync("types", new { handle, top = 5 });
        JsonElement largest = types.GetProperty("types").GetProperty("items")[0];
        JsonElement objects = await host.ResultAsync("objects", new { handle, type = largest.GetProperty("type").GetString(), top = 3 });
        string address = objects.GetProperty("objects").GetProperty("items")[0].GetProperty("address").GetString()!;
        JsonElement referrers = await host.ResultAsync("referrers", new { handle, address, top = 5 });
        JsonElement cliReferrers = await RunCliAsync(["referrers", dump, address, "--top", "5", "--json", "--offline"]);
        JsonElement bad = await host.ErrorAsync("types", new { handle, top = -1 });

        Assert.Equal("complete", threads.GetProperty("status").GetString());
        Assert.True(threads.GetProperty("groups").GetArrayLength() > 0);
        Assert.InRange(types.GetProperty("types").GetProperty("items").GetArrayLength(), 1, 5);
        Assert.Equal(largest.GetProperty("count").GetInt64(), objects.GetProperty("objects").GetProperty("total").GetInt64());
        Assert.InRange(objects.GetProperty("objects").GetProperty("items").GetArrayLength(), 1, 3);
        Assert.Equal(address, referrers.GetProperty("target").GetProperty("address").GetString());
        Assert.True(JsonElement.DeepEquals(cliReferrers.GetProperty("referrers"), referrers.GetProperty("referrers")));
        Assert.Equal(JsonRpc.InvalidParams, bad.GetProperty("code").GetInt32());
        await host.ResultAsync("close", new { handle });
    }

    [Fact]
    public async Task The_explorers_engine_methods_read_methods_code_heap_lists_and_compare_objects()
    {
        string dump = Dump("deadlock.net11.0");
        HostProcess host = fixture.Host;
        string handle = (await host.ResultAsync("open", new { path = dump })).GetProperty("handle").GetString()!;
        JsonElement frame = (await host.ResultAsync("threads", new { handle })).GetProperty("groups").EnumerateArray()
            .SelectMany(g => g.GetProperty("frames").EnumerateArray())
            .First(f => f.GetProperty("name").GetString() == "DumpMiner.Corpus.Scenarios.Banking.Ledger.Transfer");
        string ip = frame.GetProperty("instructionPointer").GetString()!;

        JsonElement method = await host.ResultAsync("method", new { handle, address = ip });
        JsonElement code = await host.ResultAsync("decompile", new { handle, target = ip });
        JsonElement unknown = await host.ErrorAsync("method", new { handle, address = "0x10" });

        Assert.Equal("DumpMiner.Corpus.Scenarios.Banking.Ledger.Transfer", method.GetProperty("method").GetProperty("name").GetString());
        Assert.NotEmpty(method.GetProperty("il").GetProperty("instructions").EnumerateArray());
        // The module's image may be missing from a heap dump and from this machine: the host says what the tool says.
        JsonElement cli = await RunCliAsync(["decompile", dump, ip, "--json", "--offline"]);
        Assert.Equal(cli.GetProperty("status").GetString(), code.GetProperty("status").GetString());
        Assert.True(JsonElement.DeepEquals(cli.GetProperty("code"), code.GetProperty("code")));
        Assert.Equal("unknown-method", unknown.GetProperty("data").GetProperty("code").GetString());

        JsonElement usages = await host.ResultAsync("usages", new { handle, target = "DumpMiner.Corpus.Scenarios.Banking.Account.Name", skip = 0, top = 1 });
        JsonElement cliUsages = await RunCliAsync(["usages", dump, "DumpMiner.Corpus.Scenarios.Banking.Account.Name", "--top", "1", "--json", "--offline"]);
        Assert.True(JsonElement.DeepEquals(cliUsages.GetProperty("members"), usages.GetProperty("members")));
        Assert.Equal(1, usages.GetProperty("members")[0].GetProperty("sets").GetProperty("total").GetInt32());

        int thread = (await host.ResultAsync("locks", new { handle })).GetProperty("locks").GetProperty("items")[0].GetProperty("owner").GetProperty("managedThreadId").GetInt32();
        JsonElement stack = await host.ResultAsync("stack", new { handle, thread });
        JsonElement cliStack = await RunCliAsync(["stack", dump, "--thread", thread.ToString(CultureInfo.InvariantCulture), "--json", "--offline"]);
        Assert.True(JsonElement.DeepEquals(cliStack.GetProperty("frames"), stack.GetProperty("frames")));
        Assert.Equal("unknown-thread", (await host.ErrorAsync("stack", new { handle, thread = 99999 })).GetProperty("data").GetProperty("code").GetString());
        foreach (string list in (string[])["handles", "finalizer", "segments", "exceptions"])
        {
            Assert.Equal("complete", (await host.ResultAsync(list, new { handle })).GetProperty("status").GetString());
        }

        string[] accounts = [.. (await host.ResultAsync("objects", new { handle, type = "DumpMiner.Corpus.Scenarios.Banking.Account", top = 2 }))
            .GetProperty("objects").GetProperty("items").EnumerateArray().Select(o => o.GetProperty("address").GetString()!)];
        JsonElement same = await host.ResultAsync("compare-objects", new { handle, left = accounts[0], right = accounts[0] });
        JsonElement pair = await host.ResultAsync("compare-objects", new { handle, left = accounts[0], right = accounts[1] });
        Assert.True(same.GetProperty("equal").GetBoolean());
        Assert.True(pair.GetProperty("sameType").GetBoolean());
        Assert.Equal("fields", pair.GetProperty("compared").GetString());

        await host.ResultAsync("close", new { handle });
    }

    [Fact]
    public async Task A_ready_made_query_answers_as_the_command_line_tools_and_a_group_leads_to_its_objects()
    {
        string dump = Dump("stored-orders.net11.0");
        HostProcess host = fixture.Host;
        string handle = (await host.ResultAsync("open", new { path = dump })).GetProperty("handle").GetString()!;
        using JsonDocument labels = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(dump)!, "labels.json"), TestContext.Current.CancellationToken));
        JsonElement[] asked = [.. labels.RootElement.GetProperty("facts").GetProperty("queries").EnumerateArray().Select(q => q.GetProperty("query")).Where(q => q.TryGetProperty("ready", out _))];
        Assert.NotEmpty(asked);

        int groups = 0;
        foreach (JsonElement question in asked)
        {
            string ready = question.GetProperty("ready").GetString()!;
            string[] set = [.. question.GetProperty("set").EnumerateObject().Select(p => $"{p.Name}={(p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText())}")];
            JsonElement result = (await host.ResultAsync("readyQuery", new { handle, ready, set, top = 20 })).GetProperty("result");
            JsonElement cli = (await RunCliAsync(["query", dump, "--ready", ready, .. set.SelectMany(s => new[] { "--set", s }), "--top", "20", "--json", "--offline"])).GetProperty("result");
            Assert.True(JsonElement.DeepEquals(cli, result), $"{ready} {string.Join(' ', set)}");

            JsonElement[] listed = result.GetProperty("groups") is { ValueKind: JsonValueKind.Object } answer ? [.. answer.GetProperty("items").EnumerateArray()] : [];
            foreach (JsonElement group in listed)
            {
                JsonElement members = (await host.ResultAsync("readyQuery", new { handle, ready, set, group, top = 1 })).GetProperty("result");
                Assert.True(JsonElement.DeepEquals(group.GetProperty("objects").GetProperty("count"), members.GetProperty("matched").GetProperty("count")), $"{ready}: {group}");
                groups++;
            }
        }

        Assert.True(groups > 10, $"Only {groups} groups were followed.");
    }

    [Fact]
    public async Task What_a_ready_made_query_cannot_be_asked_is_refused_with_the_choices()
    {
        string dump = Dump("stored-orders.net11.0");
        HostProcess host = fixture.Host;
        string handle = (await host.ResultAsync("open", new { path = dump })).GetProperty("handle").GetString()!;
        string[] byStatus = ["type=DumpMiner.Corpus.Scenarios.Marketplace.Order", "field=Status"];
        string[] byState = [byStatus[0], "field=State"];
        string[] none = ["items=0"];
        JsonElement answer = await host.ResultAsync("readyQuery", new { handle, ready = "group-by-field", set = byStatus, top = 1 });
        JsonElement group = answer.GetProperty("result").GetProperty("groups").GetProperty("items")[0];
        var keyless = new { keys = Array.Empty<object>(), objects = group.GetProperty("objects"), example = group.GetProperty("example") };

        Assert.Contains("There are objects-by-field, group-by-field", await RefusedAsync(new { handle, ready = "all-objects" }), StringComparison.Ordinal);
        Assert.Contains("needs type, field", await RefusedAsync(new { handle, ready = "group-by-field" }), StringComparison.Ordinal);
        Assert.Contains("must be a whole number of 1 or more", await RefusedAsync(new { handle, ready = "biggest-collections", set = none }), StringComparison.Ordinal);
        Assert.Contains("Status", await RefusedAsync(new { handle, ready = "group-by-field", set = byState }), StringComparison.Ordinal);
        Assert.Contains("is no group", await RefusedAsync(new { handle, ready = "group-by-field", set = byStatus, group = keyless }), StringComparison.Ordinal);
        Assert.Contains("is no group", await RefusedAsync(new { handle, ready = "biggest-collections", group }), StringComparison.Ordinal);

        async Task<string> RefusedAsync(object parameters)
        {
            JsonElement error = await host.ErrorAsync("readyQuery", parameters);
            Assert.Equal(JsonRpc.InvalidParams, error.GetProperty("code").GetInt32());
            Assert.Equal("invalid-arguments", error.GetProperty("data").GetProperty("code").GetString());
            return error.GetProperty("message").GetString()!;
        }
    }

    [Fact]
    public async Task Saving_writes_new_files_in_new_folders_inside_the_one_the_user_chose()
    {
        string dump = Dump("deadlock.net11.0");
        HostProcess host = fixture.Host;
        string handle = (await host.ResultAsync("open", new { path = dump })).GetProperty("handle").GetString()!;
        string chosen = Directory.CreateTempSubdirectory("dumpminer-host-save-").FullName;
        try
        {
            string address = (await host.ResultAsync("objects", new { handle, type = "DumpMiner.Corpus.Scenarios.Banking.Account", top = 1 }))
                .GetProperty("objects").GetProperty("items")[0].GetProperty("address").GetString()!;

            JsonElement first = await host.ResultAsync("saveObject", new { handle, address, folder = chosen });
            JsonElement second = await host.ResultAsync("saveObject", new { handle, address, folder = chosen });
            JsonElement modules = await host.ResultAsync("saveModules", new { handle, folder = chosen, names = (string[])["DumpMiner.Corpus"] });
            JsonElement direct = await host.ErrorAsync("object", new { handle, address, save = new { path = Path.Combine(chosen, "x.bin") } });
            JsonElement relative = await host.ErrorAsync("saveObject", new { handle, address, folder = "saved" });

            string firstFile = first.GetProperty("saved").GetProperty("path").GetString()!;
            string secondFile = second.GetProperty("saved").GetProperty("path").GetString()!;
            Assert.Equal(Path.Combine(chosen, "dump-objects"), Path.GetDirectoryName(firstFile));
            Assert.Equal(Path.GetDirectoryName(firstFile), Path.GetDirectoryName(secondFile));
            Assert.NotEqual(firstFile, secondFile);
            Assert.Equal(first.GetProperty("saved").GetProperty("bytes").GetInt64(), new FileInfo(secondFile).Length);
            string extracted = modules.GetProperty("extractions")[0].GetProperty("outputPath").GetString()!;
            Assert.Equal(Path.Combine(chosen, "dump-modules"), Path.GetDirectoryName(extracted));
            Assert.True(File.Exists(extracted));
            Assert.Equal(JsonRpc.InvalidParams, direct.GetProperty("code").GetInt32());
            Assert.False(File.Exists(Path.Combine(chosen, "x.bin")));
            Assert.Equal(JsonRpc.InvalidParams, relative.GetProperty("code").GetInt32());
        }
        finally
        {
            await host.ResultAsync("close", new { handle });
            Directory.Delete(chosen, recursive: true);
        }
    }

    [Fact]
    public async Task Memory_is_read_as_the_cli_reads_it_and_saved_beside_the_dumps_objects()
    {
        string dump = Dump("deadlock.net11.0");
        HostProcess host = fixture.Host;
        string handle = (await host.ResultAsync("open", new { path = dump })).GetProperty("handle").GetString()!;
        string chosen = Directory.CreateTempSubdirectory("dumpminer-host-memory-").FullName;
        try
        {
            string address = (await host.ResultAsync("objects", new { handle, type = "System.String", top = 1 }))
                .GetProperty("objects").GetProperty("items")[0].GetProperty("address").GetString()!;

            JsonElement read = await host.ResultAsync("read-memory", new { handle, address, length = 48, unit = "pointers" });
            JsonElement cli = await RunCliAsync(["read", dump, address, "--length", "48", "--unit", "pointers", "--json", "--offline"]);
            Assert.True(JsonElement.DeepEquals(cli.GetProperty("rows"), read.GetProperty("rows")));
            Assert.True(JsonElement.DeepEquals(cli.GetProperty("symbols"), read.GetProperty("symbols")));

            JsonElement saved = await host.ResultAsync("saveMemory", new { handle, address, length = 48, folder = chosen });
            JsonElement direct = await host.ErrorAsync("read-memory", new { handle, address, length = 48, save = new { path = Path.Combine(chosen, "x.bin") } });
            JsonElement unreadable = await host.ErrorAsync("saveMemory", new { handle, address = "0x1000", length = 16, folder = chosen });
            JsonElement filled = await host.ResultAsync("saveMemory", new { handle, address = "0x1000", length = 16, folder = chosen, fillUnreadable = true });

            string file = saved.GetProperty("saved").GetProperty("path").GetString()!;
            Assert.Equal(Path.Combine(chosen, "dump-objects", $"{address}-48-bytes.bin"), file);
            Assert.Equal(
                cli.GetProperty("rows").EnumerateArray().SelectMany(r => r.GetProperty("values").EnumerateArray()).SelectMany(v => Convert.FromHexString(v.GetString()!).Reverse()),
                File.ReadAllBytes(file));
            Assert.Equal(JsonRpc.InvalidParams, direct.GetProperty("code").GetInt32());
            Assert.False(File.Exists(Path.Combine(chosen, "x.bin")));
            Assert.Equal("invalid-arguments", unreadable.GetProperty("data").GetProperty("code").GetString());
            Assert.Equal(new byte[16], File.ReadAllBytes(filled.GetProperty("saved").GetProperty("path").GetString()!));
        }
        finally
        {
            await host.ResultAsync("close", new { handle });
            Directory.Delete(chosen, recursive: true);
        }
    }

    [Fact]
    public async Task An_open_dump_says_why_a_comparison_would_leave_it_out_as_diff_does()
    {
        string full = Dump("deadlock.net11.0");
        string mini = Dump("deadlock.net11.0", "dump.mini.dmp");
        Assert.SkipUnless(File.Exists(mini), "The corpus has no minidump of deadlock.net11.0.");
        HostProcess host = fixture.Host;
        JsonElement opened = await host.ResultAsync("open", new { path = full });
        JsonElement openedMini = await host.ResultAsync("open", new { path = mini });
        try
        {
            Assert.Equal(JsonValueKind.Null, opened.GetProperty("notCompared").ValueKind);
            JsonElement shortfall = openedMini.GetProperty("notCompared");
            Assert.Equal("heap-not-in-dump", shortfall.GetProperty("reason").GetString());
            Assert.Equal("the dump does not hold the whole managed heap, so a heap walk can miss objects", shortfall.GetProperty("because").GetString());
            Assert.Equal($"To compare it, {HeapState.FullDumpInstruction}.", shortfall.GetProperty("remedy").GetString());

            // The comparison leaves it out for the same reason.
            JsonElement report = await host.ResultAsync(
                "diff", new { handles = new[] { opened.GetProperty("handle").GetString(), openedMini.GetProperty("handle").GetString() } });
            Assert.Equal("heap-not-in-dump", report.GetProperty("dumps")[1].GetProperty("reasonCode").GetString());
            Assert.Equal(
                $"It was not compared because {shortfall.GetProperty("because").GetString()}. {shortfall.GetProperty("remedy").GetString()}",
                report.GetProperty("dumps")[1].GetProperty("note").GetString());
        }
        finally
        {
            await host.ResultAsync("close", new { handle = opened.GetProperty("handle").GetString() });
            await host.ResultAsync("close", new { handle = openedMini.GetProperty("handle").GetString() });
        }
    }

    [Fact]
    public async Task The_dumps_beside_an_open_dump_are_the_other_dumps_in_its_folder()
    {
        string step1 = SeriesDump("event-subscriber-growth.net11.0", "step1.dmp");
        HostProcess host = fixture.Host;
        string handle = (await host.ResultAsync("open", new { path = step1 })).GetProperty("handle").GetString()!;

        JsonElement beside = await host.ResultAsync("dumpsBeside", new { handle });

        Assert.Equal(Path.GetDirectoryName(step1), beside.GetProperty("folder").GetString());
        Assert.Equal(step1, beside.GetProperty("dump").GetProperty("path").GetString());
        Assert.Equal(
            ["after-fix.dmp", "step2.dmp", "step3.dmp"],
            beside.GetProperty("dumps").EnumerateArray().Select(d => Path.GetFileName(d.GetProperty("path").GetString()!)).Order(StringComparer.Ordinal));
        Assert.All(beside.GetProperty("dumps").EnumerateArray(), d => Assert.True(d.GetProperty("bytes").GetInt64() > 0));
        Assert.False(beside.GetProperty("truncated").GetBoolean());
        await host.ResultAsync("close", new { handle });
        Assert.Equal("unknown-handle", (await host.ErrorAsync("dumpsBeside", new { handle })).GetProperty("data").GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_reproduce_runs_the_crash_frames_again_where_a_sandbox_can_be_made_and_says_why_not_elsewhere()
    {
        string dump = Dump("unhandled-exception.net11.0");
        HostProcess host = fixture.Host;
        string handle = (await host.ResultAsync("open", new { path = dump })).GetProperty("handle").GetString()!;

        JsonElement report = await host.ResultAsync("reproduce", new { handle, timeLimitSeconds = 60 });

        JsonElement sandbox = report.GetProperty("sandbox");
        JsonElement failing = report.GetProperty("frames")[0];
        Assert.Equal("Apply", failing.GetProperty("method").GetProperty("name").GetString()!.Split('.')[^1]);
        // Arguments are read from the stack of x64 dumps only; elsewhere the frame cannot run, sandbox or not.
        bool x64 = report.GetProperty("dump").GetProperty("architecture").GetString() == "X64";
        if (sandbox.GetProperty("kind").ValueKind == JsonValueKind.Null)
        {
            Assert.False(Environment.GetEnvironmentVariable("DUMPMINER_REQUIRE_SANDBOX") == "1", sandbox.GetProperty("unavailable").GetString());
            Assert.Equal(("failed", "sandbox-unavailable", false), (report.GetProperty("status").GetString(), report.GetProperty("reasonCode").GetString(), report.GetProperty("reproduced").GetBoolean()));
            Assert.False(string.IsNullOrWhiteSpace(sandbox.GetProperty("unavailable").GetString()));
            Assert.Equal(x64 ? "not-run" : "arguments-unavailable", failing.GetProperty("outcome").GetString());
        }
        else if (x64)
        {
            Assert.True(report.GetProperty("reproduced").GetBoolean(), report.GetRawText());
            Assert.Equal("reproduced", failing.GetProperty("outcome").GetString());
        }
        else
        {
            Assert.Equal("arguments-unavailable", failing.GetProperty("outcome").GetString());
        }

        Assert.Equal("invalid-arguments", (await host.ErrorAsync("reproduce", new { handle, timeLimitSeconds = 0 })).GetProperty("data").GetProperty("code").GetString());
        await host.ResultAsync("close", new { handle });
    }

    [Fact]
    public async Task A_diff_of_open_dumps_is_the_command_line_tools()
    {
        string[] dumps = [.. Enumerable.Range(1, 3).Select(step => SeriesDump("event-subscriber-growth.net11.0", $"step{step}.dmp"))];
        HostProcess host = fixture.Host;
        string[] handles = [.. await Task.WhenAll(dumps.Select(async dump => (await host.ResultAsync("open", new { path = dump })).GetProperty("handle").GetString()!))];

        JsonElement report = await host.ResultAsync("diff", new { handles });
        JsonElement typesOnly = await host.ResultAsync("diff", new { handles, owners = false, top = 5 });
        JsonElement cli = await RunCliAsync(["diff", .. dumps, "--json", "--offline"]);

        Assert.Equal("complete", report.GetProperty("status").GetString());
        Assert.Equal(cli.GetProperty("verdict").GetProperty("text").GetString(), report.GetProperty("verdict").GetProperty("text").GetString());
        Assert.Equal(cli.GetProperty("sameProcess").GetRawText(), report.GetProperty("sameProcess").GetRawText());
        Assert.Equal(dumps, report.GetProperty("dumps").EnumerateArray().Select(d => d.GetProperty("dump").GetProperty("path").GetString()));
        Assert.Equal(Changes(cli, "types", "type"), Changes(report, "types", "type"));
        Assert.Equal(Changes(cli, "owners", "signature"), Changes(report, "owners", "signature"));
        Assert.Contains(Changes(report, "types", "type"), change => change.StartsWith("DumpMiner.Corpus.Scenarios.Dashboards.TileWidget growing", StringComparison.Ordinal));

        Assert.Equal(JsonValueKind.Null, typesOnly.GetProperty("owners").ValueKind);
        Assert.InRange(typesOnly.GetProperty("types").GetProperty("items").GetArrayLength(), 1, 5);
        Assert.Equal(Changes(report, "types", "type").Take(5), Changes(typesOnly, "types", "type"));
        foreach (string handle in handles)
        {
            await host.ResultAsync("close", new { handle });
        }
    }

    [Fact]
    public async Task An_unknown_rule_is_refused()
    {
        HostProcess host = fixture.Host;
        string handle = (await host.ResultAsync("open", new { path = Dump("deadlock.net11.0") })).GetProperty("handle").GetString()!;

        JsonElement error = await host.ErrorAsync("analyze", new { handle, rules = (string[])["DM9999"] });

        Assert.Equal("unknown-rule", error.GetProperty("data").GetProperty("code").GetString());
        await host.ResultAsync("close", new { handle });
    }

    [Fact]
    public async Task Past_the_open_dump_limit_the_dump_used_least_recently_is_closed()
    {
        string[] dumps = [Dump("deadlock.net11.0", "dump.mini.dmp"), Dump("busy-lock.net11.0", "dump.mini.dmp")];
        await using HostProcess host = HostProcess.Start(options: ["--max-open-dumps", "1"]);

        string first = (await host.ResultAsync("open", new { path = dumps[0] })).GetProperty("handle").GetString()!;
        string second = (await host.ResultAsync("open", new { path = dumps[1] })).GetProperty("handle").GetString()!;
        JsonElement closed = await host.ErrorAsync("threads", new { handle = first });

        Assert.Equal("unknown-handle", closed.GetProperty("data").GetProperty("code").GetString());
        Assert.Contains("too many were open", closed.GetProperty("data").GetProperty("hint").GetString(), StringComparison.Ordinal);
        Assert.Equal("complete", (await host.ResultAsync("threads", new { handle = second })).GetProperty("status").GetString());
    }

    [Fact]
    public async Task An_engine_that_crashes_leaves_a_partial_report_and_the_dump_open()
    {
        string dump = Dump("deadlock.net11.0");
        string firstRule = AnalysisRunner.CreateDefault().Rules.First().Id;
        await using HostProcess host = HostProcess.Start(new Dictionary<string, string?> { [EngineProtocol.CrashOnVariable] = firstRule });
        string handle = (await host.ResultAsync("open", new { path = dump })).GetProperty("handle").GetString()!;

        JsonElement report = await host.ResultAsync("analyze", new { handle });
        JsonElement threads = await host.ResultAsync("threads", new { handle });

        JsonElement[] rules = [.. report.GetProperty("rules").EnumerateArray()];
        Assert.Equal(AnalysisRunner.CreateDefault().Rules.Count(), rules.Length);
        Assert.Equal(firstRule, rules[0].GetProperty("ruleId").GetString());
        Assert.NotEqual("cancelled", rules[0].GetProperty("outcome").GetString());
        Assert.Equal("failed", rules[1].GetProperty("outcome").GetString());
        Assert.All(rules.Skip(1), r => Assert.Equal("engine-crashed", r.GetProperty("reasonCode").GetString()));
        Assert.Equal("complete", threads.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Dumps_analyse_at_the_same_time_in_engines_of_their_own_and_each_analysis_can_be_cancelled()
    {
        string[] dumps = [Dump("deadlock.net11.0"), Dump("unhandled-exception.net11.0")];
        string firstRule = AnalysisRunner.CreateDefault().Rules.First().Id;
        await using HostProcess host = HostProcess.Start(new Dictionary<string, string?> { [EngineProtocol.HangOnVariable] = firstRule });
        string[] handles = await Task.WhenAll(dumps.Select(async d => (await host.ResultAsync("open", new { path = d })).GetProperty("handle").GetString()!));

        // Each engine hangs on the first rule and ignores cancellation, so both engines report the hang only when the
        // host runs the two analyses at the same time.
        long[] requests = await Task.WhenAll(handles.Select(h => host.SendAsync("analyze", new { handle = h })));
        var watch = Stopwatch.StartNew();
        while (Enumerable.Count(host.Errors, line => line.StartsWith(EngineProtocol.HangOnVariable, StringComparison.Ordinal)) < 2)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), "The engines never both reached the rule they hang on.");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        foreach (long request in requests)
        {
            await host.WriteLineAsync($$$"""{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":{{{request}}}}}""");
        }

        JsonElement[] reports = await Task.WhenAll(requests.Select(async r => (await host.AnswerAsync(r)).GetProperty("result")));

        Assert.Equal(2, handles.Distinct().Count());
        Assert.All(reports, report =>
        {
            JsonElement[] rules = [.. report.GetProperty("rules").EnumerateArray()];
            Assert.Equal(firstRule, rules[0].GetProperty("ruleId").GetString());
            Assert.All(rules.Skip(1), r => Assert.Equal("cancelled", r.GetProperty("outcome").GetString()));
        });
    }

    [Fact]
    public async Task Quick_requests_go_to_a_second_engine_while_the_first_runs_a_long_one()
    {
        string dump = Dump("deadlock.net11.0");
        await using HostProcess host = HostProcess.Start(new Dictionary<string, string?> { [EngineProtocol.HangOnVariable] = EngineProtocol.Analyze });
        string handle = (await host.ResultAsync("open", new { path = dump })).GetProperty("handle").GetString()!;

        // While the dump's engine is free, a quick request runs on it.
        JsonElement locks = await host.ResultAsync("locks", new { handle });
        Assert.DoesNotContain(host.Errors, line => line.Contains("second engine", StringComparison.Ordinal));

        // The engine hangs on the analysis, as a long heap stage keeps it busy; a long request waits behind it.
        long analysis = await host.SendAsync("analyze", new { handle });
        await host.ErrorLineAsync(EngineProtocol.HangOnVariable, TimeSpan.FromMinutes(1));
        Task<JsonElement> types = host.AnswerAsync(await host.SendAsync("types", new { handle }));

        int thread = locks.GetProperty("locks").GetProperty("items")[0].GetProperty("owner").GetProperty("managedThreadId").GetInt32();
        JsonElement threads = await host.ResultAsync("threads", new { handle });
        JsonElement stack = await host.ResultAsync("stack", new { handle, thread });
        JsonElement locksAgain = await host.ResultAsync("locks", new { handle });
        string address = locks.GetProperty("locks").GetProperty("items")[0].GetProperty("lockObject").GetProperty("address").GetString()!;
        JsonElement lockObject = await host.ResultAsync("object", new { handle, address });

        Assert.Equal("complete", threads.GetProperty("status").GetString());
        Assert.NotEmpty(stack.GetProperty("frames").GetProperty("items").EnumerateArray());
        Assert.True(JsonElement.DeepEquals(locks.GetProperty("locks"), locksAgain.GetProperty("locks")));
        Assert.Equal(address, lockObject.GetProperty("target").GetProperty("address").GetString());
        Assert.Single(host.Errors, line => line.Contains("Started a second engine", StringComparison.Ordinal));
        Assert.False(types.IsCompleted);

        // Closing ends both engines; the requests left on the first fail.
        await host.ResultAsync("close", new { handle });
        Assert.Equal("unknown-handle", (await host.AnswerAsync(analysis)).GetProperty("error").GetProperty("data").GetProperty("code").GetString());
        Assert.Equal("unknown-handle", (await types).GetProperty("error").GetProperty("data").GetProperty("code").GetString());
    }

    internal static IEnumerable<string> CorpusDumps() =>
        Environment.GetEnvironmentVariable(CorpusVariable) is { Length: > 0 } root
            ? Directory.EnumerateFiles(root, "dump.dmp", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            : [];

    internal static string Dump(string id, string file = "dump.dmp") =>
        CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == id) is { } dump
            ? Path.Combine(Path.GetDirectoryName(dump)!, file)
            : throw SkipNoCorpus();

    // A full path, as the host reports a dump's path: the corpus variable can mix separators, as on Windows runners.
    private static string SeriesDump(string id, string file) =>
        Environment.GetEnvironmentVariable(CorpusVariable) is { Length: > 0 } root && Path.GetFullPath(Path.Combine(root, id, file)) is var dump && File.Exists(dump)
            ? dump
            : throw SkipNoCorpus();

    // Each changed type or owner with whether it grew and its bytes in every dump.
    private static IEnumerable<string> Changes(JsonElement report, string list, string name) =>
        report.GetProperty(list).GetProperty("items").EnumerateArray().Select(item =>
            $"{item.GetProperty(name).GetString()} {(item.GetProperty("growing").GetBoolean() ? "growing" : "not growing")} {string.Join(',', item.GetProperty("bytes").EnumerateArray().Select(b => b.GetRawText()))}");

    private static IEnumerable<string> Outcomes(JsonElement report) =>
        report.GetProperty("rules").EnumerateArray().Select(r => $"{r.GetProperty("ruleId").GetString()} {r.GetProperty("outcome").GetString()}");

    private static readonly TimeSpan CliTimeLimit = TimeSpan.FromMinutes(5);

    private static Task<JsonElement> AnalyzeWithCliAsync(string dump) => RunCliAsync(["analyze", dump, "--json", "--offline"]);

    private static async Task<JsonElement> RunCliAsync(string[] arguments)
    {
        var start = new ProcessStartInfo(HostProcess.Executable) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        var error = new StringBuilder();
        process.ErrorDataReceived += (_, e) =>
        {
            lock (error)
            {
                error.AppendLine(e.Data);
            }
        };
        process.BeginErrorReadLine();
        string ErrorOutput()
        {
            lock (error)
            {
                return error.ToString();
            }
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(CliTimeLimit);
        try
        {
            string output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            JsonElement report = JsonElement.Parse(output);

            // 0 for a complete report and 1 for a partial one; 2 and 3 mean the command could not run.
            Assert.True(process.ExitCode == (report.GetProperty("status").GetString() == "complete" ? 0 : 1), $"{arguments[0]} exited with {process.ExitCode}: {ErrorOutput()}");
            return report;
        }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
            // Each case takes seconds; a command still running after minutes is stuck, and where it is stuck is the finding.
            string threads = await HungProcess.DescribeAsync(process);
            throw new TimeoutException($"dumpminer {string.Join(' ', arguments)} did not end within {CliTimeLimit.TotalMinutes} minutes.\nIts standard error:\n{ErrorOutput()}\n{threads}");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    private static Xunit.Sdk.SkipException SkipNoCorpus() => Xunit.Sdk.SkipException.ForSkip($"Set {CorpusVariable} to a generated corpus to run this test.");
}

/// <summary>One host for the corpus tests, as one app session would use it.</summary>
public sealed class HostFixture : IAsyncLifetime
{
    private HostProcess? _host;

    internal HostProcess Host => _host ??= HostProcess.Start();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }
}
