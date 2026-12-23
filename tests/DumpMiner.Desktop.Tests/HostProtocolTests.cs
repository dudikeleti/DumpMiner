// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Desktop;
using DumpMiner.Engine;

namespace DumpMiner.Tests.Desktop;

/// <summary>The host's protocol and its errors, without dumps.</summary>
public sealed partial class HostProtocolTests
{
    [Fact]
    public async Task Initialize_names_the_build_the_protocol_and_the_methods()
    {
        await using HostProcess host = HostProcess.Start();

        JsonElement info = await host.ResultAsync("initialize");

        Assert.Equal(ToolInfo.Current.Version, info.GetProperty("hostVersion").GetString());
        Assert.Equal(HostProtocol.Version, info.GetProperty("protocolVersion").GetString());
        Assert.Equal(AnalysisReport.CurrentSchemaVersion, info.GetProperty("schemaVersion").GetString());
        Assert.Equal(HostProtocol.Methods, info.GetProperty("methods").EnumerateArray().Select(m => m.GetString()));
    }

    [Theory]
    [InlineData("initialize")]
    [InlineData("rules")]
    [InlineData("queries")]
    public async Task Methods_without_parameters_refuse_parameters(string method)
    {
        await using HostProcess host = HostProcess.Start();

        JsonElement error = await host.ErrorAsync(method, new { unknown = true });

        Assert.Equal(JsonRpc.InvalidParams, error.GetProperty("code").GetInt32());
        Assert.Equal("invalid-arguments", Code(error));
    }

    [Fact]
    public async Task Rules_returns_the_catalog_of_this_version()
    {
        await using HostProcess host = HostProcess.Start();

        JsonElement catalog = await host.ResultAsync("rules");

        Assert.Equal(AnalysisRunner.CreateDefault().Rules.Select(r => r.Id), catalog.GetProperty("rules").EnumerateArray().Select(r => r.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task Lines_that_are_not_requests_get_errors_and_the_host_goes_on()
    {
        await using HostProcess host = HostProcess.Start();

        await host.WriteLineAsync("not json");
        await host.WriteLineAsync("""{"jsonrpc":"2.0","id":"no-method"}""");
        await host.WriteLineAsync("""{"jsonrpc":"2.0","method":"some/notification"}""");
        JsonElement unknown = await host.ErrorAsync("no-such-method");
        await host.ResultAsync("initialize");

        Assert.Equal(JsonRpc.MethodNotFound, unknown.GetProperty("code").GetInt32());
        Assert.Equal([JsonRpc.ParseError, JsonRpc.InvalidRequest], host.Unmatched.Select(m => m.GetProperty("error").GetProperty("code").GetInt32()).Order());
    }

    [Theory]
    [InlineData("""{"path":"dump.dmp"}""", "full path")]
    [InlineData("""{"path":"/dumps/app.dmp","unknown":true}""", "unknown")]
    [InlineData("""{"path":"/dumps/app.dmp","dacPath":"/dumps/libmscordaccore.so"}""", "dacPath")]
    [InlineData("""{}""", "path")]
    public async Task Open_refuses_parameters_that_are_not_valid(string parameters, string expected)
    {
        await using HostProcess host = HostProcess.Start();

        JsonElement error = await host.ErrorAsync("open", JsonElement.Parse(parameters));

        Assert.Equal(JsonRpc.InvalidParams, error.GetProperty("code").GetInt32());
        Assert.Equal("invalid-arguments", error.GetProperty("data").GetProperty("code").GetString());
        Assert.Contains(expected, error.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    public static TheoryData<string> NetworkPaths() => OperatingSystem.IsWindows()
        ? [@"\\server\share\app.dmp", "//server/share/app.dmp", @"\\?\UNC\server\share\app.dmp", @"\??\UNC\server\share\app.dmp", @"\\.\pipe\app", @"\\?\C:\dumps\app.dmp", @"C:dumps\app.dmp"]
        : ["//server/share/app.dmp"];

    [Theory]
    [MemberData(nameof(NetworkPaths))]
    public async Task Open_refuses_network_and_device_paths(string path)
    {
        await using HostProcess host = HostProcess.Start();

        JsonElement error = await host.ErrorAsync("open", new { path });

        Assert.Equal(JsonRpc.InvalidParams, error.GetProperty("code").GetInt32());
        Assert.Contains("on this machine", error.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Open_refuses_a_program_folder_that_is_no_folder_on_this_machine()
    {
        await using HostProcess host = HostProcess.Start();
        string path = typeof(HostProtocolTests).Assembly.Location;
        string missing = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}");

        JsonElement network = await host.ErrorAsync("open", new { path, programFolder = "//server/share/shop" });
        JsonElement noFolder = await host.ErrorAsync("open", new { path, programFolder = missing });
        JsonElement file = await host.ErrorAsync("open", new { path, programFolder = path });

        Assert.Equal(JsonRpc.InvalidParams, network.GetProperty("code").GetInt32());
        Assert.Contains("on this machine", network.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(("invalid-arguments", $"There is no folder {missing}."), (Code(noFolder), noFolder.GetProperty("message").GetString()));
        Assert.Equal(("invalid-arguments", $"{path} is a file, not the folder with the program's files."), (Code(file), file.GetProperty("message").GetString()));
    }

    [Fact]
    public async Task Open_reports_a_missing_dump_and_a_file_that_is_no_dump()
    {
        await using HostProcess host = HostProcess.Start();
        string missing = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.dmp");
        string notADump = typeof(HostProtocolTests).Assembly.Location;

        JsonElement folder = await host.ErrorAsync("open", new { path = Path.GetTempPath() });

        Assert.Equal("dump-not-found", Code(await host.ErrorAsync("open", new { path = missing })));
        JsonElement unreadable = await host.ErrorAsync("open", new { path = notADump });
        Assert.Equal("dump-unreadable", Code(unreadable));
        Assert.Equal("This file is not a memory dump: it does not start with a minidump, ELF core or Mach-O core header.", unreadable.GetProperty("message").GetString());
        Assert.Contains("Windows minidumps", unreadable.GetProperty("data").GetProperty("hint").GetString(), StringComparison.Ordinal);
        Assert.Equal("dump-not-found", Code(folder));
        Assert.StartsWith("This is a folder, not a dump: ", folder.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal("Name a dump file in it.", folder.GetProperty("data").GetProperty("hint").GetString());
    }

    [Fact]
    public async Task Running_out_of_memory_is_a_resource_limit_not_a_bug()
    {
        await using HostProcess host = HostProcess.Start(new Dictionary<string, string?> { [EngineProtocol.OutOfMemoryOnVariable] = EngineProtocol.Open });

        JsonElement error = await host.ErrorAsync("open", new { path = typeof(HostProtocolTests).Assembly.Location });

        Assert.Equal("resource-limit", Code(error));
        Assert.Equal("DumpMiner ran out of memory while it worked on the open request.", error.GetProperty("message").GetString());
        Assert.StartsWith("This is a limit of the machine, not a bug:", error.GetProperty("data").GetProperty("hint").GetString(), StringComparison.Ordinal);
        Assert.Equal(HostProtocol.Version, (await host.ResultAsync("initialize")).GetProperty("protocolVersion").GetString());
    }

    [Fact]
    public async Task DumpsIn_lists_the_dumps_of_a_folder_and_refuses_what_is_no_folder_here()
    {
        await using HostProcess host = HostProcess.Start();
        string folder = Directory.CreateTempSubdirectory("dumpminer-in-").FullName;
        try
        {
            string dump = Path.Combine(folder, "app.dmp");
            byte[] bytes = new byte[8192];
            BitConverter.TryWriteBytes(bytes, 0x504D_444Du);
            File.WriteAllBytes(dump, bytes);
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "not a dump");

            JsonElement list = await host.ResultAsync("dumpsIn", new { folder });
            JsonElement missing = await host.ErrorAsync("dumpsIn", new { folder = Path.Combine(folder, "missing") });
            JsonElement network = await host.ErrorAsync("dumpsIn", new { folder = "//server/share" });

            Assert.Equal(folder, list.GetProperty("folder").GetString());
            Assert.Equal([dump], list.GetProperty("dumps").EnumerateArray().Select(d => d.GetProperty("path").GetString()));
            Assert.Equal(8192, list.GetProperty("dumps")[0].GetProperty("bytes").GetInt64());
            Assert.False(list.GetProperty("truncated").GetBoolean());
            Assert.Equal("dump-not-found", Code(missing));
            Assert.Equal(JsonRpc.InvalidParams, network.GetProperty("code").GetInt32());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Requests_on_a_dump_need_the_handle_of_an_open_dump()
    {
        await using HostProcess host = HostProcess.Start();

        JsonElement noHandle = await host.ErrorAsync("threads", new { });
        JsonElement unknown = await host.ErrorAsync("threads", new { handle = "x-1" });
        JsonElement analyze = await host.ErrorAsync("analyze", new { handle = "x-1" });

        Assert.Equal(JsonRpc.InvalidParams, noHandle.GetProperty("code").GetInt32());
        Assert.Equal("unknown-handle", Code(unknown));
        Assert.Equal("unknown-handle", Code(analyze));
        string hint = unknown.GetProperty("data").GetProperty("hint").GetString()!;
        Assert.Contains("Open the dump again", hint, StringComparison.Ordinal);
        Assert.DoesNotContain("open_dump", hint, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"handle":"x-1","rules":[]}""")]
    [InlineData("""{"handle":"x-1","rules":[""]}""")]
    [InlineData("""{"handle":"x-1","rules":[null]}""")]
    [InlineData("""{"handle":"x-1","timeLimitSeconds":0}""")]
    [InlineData("""{"handle":"x-1","timeLimitSeconds":3000000}""")]
    [InlineData("""{"handle":"x-1","maxCost":"cheap"}""")]
    public async Task Analyze_refuses_parameters_that_are_not_valid_before_it_looks_for_the_dump(string parameters)
    {
        await using HostProcess host = HostProcess.Start();

        JsonElement error = await host.ErrorAsync("analyze", JsonElement.Parse(parameters));

        Assert.Equal(JsonRpc.InvalidParams, error.GetProperty("code").GetInt32());
        Assert.Equal("invalid-arguments", Code(error));
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"handles":["x-1"]}""")]
    [InlineData("""{"handles":["x-1","x-1"]}""")]
    [InlineData("""{"handles":["x-1",""]}""")]
    [InlineData("""{"handles":["x-1",null]}""")]
    [InlineData("""{"handles":["x-1","x-2","x-3","x-4","x-5","x-6","x-7","x-8","x-9"]}""")]
    [InlineData("""{"handles":["x-1","x-2"],"minBytes":-1}""")]
    [InlineData("""{"handles":["x-1","x-2"],"minCount":-1}""")]
    [InlineData("""{"handles":["x-1","x-2"],"top":-1}""")]
    [InlineData("""{"handles":["x-1","x-2"],"dac":"/tmp/libmscordaccore.so"}""")]
    public async Task Diff_refuses_parameters_that_are_not_valid_before_it_looks_for_the_dumps(string parameters)
    {
        await using HostProcess host = HostProcess.Start();

        JsonElement error = await host.ErrorAsync("diff", JsonElement.Parse(parameters));

        Assert.Equal(JsonRpc.InvalidParams, error.GetProperty("code").GetInt32());
        Assert.Equal("invalid-arguments", Code(error));
    }

    [Fact]
    public async Task Diff_needs_the_handles_of_open_dumps()
    {
        await using HostProcess host = HostProcess.Start();

        Assert.Equal("unknown-handle", Code(await host.ErrorAsync("diff", new { handles = (string[])["x-1", "x-2"] })));
    }

    [Theory]
    [InlineData("""{"handle":"x-1","unknown":true}""", "unknown")]
    [InlineData("""{"handle":"x-1","findingIds":[""]}""", "empty finding")]
    [InlineData("""{"handle":"x-1","apiKey":"sk-1"}""", "apiKey")]
    [InlineData("""{"handle":"x-1"}""", "analyze the dump first")]
    public async Task Explain_refuses_parameters_that_are_not_valid(string parameters, string expected)
    {
        await using HostProcess host = HostProcess.Start(NoAIEnvironment);

        JsonElement error = await host.ErrorAsync("explain", JsonElement.Parse(parameters));

        Assert.Equal(JsonRpc.InvalidParams, error.GetProperty("code").GetInt32());
        Assert.Equal("invalid-arguments", Code(error));
        Assert.Contains(expected, error.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Explain_refuses_a_question_longer_than_the_limit()
    {
        await using HostProcess host = HostProcess.Start(NoAIEnvironment);

        JsonElement error = await host.ErrorAsync("explain", new { handle = "x-1", question = new string('?', ExplainParams.MaxQuestionLength + 1) });

        Assert.Equal("invalid-arguments", Code(error));
    }

    // The page could name any server; only this machine and OpenAI are reached, whichever setting names another.
    [Theory]
    [InlineData("https://models.example.com/v1", null, "models.example.com")]
    [InlineData("https://api.openai.com.example.com/v1", null, "api.openai.com.example.com")]
    [InlineData("http://192.168.1.20:11434", null, "without encryption")]
    [InlineData(null, "https://models.example.com/v1", "models.example.com")]
    public async Task Explain_sends_only_to_this_machine_or_OpenAI(string? endpoint, string? environmentEndpoint, string expected)
    {
        await using HostProcess host = HostProcess.Start(new Dictionary<string, string?>(NoAIEnvironment) { ["DUMPMINER_AI_ENDPOINT"] = environmentEndpoint });

        JsonElement error = await host.ErrorAsync("explain", new { handle = "x-1", provider = "openai", model = "m", endpoint });

        Assert.Equal(JsonRpc.InvalidParams, error.GetProperty("code").GetInt32());
        Assert.Equal("invalid-arguments", Code(error));
        Assert.Contains(expected, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("--", error.GetProperty("data").GetProperty("hint").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Explain_reads_the_OpenAI_key_from_the_environment_only_when_it_sends()
    {
        await using HostProcess host = HostProcess.Start(NoAIEnvironment);
        var parameters = new { handle = "x-1", provider = "openai", model = "m", endpoint = "https://api.openai.com/v1", send = true };

        JsonElement error = await host.ErrorAsync("explain", parameters);

        Assert.Equal(EngineProtocol.RequestFailed, error.GetProperty("code").GetInt32());
        Assert.Equal("ai-not-configured", Code(error));
        Assert.Contains("OPENAI_API_KEY", error.GetProperty("data").GetProperty("hint").GetString(), StringComparison.Ordinal);

        // A preview needs no key, so the next failure is the missing analysis.
        Assert.Contains("analyze the dump first", (await host.ErrorAsync("explain", parameters with { send = false })).GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Explain_names_the_setting_a_hosted_model_lacks()
    {
        await using HostProcess host = HostProcess.Start(NoAIEnvironment);

        JsonElement error = await host.ErrorAsync("explain", new { handle = "x-1", provider = "openai", send = true });

        Assert.Equal("ai-not-configured", Code(error));
        Assert.Equal("Choose a model in the AI settings.", error.GetProperty("data").GetProperty("hint").GetString());
    }

    // The settings the host would otherwise read from the machine that runs the tests.
    internal static IReadOnlyDictionary<string, string?> NoAIEnvironment { get; } = new Dictionary<string, string?>
    {
        ["DUMPMINER_AI_PROVIDER"] = null,
        ["DUMPMINER_AI_MODEL"] = null,
        ["DUMPMINER_AI_ENDPOINT"] = null,
        ["DUMPMINER_AI_TIMEOUT"] = null,
        ["OLLAMA_HOST"] = null,
        ["OPENAI_API_KEY"] = null,
    };

    [Fact]
    public async Task An_id_can_be_used_again_as_soon_as_its_answer_arrives()
    {
        await using HostProcess host = HostProcess.Start();

        for (int i = 0; i < 200; i++)
        {
            JsonElement answer = await host.RequestWithIdAsync(1_000_000, "initialize");
            Assert.True(answer.TryGetProperty("result", out _), $"Attempt {i}: {answer}");
        }
    }

    [Fact]
    public async Task The_host_ends_when_its_input_ends()
    {
        await using HostProcess host = HostProcess.Start();
        await host.ResultAsync("initialize");

        Assert.Equal(0, await host.CloseInputAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task An_engine_ends_when_its_host_is_killed()
    {
        // The engine hangs in open, as it can in the DAC, so it never reads that its input ended.
        await using HostProcess host = HostProcess.Start(new Dictionary<string, string?> { [EngineProtocol.HangOnVariable] = EngineProtocol.Open });
        _ = await host.SendAsync("open", new { path = typeof(HostProtocolTests).Assembly.Location });
        string hang = await host.ErrorLineAsync(EngineProtocol.HangOnVariable, TimeSpan.FromMinutes(1));
        using Process engine = Process.GetProcessById(int.Parse(EngineProcessId().Match(hang).Groups[1].Value, CultureInfo.InvariantCulture));

        host.Process.Kill(entireProcessTree: false);

        // The engine checks for its parent twice a second on Linux and macOS; on Windows the job object ends it at once.
        bool ended = engine.WaitForExit(TimeSpan.FromSeconds(10));
        if (!ended)
        {
            engine.Kill();
        }

        Assert.True(ended, "The engine still ran 10 seconds after its host was killed.");
    }

    [Fact]
    public async Task An_engine_that_ended_names_the_log_the_shell_keeps()
    {
        const string Log = "/logs/host-2026-12-15T17-30-05.000Z-1.log";
        await using HostProcess host = HostProcess.Start(new Dictionary<string, string?>
        {
            [EngineProtocol.CrashOnVariable] = EngineProtocol.Open,
            [HostProtocol.ShellLogVariable] = Log,
        });

        JsonElement error = await host.ErrorAsync("open", new { path = typeof(HostProtocolTests).Assembly.Location });

        Assert.Equal("engine-crashed", error.GetProperty("data").GetProperty("code").GetString());
        Assert.EndsWith($" What the engine wrote before it ended is in {Log}.", error.GetProperty("data").GetProperty("hint").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_shell_an_engine_that_ended_names_no_log()
    {
        await using HostProcess host = HostProcess.Start(new Dictionary<string, string?> { [EngineProtocol.CrashOnVariable] = EngineProtocol.Open });

        JsonElement error = await host.ErrorAsync("open", new { path = typeof(HostProtocolTests).Assembly.Location });

        Assert.Equal("engine-crashed", error.GetProperty("data").GetProperty("code").GetString());
        Assert.DoesNotContain("What the engine wrote", error.GetProperty("data").GetProperty("hint").GetString(), StringComparison.Ordinal);
    }

    [GeneratedRegex(@"\(process (\d+)\)")]
    private static partial Regex EngineProcessId();

    private static string? Code(JsonElement error) => error.GetProperty("data").GetProperty("code").GetString();
}
