// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Privacy;
using ModelContextProtocol.Protocol;

namespace DumpMiner.Tests.Mcp;

/// <summary>
/// Truncated and corrupted copies of corpus dumps through one server, as dumps arrive from crashed machines and broken
/// uploads: every call answers with a result or a structured error, no path leaves, and the server outlives them all.
/// Some damage makes the runtime's DAC loop, so the server runs with a short call time limit.
/// </summary>
public sealed class DamagedDumpTests(DamagedDumpTests.ServerFixture fixture) : IClassFixture<DamagedDumpTests.ServerFixture>
{
    private const string CallTimeLimitSeconds = "30";

    // The time limit, the engine's grace period to stop, and starting the engine again for the next call.
    private static readonly TimeSpan CallLimit = TimeSpan.FromMinutes(2);

    public static TheoryData<string> Variants() => [.. DamagedDump.All.Select(d => d.Name)];

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task Server_answers_every_call_on_a_damaged_dump(string name)
    {
        DamagedDump damage = DamagedDump.All.Single(d => d.Name == name);
        string source = damage.Source() ?? throw CorpusToolTests.SkipNoCorpus();
        string folder = Directory.CreateTempSubdirectory("dumpminer-damaged-").FullName;
        string? handle = null;
        try
        {
            string dump = Path.Combine(folder, "dump.dmp");
            damage.Write(source, dump);

            CallToolResult opened = await Call("open_dump", new { path = dump });
            if (opened.IsError != true)
            {
                handle = opened.StructuredContent!.Value.GetProperty("handle").GetString()!;
                CallToolResult analysis = await Call("analyze_dump", new { handle });
                if (analysis.IsError != true && analysis.StructuredContent!.Value.GetProperty("findings").EnumerateArray().FirstOrDefault() is { ValueKind: JsonValueKind.Object } finding)
                {
                    CallToolResult detail = await Call("get_finding", new { handle, findingId = finding.GetProperty("id").GetString() });
                    if (detail.IsError != true)
                    {
                        // The objects a finding cites, read from damaged memory.
                        foreach (JsonProperty evidence in detail.StructuredContent!.Value.GetProperty("evidence").EnumerateObject().Where(e => e.Value.GetProperty("kind").GetString() == "object-path"))
                        {
                            await Call("get_object", new { handle, address = evidence.Value.GetProperty("steps")[0].GetProperty("address").GetString() });
                            await Call("find_roots", new { handle, address = evidence.Value.GetProperty("steps")[0].GetProperty("address").GetString() });
                        }
                    }
                }

                await Call("get_object", new { handle, address = "0x1000" });
                await Call("find_roots", new { handle, address = "0x1000" });

                await Call("list_modules", new { handle });
                await Call("list_threads", new { handle });
                CallToolResult typeList = await Call("list_types", new { handle });
                await Call("list_objects", new
                {
                    handle,
                    type = typeList.IsError != true && typeList.StructuredContent!.Value.GetProperty("types") is { ValueKind: JsonValueKind.Array } types && types.GetArrayLength() > 0
                        ? types[0].GetProperty("type").GetString()
                        : "(unknown type)",
                });
                await Call("get_memory", new { handle });
                CallToolResult retained = await Call("get_retained", new { handle, minBytes = 0, maxItems = 200 });
                if (retained.IsError != true && retained.StructuredContent!.Value.GetProperty("owners") is { ValueKind: JsonValueKind.Array } owners && owners.GetArrayLength() > 0)
                {
                    // Objects a damaged dump gives no type join one owner per parent, as their signature says: no two
                    // owners share a signature, which a diff relies on.
                    string[] signatures = [.. owners.EnumerateArray().Select(o => o.GetProperty("signature").GetString()!)];
                    Assert.Equal(signatures.Length, signatures.Distinct(StringComparer.Ordinal).Count());
                    await Call("what_if", new { handle, cuts = (string[])[$"owner:{signatures[0]}"] });
                }

                await Call("diff_dumps", new { handles = (string[])[handle, handle] });

                await Call("close_dump", new { handle });
                handle = null;
            }

            Assert.False((await fixture.Server.CallAsync("list_rules")).IsError);
        }
        finally
        {
            // After a failed call, the dump's engine still holds the file, which Windows then cannot delete; closing it
            // keeps that failure from hiding the one that matters.
            if (handle is not null)
            {
                await fixture.Server.CallAsync("close_dump", new { handle });
            }

            Directory.Delete(folder, recursive: true);
        }

        async Task<CallToolResult> Call(string tool, object arguments)
        {
            CallToolResult result = await fixture.Server.CallAsync(tool, arguments).WaitAsync(CallLimit, TestContext.Current.CancellationToken);
            string text = McpServerProcess.TextOf(result);

            // The values, not the JSON text: the escapes of control characters from a damaged dump look like paths.
            JsonElement values = result.IsError == true ? JsonElement.Parse(text) : result.StructuredContent!.Value;
            Assert.DoesNotContain(StringsOf(values), value => Redaction.HasPath(value));

            // Independent of the pattern that removes paths: the folders this test knows are never named.
            Assert.DoesNotContain(folder, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Path.GetDirectoryName(source)!, text, StringComparison.OrdinalIgnoreCase);
            if (result.IsError == true)
            {
                // A structured error is an answer; an internal error is a bug, damaged input or not, and so is blaming
                // the arguments of a call that names an existing dump.
                ErrorReport error = JsonSerializer.Deserialize(text, AnalysisJsonContext.Default.ErrorReport)!;
                TestContext.Current.TestOutputHelper?.WriteLine($"{tool}: {error.Error.Code}: {error.Error.Message}");
                Assert.NotEqual(ErrorCode.InternalError, error.Error.Code);
                if (tool == "open_dump")
                {
                    Assert.NotEqual(ErrorCode.InvalidArguments, error.Error.Code);
                }
            }
            else
            {
                JsonElement document = result.StructuredContent!.Value;
                string status = document.TryGetProperty("status", out JsonElement state) ? $", status {state.GetString()}" : "";
                string count = document.TryGetProperty("findings", out JsonElement findings) ? $", {findings.GetArrayLength()} findings"
                    : document.TryGetProperty("groups", out JsonElement groups) ? $", {groups.GetArrayLength()} groups of threads" : "";
                TestContext.Current.TestOutputHelper?.WriteLine($"{tool}: ok{status}{count}");
            }

            return result;
        }
    }

    private static IEnumerable<string> StringsOf(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => [element.GetString()!],
        JsonValueKind.Object => element.EnumerateObject().SelectMany(p => StringsOf(p.Value)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(StringsOf),
        _ => [],
    };

    /// <summary>One server for all variants, with a call time limit short enough for a DAC that loops.</summary>
    public sealed class ServerFixture : IAsyncLifetime
    {
        public McpServerProcess Server { get; private set; } = null!;

        public async ValueTask InitializeAsync() =>
            Server = await DumpMinerProcess.StartServerAsync(["--call-time-limit", CallTimeLimitSeconds]);

        public ValueTask DisposeAsync() => Server.DisposeAsync();
    }
}
