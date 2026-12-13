// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Mcp;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace DumpMiner.Tests.Mcp;

/// <summary><c>save_object</c> through a real server started with <c>--write-files-to</c>.</summary>
public sealed class SaveObjectToolTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("dumpminer-mcp-save-");

    private string FilesFolder => Path.Combine(_root.FullName, "saved");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task Only_a_server_started_with_a_folder_offers_the_tool_and_says_that_it_writes_files()
    {
        await using McpServerProcess without = await DumpMinerProcess.StartServerAsync();
        await using McpServerProcess with = await DumpMinerProcess.StartServerAsync(["--write-files-to", FilesFolder]);

        IList<McpClientTool> offered = await with.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        IList<McpClientTool> withheld = await without.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        McpClientTool tool = offered.Single(t => t.Name == "save_object");
        using var published = JsonDocument.Parse(McpSchemas.SavedObjectView.Open());
        Assert.True(JsonElement.DeepEquals(published.RootElement, tool.ProtocolTool.OutputSchema!.Value));
        Assert.True(tool.ProtocolTool.Annotations is { ReadOnlyHint: false, DestructiveHint: false, IdempotentHint: false, OpenWorldHint: true });
        Assert.DoesNotContain(withheld, t => t.Name is "save_object" or "extract_modules");
    }

    [Theory]
    [MemberData(nameof(CorpusToolTests.Cases), MemberType = typeof(CorpusToolTests))]
    public async Task An_object_is_saved_as_the_cli_saves_it_and_contents_only_when_the_user_allows_them(string id)
    {
        string dump = CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == id) ?? throw CorpusToolTests.SkipNoCorpus();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--write-files-to", FilesFolder, "--offline"]);
        string handle = (await Call(server, "open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        string text = (await Call(server, "list_objects", new { handle, type = "System.String", maxItems = 1 })).GetProperty("objects")[0].GetProperty("address").GetString()!;
        JsonElement exception = (await Call(server, "list_exceptions", new { handle, maxItems = 1 })).GetProperty("exceptions")[0];
        string objectAddress = exception.GetProperty("address").GetString()!;

        CallToolResult withheld = await server.CallAsync("save_object", new { handle, address = text });
        JsonElement saved = await Call(server, "save_object", new { handle, address = objectAddress });
        JsonElement again = await Call(server, "save_object", new { handle, address = objectAddress });

        string folder = Path.Combine(FilesFolder, "dump-objects");
        string name = Path.GetFileNameWithoutExtension(saved.GetProperty("saved").GetProperty("path").GetString()!);
        Assert.StartsWith($"{objectAddress}-", name, StringComparison.Ordinal);
        Assert.EndsWith(ObjectFile.NewPath(_root.FullName, objectAddress, exception.GetProperty("type").GetString()!, SavedContent.Memory)[(_root.FullName.Length + 1)..^4], name, StringComparison.Ordinal);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(McpServerProcess.TextOf(withheld), AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
        Assert.Contains("--include-object-contents", McpServerProcess.TextOf(withheld), StringComparison.Ordinal);
        Assert.Equal([$"{name}-2.bin", $"{name}.bin"], Directory.EnumerateFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(($"{name}.bin", "memory"), (saved.GetProperty("saved").GetProperty("path").GetString(), saved.GetProperty("saved").GetProperty("content").GetString()));
        Assert.Equal($"{name}-2.bin", again.GetProperty("saved").GetProperty("path").GetString());
        Assert.Equal(Cli(dump, objectAddress), File.ReadAllBytes(Path.Combine(folder, $"{name}.bin")));

        await using McpServerProcess open = await DumpMinerProcess.StartServerAsync(["--write-files-to", FilesFolder, "--offline", "--include-object-contents", "--include-paths"]);
        string openHandle = (await Call(open, "open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        JsonElement savedText = (await Call(open, "save_object", new { handle = openHandle, address = text })).GetProperty("saved");
        string path = savedText.GetProperty("path").GetString()!;
        Assert.Equal((Path.Combine(FilesFolder, "dump-objects-2", $"{text}-String.txt"), "text"), (path, savedText.GetProperty("content").GetString()));
        Assert.Equal(Cli(dump, text), File.ReadAllBytes(path));
    }

    private byte[] Cli(string dump, string address)
    {
        string file = Path.Combine(_root.FullName, $"cli-{address}");
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["object", dump, address, "--save", file, "--offline", "--json"], output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode == CliApp.Success, error.ToString());
        return File.ReadAllBytes(file);
    }

    private static async Task<JsonElement> Call(McpServerProcess server, string tool, object arguments)
    {
        CallToolResult result = await server.CallAsync(tool, arguments);
        Assert.False(result.IsError == true, McpServerProcess.TextOf(result));
        return result.StructuredContent!.Value;
    }
}
