// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Mcp;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace DumpMiner.Tests.Mcp;

/// <summary><c>read_memory</c> and <c>save_memory</c> through a real server, compared with the CLI's <c>read</c>.</summary>
public sealed class MemoryToolTests : IDisposable
{
    private const string Case = "deadlock.net11.0";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("dumpminer-mcp-memory-");

    private string FilesFolder => Path.Combine(_root.FullName, "saved");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task A_range_is_paged_as_the_cli_reads_it_with_contents_withheld_but_for_what_its_pointers_point_to()
    {
        string dump = Dump();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--offline"]);
        await using McpServerProcess open = await DumpMinerProcess.StartServerAsync(["--offline", "--include-object-contents"]);
        string handle = (await Call(server, "open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        string openHandle = (await Call(open, "open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        string text = (await Call(server, "list_objects", new { handle, type = "System.String", maxItems = 1 })).GetProperty("objects")[0].GetProperty("address").GetString()!;
        MemoryReadReport cli = Cli(dump, text, "--length", "40", "--unit", "pointers");

        JsonElement first = await Call(server, "read_memory", new { handle, address = text, length = 40, unit = "pointers", maxItems = 3 });
        string cursor = first.GetProperty("page").GetProperty("nextCursor").GetString()!;
        JsonElement next = first.GetProperty("next")[0];
        Assert.Equal(("read_memory", cursor), (next.GetProperty("tool").GetString(), next.GetProperty("arguments").GetProperty("cursor").GetString()));
        JsonElement second = await Call(server, "read_memory", new { handle, address = text, length = 40, unit = "pointers", maxItems = 3, cursor });
        MemoryRow[] rows = [.. Rows(first), .. Rows(second)];

        // The string's method table stays, with what it is; its length and characters are withheld, and so is every row's text.
        Assert.Equal((5, false), (rows.Length, second.GetProperty("page").GetProperty("truncated").GetBoolean()));
        Assert.Equal(cli.Rows.Select(r => r.Address), rows.Select(r => r.Address));
        Assert.Equal(cli.Rows[0].Values, rows[0].Values);
        Assert.Equal("method table of System.String", Assert.Single(first.GetProperty("symbols").EnumerateArray(), s => s.GetProperty("value").GetString() == "0x" + cli.Rows[0].Values[0]!.TrimStart('0')).GetProperty("label").GetString());
        Assert.All(rows[1..], r => Assert.Equal(DecompileReport.WithheldString, Assert.Single(r.Values)));
        Assert.All(rows, r => Assert.Null(r.Text));
        Assert.True(first.GetProperty("redactions").GetProperty("objectContents").GetInt32() > 0);

        // With the user's leave, the rows are the CLI's.
        JsonElement all = await Call(open, "read_memory", new { handle = openHandle, address = text, length = 40, unit = "pointers" });
        Assert.Equal(JsonSerializer.Serialize(cli.Rows, McpJsonContext.Default.IReadOnlyListMemoryRow), JsonSerializer.Serialize(Rows(all), McpJsonContext.Default.IReadOnlyListMemoryRow));
        Assert.Equal(0, all.GetProperty("redactions").GetProperty("objectContents").GetInt32());

        CallToolResult tooLong = await server.CallAsync("read_memory", new { handle, address = text, length = MemoryReadReport.MaxLength + 1 });
        Assert.True(tooLong.IsError);
    }

    [Fact]
    public async Task A_range_is_saved_as_the_cli_saves_it_only_with_the_users_leave_and_whole_unless_told_to_fill()
    {
        string dump = Dump();
        await using McpServerProcess withheld = await DumpMinerProcess.StartServerAsync(["--write-files-to", FilesFolder, "--offline"]);
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--write-files-to", FilesFolder, "--offline", "--include-object-contents"]);
        IList<McpClientTool> tools = await server.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        McpClientTool tool = tools.Single(t => t.Name == "save_memory");
        using var published = JsonDocument.Parse(McpSchemas.SavedMemoryView.Open());
        Assert.True(JsonElement.DeepEquals(published.RootElement, tool.ProtocolTool.OutputSchema!.Value));
        Assert.True(tool.ProtocolTool.Annotations is { ReadOnlyHint: false, DestructiveHint: false, IdempotentHint: false });

        string withheldHandle = (await Call(withheld, "open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        string handle = (await Call(server, "open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        string text = (await Call(server, "list_objects", new { handle, type = "System.String", maxItems = 1 })).GetProperty("objects")[0].GetProperty("address").GetString()!;

        CallToolResult refused = await withheld.CallAsync("save_memory", new { handle = withheldHandle, address = text, length = 40 });
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(McpServerProcess.TextOf(refused), AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
        Assert.Contains("--include-object-contents", McpServerProcess.TextOf(refused), StringComparison.Ordinal);

        JsonElement saved = (await Call(server, "save_memory", new { handle, address = text, length = 40 })).GetProperty("saved");
        JsonElement again = (await Call(server, "save_memory", new { handle, address = text, length = 40 })).GetProperty("saved");
        Assert.Equal(($"{text}-40-bytes.bin", 40, 0), (saved.GetProperty("path").GetString(), saved.GetProperty("bytes").GetInt32(), saved.GetProperty("filledBytes").GetInt32()));
        Assert.Equal($"{text}-40-bytes-2.bin", again.GetProperty("path").GetString());
        string folder = Assert.Single(Directory.EnumerateDirectories(FilesFolder));
        string cliFile = Path.Combine(_root.FullName, "cli.bin");
        Cli(dump, text, "--length", "40", "--save", cliFile);
        Assert.Equal(File.ReadAllBytes(cliFile), File.ReadAllBytes(Path.Combine(folder, $"{text}-40-bytes.bin")));

        // A range the dump does not hold whole: refused, then written with zeros where it holds nothing.
        CallToolResult unreadable = await server.CallAsync("save_memory", new { handle, address = "0x1000", length = 16 });
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(McpServerProcess.TextOf(unreadable), AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
        JsonElement filled = await Call(server, "save_memory", new { handle, address = "0x1000", length = 16, fillUnreadable = true });
        Assert.Equal(16, filled.GetProperty("saved").GetProperty("filledBytes").GetInt32());
        Assert.Equal(16, filled.GetProperty("unreadable")[0].GetProperty("length").GetInt32());
        Assert.Equal(new byte[16], File.ReadAllBytes(Path.Combine(folder, filled.GetProperty("saved").GetProperty("path").GetString()!)));
    }

    private static string Dump() =>
        CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == Case) ?? throw CorpusToolTests.SkipNoCorpus();

    private static IReadOnlyList<MemoryRow> Rows(JsonElement view) => JsonSerializer.Deserialize(view.GetProperty("rows").GetRawText(), McpJsonContext.Default.IReadOnlyListMemoryRow)!;

    private static MemoryReadReport Cli(string dump, string address, params string[] options)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["read", dump, address, "--offline", "--json", .. options], output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode == CliApp.Success, error.ToString());
        return JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.MemoryReadReport)!;
    }

    private static async Task<JsonElement> Call(McpServerProcess server, string tool, object arguments)
    {
        CallToolResult result = await server.CallAsync(tool, arguments);
        Assert.False(result.IsError == true, McpServerProcess.TextOf(result));
        return result.StructuredContent!.Value;
    }
}
