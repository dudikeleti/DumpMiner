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
                // A structured error is an answer; an internal error is a bug, damaged input or not.
                ErrorReport error = JsonSerializer.Deserialize(text, AnalysisJsonContext.Default.ErrorReport)!;
                TestContext.Current.TestOutputHelper?.WriteLine($"{tool}: {error.Error.Code}: {error.Error.Message}");
                Assert.NotEqual(ErrorCode.InternalError, error.Error.Code);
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

/// <summary>A deterministic damage to a corpus dump: a truncation, or blocks overwritten with random bytes or zeros.</summary>
internal sealed record DamagedDump(string Name, string Case, string File, Action<FileStream, long> Damage)
{
    // A thread-rule dump and a heap-rule dump of the other runtime, both full; a minidump for the small format.
    private const string Threads = "deadlock.net11.0";
    private const string Heap = "event-handler-leak.net10.0";
    private const string Full = "dump.dmp";
    private const string Mini = "dump.mini.dmp";

    /// <summary>Fifty variants: truncations at fixed lengths and seeded overwrites in the header, the first MiB and anywhere.</summary>
    public static IReadOnlyList<DamagedDump> All { get; } =
    [
        Truncated(Threads, Full, 0), Truncated(Threads, Full, 16), Truncated(Threads, Full, 4096), Truncated(Threads, Full, 65536),
        .. ((double[])[0.01, 0.1, 0.25, 0.5, 0.75, 0.9, 0.99]).Select(f => TruncatedShare(Threads, Full, f)),
        new($"{Threads}/{Full} without its last byte", Threads, Full, (s, length) => s.SetLength(length - 1)),
        .. ((double[])[0.05, 0.33, 0.66, 0.95]).Select(f => TruncatedShare(Heap, Full, f)),
        .. ((double[])[0.1, 0.5, 0.9]).Select(f => TruncatedShare(Threads, Mini, f)),
        .. Enumerable.Range(1, 4).Select(seed => Overwritten(Threads, Full, seed, blocks: 8, blockSize: 16, regionEnd: 4096)),
        .. Enumerable.Range(1, 4).Select(seed => Overwritten(Threads, Full, seed, blocks: 32, blockSize: 64, regionEnd: 1 << 20)),
        .. Enumerable.Range(1, 6).Select(seed => Overwritten(Threads, Full, seed, blocks: 256, blockSize: 64, regionEnd: null)),
        .. Enumerable.Range(1, 2).Select(seed => Overwritten(Heap, Full, seed, blocks: 8, blockSize: 16, regionEnd: 4096)),
        .. Enumerable.Range(1, 6).Select(seed => Overwritten(Heap, Full, seed, blocks: 256, blockSize: 64, regionEnd: null)),
        .. Enumerable.Range(1, 3).Select(seed => Zeroed(Threads, Full, seed)),
        .. Enumerable.Range(1, 3).Select(seed => Zeroed(Heap, Full, seed)),
        Overwritten(Threads, Mini, 1, blocks: 8, blockSize: 16, regionEnd: 4096),
        .. Enumerable.Range(1, 2).Select(seed => Overwritten(Threads, Mini, seed, blocks: 64, blockSize: 64, regionEnd: null)),
    ];

    /// <summary>The corpus file this variant damages, or null without a corpus.</summary>
    public string? Source() =>
        Environment.GetEnvironmentVariable(CorpusToolTests.CorpusVariable) is { Length: > 0 } root && System.IO.File.Exists(Path.Combine(root, Case, File))
            ? Path.Combine(root, Case, File)
            : null;

    /// <summary>Copies <paramref name="source"/> to <paramref name="target"/> and damages the copy.</summary>
    public void Write(string source, string target)
    {
        System.IO.File.Copy(source, target);
        using FileStream stream = System.IO.File.Open(target, FileMode.Open, FileAccess.ReadWrite);
        Damage(stream, stream.Length);
    }

    private static DamagedDump Truncated(string id, string file, long length) =>
        new($"{id}/{file} cut to {length} bytes", id, file, (s, _) => s.SetLength(length));

    private static DamagedDump TruncatedShare(string id, string file, double share) =>
        new($"{id}/{file} cut to {share:P0}", id, file, (s, length) => s.SetLength((long)(length * share)));

    private static DamagedDump Overwritten(string id, string file, int seed, int blocks, int blockSize, long? regionEnd) =>
        new($"{id}/{file} with {blocks} random blocks of {blockSize} bytes {(regionEnd is { } end ? $"in the first {end} bytes" : "anywhere")}, seed {seed}", id, file, (s, length) =>
        {
            var random = new Random(seed);
            byte[] block = new byte[blockSize];
            long end = Math.Min(regionEnd ?? length, length) - blockSize;
            for (int i = 0; i < blocks; i++)
            {
                random.NextBytes(block);
                s.Position = random.NextInt64(end);
                s.Write(block);
            }
        });

    private static DamagedDump Zeroed(string id, string file, int seed) =>
        new($"{id}/{file} with a zeroed MiB, seed {seed}", id, file, (s, length) =>
        {
            byte[] zeros = new byte[1 << 20];
            s.Position = new Random(seed).NextInt64(length - zeros.Length);
            s.Write(zeros);
        });
}
