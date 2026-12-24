// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Mcp;
using DumpMiner.Modules;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace DumpMiner.Tests.Mcp;

/// <summary><c>extract_modules</c> through a real server started with <c>--write-files-to</c>.</summary>
public sealed class ExtractToolTests : IDisposable
{
    private const string AppModule = "DumpMiner.Corpus";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("dumpminer-mcp-extract-");

    private string FilesFolder => Path.Combine(_root.FullName, "extracted");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task Only_a_server_started_with_a_folder_offers_the_tool_and_says_that_it_writes_files()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--write-files-to", FilesFolder]);

        IList<McpClientTool> tools = await server.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        McpClientTool tool = tools.Single(t => t.Name == "extract_modules");
        ListedSchemaAssert.Equivalent(McpSchemas.ExtractedModules, tool.ProtocolTool.OutputSchema!.Value);
        Assert.True(tool.ProtocolTool.Annotations is { ReadOnlyHint: false, DestructiveHint: false, IdempotentHint: false, OpenWorldHint: true });
        Assert.All(tools.Where(t => t.Name is not ("extract_modules" or "save_object" or "save_memory")), t => Assert.True(t.ProtocolTool.Annotations is { ReadOnlyHint: true, IdempotentHint: true }, t.Name));
        Assert.True(Directory.Exists(FilesFolder));
    }

    [Theory]
    [MemberData(nameof(CorpusToolTests.Cases), MemberType = typeof(CorpusToolTests))]
    public async Task Each_call_writes_what_modules_extract_writes_into_a_new_folder(string id)
    {
        string dump = CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == id) ?? throw CorpusToolTests.SkipNoCorpus();
        string program = JsonNode.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(dump)!, "labels.json")))!["dump"]!["program"]!.GetValue<string>();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--write-files-to", FilesFolder, "--offline"]);
        string handle = (await Call(server, "open_dump", new { path = dump })).GetProperty("handle").GetString()!;

        JsonElement first = await Call(server, "extract_modules", new { handle, names = new[] { program } });
        JsonElement second = await Call(server, "extract_modules", new { handle, names = new[] { program.ToUpperInvariant() }, maxModules = 1 });

        string cliFolder = Path.Combine(_root.FullName, "cli");
        ModuleReport cli = Cli("modules", dump, "--name", program, "--extract", cliFolder, "--offline");
        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: false);
        string expected = redactor.Finish(JsonSerializer.SerializeToNode<IReadOnlyList<ModuleExtraction>>([.. cli.Extractions.Select(redactor.Extraction)], McpJsonContext.Default.IReadOnlyListModuleExtraction)!).ToJsonString();
        ModuleExtraction app = Assert.Single(cli.Extractions);
        Assert.True(app.IsComplete, string.Join(' ', app.Notes));
        Assert.Equal(["dump-modules", "dump-modules-2"], Directory.EnumerateDirectories(FilesFolder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.All([first, second], result =>
        {
            string folder = result.GetProperty("folder").GetString()!;
            Assert.Equal(expected, JsonNode.Parse(result.GetProperty("extractions").GetRawText())!.ToJsonString());
            Assert.Empty(result.GetProperty("modulesWithoutImage").EnumerateArray());
            Assert.Equal(File.ReadAllBytes(app.OutputPath!), File.ReadAllBytes(Path.Combine(FilesFolder, folder, Path.GetFileName(app.OutputPath!))));
        });
        Assert.Equal(("dump-modules", "dump-modules-2"), (first.GetProperty("folder").GetString(), second.GetProperty("folder").GetString()));
    }

    [Fact]
    public async Task A_call_that_would_write_no_module_or_too_many_is_refused_before_anything_is_written()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--write-files-to", FilesFolder, "--offline"]);
        string handle = (await Call(server, "open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        int systemModules = Cli("modules", dump, "--name", "System.", "--offline").Modules.Count;

        string tooMany = await Refused(server, new { handle, names = Names("System."), maxModules = systemModules - 1 });
        string none = await Refused(server, new { handle, names = Names("NoSuchModule") });
        await Refused(server, new { handle, names = Names(" ") });
        await Refused(server, new { handle, names = Array.Empty<string>() });
        await Refused(server, new { handle, names = Enumerable.Range(0, Limits.MaxExtractNames + 1).Select(i => $"M{i}").ToArray() });
        await Refused(server, new { handle, names = new[] { AppModule }, maxModules = Limits.MaxItems + 1 });

        Assert.StartsWith($"{systemModules} modules match names, more than maxModules ({systemModules - 1})", tooMany, StringComparison.Ordinal);
        Assert.Contains("list_modules", none, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(FilesFolder));
    }

    [Fact]
    public async Task With_paths_included_the_result_says_where_the_files_are()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--write-files-to", FilesFolder, "--offline", "--include-paths"]);
        string handle = (await Call(server, "open_dump", new { path = dump })).GetProperty("handle").GetString()!;

        JsonElement result = await Call(server, "extract_modules", new { handle, names = new[] { AppModule } });

        string folder = Path.Combine(FilesFolder, "dump-modules");
        Assert.Equal(folder, result.GetProperty("folder").GetString());
        JsonElement extraction = Assert.Single(result.GetProperty("extractions").EnumerateArray());
        string file = extraction.GetProperty("outputPath").GetString()!;
        Assert.Equal(folder, Path.GetDirectoryName(file));
        Assert.True(File.Exists(file));
        Assert.True(Path.IsPathFullyQualified(extraction.GetProperty("module").GetProperty("path").GetString()!));
    }

    private static string[] Names(params string[] names) => names;

    private static async Task<JsonElement> Call(McpServerProcess server, string tool, object arguments)
    {
        CallToolResult result = await server.CallAsync(tool, arguments);
        Assert.False(result.IsError == true, McpServerProcess.TextOf(result));
        return result.StructuredContent!.Value;
    }

    // The error's message, after checking that the call failed as invalid arguments.
    private static async Task<string> Refused(McpServerProcess server, object arguments)
    {
        CallToolResult result = await server.CallAsync("extract_modules", arguments);
        string text = McpServerProcess.TextOf(result);
        Assert.True(result.IsError == true, text);
        ErrorReport report = JsonSerializer.Deserialize(text, AnalysisJsonContext.Default.ErrorReport)!;
        Assert.Equal(ErrorCode.InvalidArguments, report.Error.Code);
        return report.Error.Message;
    }

    private static ModuleReport Cli(params string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run([.. arguments, "--json"], output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode is CliApp.Success, error.ToString());
        return JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.ModuleReport)!;
    }
}
