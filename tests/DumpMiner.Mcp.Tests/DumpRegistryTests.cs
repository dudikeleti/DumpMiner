// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;

namespace DumpMiner.Tests.Mcp;

/// <summary>Opening and closing dumps through a real server, as agents that call tools in parallel do.</summary>
public sealed class DumpRegistryTests
{
    private static readonly string[] UnknownRule = ["DM9999"];

    [Fact]
    public async Task Parallel_opens_of_one_dump_share_one_handle()
    {
        string dump = Dumps(1)[0];
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();

        JsonElement[] opened = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => server.CallOkAsync("open_dump", new { path = dump })));

        Assert.Single(opened.Select(o => o.GetProperty("handle").GetString()).Distinct());
    }

    [Fact]
    public async Task Opening_past_the_limit_closes_the_dump_used_least_recently()
    {
        string[] dumps = Dumps(2);
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--max-open-dumps", "1"]);
        string first = await HandleOf(server, dumps[0]);

        string second = await HandleOf(server, dumps[1]);

        Assert.Equal("unknown-handle", await server.CallFailingAsync("list_modules", new { handle = first }));
        await server.CallOkAsync("list_modules", new { handle = second });
    }

    [Fact]
    public async Task A_dump_opened_with_a_program_folder_has_a_handle_of_its_own()
    {
        string dump = Dumps(1)[0];
        string folder = Path.GetDirectoryName(typeof(DumpRegistryTests).Assembly.Location)!;
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string without = await HandleOf(server, dump);

        JsonElement[] opened = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => server.CallOkAsync("open_dump", new { path = dump, programFolder = folder })));
        JsonElement same = await server.CallOkAsync("open_dump", new { path = dump, programFolder = folder + Path.DirectorySeparatorChar });

        string with = same.GetProperty("handle").GetString()!;
        Assert.NotEqual(without, with);
        Assert.All(opened, o => Assert.Equal(with, o.GetProperty("handle").GetString()));

        // What was read without the folder stays open, and a call that names none goes on with the dump used last.
        await server.CallOkAsync("list_modules", new { handle = without });
        Assert.Equal(without, await HandleOf(server, dump));
    }

    [Fact]
    public async Task A_servers_program_folder_is_used_for_every_dump_that_names_none()
    {
        string dump = Dumps(1)[0];
        string folder = Path.GetDirectoryName(typeof(DumpRegistryTests).Assembly.Location)!;
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--program", folder]);

        JsonElement opened = await server.CallOkAsync("open_dump", new { path = dump });

        // The folder's own path stays on this machine.
        Assert.Equal(Path.GetFileName(folder), opened.GetProperty("dump").GetProperty("programFiles").GetProperty("folder").GetString());
    }

    [Fact]
    public async Task A_dump_that_fails_to_open_closes_nothing()
    {
        string dump = Dumps(1)[0];
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--max-open-dumps", "1"]);
        string handle = await HandleOf(server, dump);

        Assert.Equal("dump-unreadable", await server.CallFailingAsync("open_dump", new { path = typeof(DumpRegistryTests).Assembly.Location }));

        await server.CallOkAsync("list_modules", new { handle });
    }

    [Fact]
    public async Task An_unknown_rule_points_to_list_rules()
    {
        string dump = Dumps(1)[0];
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = await HandleOf(server, dump);

        var result = await server.CallAsync("analyze_dump", new { handle, rules = UnknownRule });

        Assert.True(result.IsError);
        JsonElement error = JsonElement.Parse(McpServerProcess.TextOf(result)).GetProperty("error");
        Assert.Equal("unknown-rule", error.GetProperty("code").GetString());
        Assert.Contains("list_rules", error.GetProperty("hint").GetString(), StringComparison.Ordinal);
    }

    private static async Task<string> HandleOf(McpServerProcess server, string dump) =>
        (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;

    // Minidumps: these tests are about handles, not analysis, and small dumps open fast.
    private static string[] Dumps(int count)
    {
        string[] dumps = [.. CorpusToolTests.CorpusDumps().Select(d => Path.Combine(Path.GetDirectoryName(d)!, "dump.mini.dmp")).Where(File.Exists).Take(count)];
        return dumps.Length == count ? dumps : throw CorpusToolTests.SkipNoCorpus();
    }
}
