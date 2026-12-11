// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Engine;

namespace DumpMiner.Tests.Desktop;

/// <summary>
/// Truncated and corrupted copies of corpus dumps through one host, with the requests the app's page sends for a dump:
/// open, analyze, the memory view, and a comparison with the undamaged dump. Every request answers with a result or a
/// structured error, never an internal error, and the host outlives them all. Some damage makes the runtime's DAC loop,
/// so the host runs with a short call time limit.
/// </summary>
public sealed class HostDamagedDumpTests(HostDamagedDumpTests.ShortLimitHost fixture) : IClassFixture<HostDamagedDumpTests.ShortLimitHost>
{
    private const string CallTimeLimitSeconds = "30";

    // The time limit, the engine's grace period to stop, and starting the engine again for the next request.
    private static readonly TimeSpan RequestLimit = TimeSpan.FromMinutes(2);

    public static TheoryData<string> Variants() => [.. DamagedDump.All.Select(d => d.Name)];

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task The_host_answers_every_request_of_the_page_on_a_damaged_dump(string name)
    {
        DamagedDump damage = DamagedDump.All.Single(d => d.Name == name);
        string source = damage.Source() ?? throw Xunit.Sdk.SkipException.ForSkip("Set DUMPMINER_CORPUS to a generated corpus to run this test.");
        string folder = Directory.CreateTempSubdirectory("dumpminer-damaged-").FullName;
        List<string> handles = [];
        try
        {
            string dump = Path.Combine(folder, Path.GetFileName(source));
            damage.Write(source, dump);

            if (await Request("open", new { path = dump }) is { } opened)
            {
                string handle = opened.GetProperty("handle").GetString()!;
                handles.Add(handle);
                if (await Request("analyze", new { handle }) is { } report)
                {
                    Assert.Contains(report.GetProperty("status").GetString(), (string[])["complete", "partial", "failed"]);
                }

                await Request("memory", new { handle });
                await Request("retained", new { handle });
                if (await Request("open", new { path = source }) is { } original)
                {
                    handles.Add(original.GetProperty("handle").GetString()!);
                    await Request("diff", new { handles });
                }
            }

            foreach (string handle in handles)
            {
                await Request("close", new { handle });
            }

            handles.Clear();
            Assert.False(fixture.Host.Process.HasExited, "The host ended.");
            Assert.NotEmpty((await fixture.Host.ResultAsync("rules")).GetProperty("rules").EnumerateArray());
        }
        finally
        {
            // An engine that still holds the file keeps Windows from deleting it; closing it keeps that failure from
            // hiding the one that matters.
            foreach (string handle in handles)
            {
                await fixture.Host.RequestAsync("close", new { handle });
            }

            Directory.Delete(folder, recursive: true);
        }

        // The result, or null after a structured error.
        async Task<JsonElement?> Request(string method, object parameters)
        {
            JsonElement answer = await fixture.Host.RequestAsync(method, parameters).WaitAsync(RequestLimit, TestContext.Current.CancellationToken);
            if (!answer.TryGetProperty("error", out JsonElement error))
            {
                JsonElement result = answer.GetProperty("result");
                string status = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("status", out JsonElement state) ? $", status {state.GetString()}" : "";
                TestContext.Current.TestOutputHelper?.WriteLine($"{method}: ok{status}");
                return result;
            }

            // A refusal of the request's parameters is a bug of this test; a failure must say what failed.
            Assert.Equal(EngineProtocol.RequestFailed, error.GetProperty("code").GetInt32());
            string code = error.GetProperty("data").GetProperty("code").GetString()!;
            TestContext.Current.TestOutputHelper?.WriteLine($"{method}: {code}: {error.GetProperty("message").GetString()}");
            Assert.NotEqual("internal-error", code);
            return null;
        }
    }

    /// <summary>One host for all variants, with a call time limit short enough for a DAC that loops.</summary>
    public sealed class ShortLimitHost : IAsyncLifetime
    {
        internal HostProcess Host { get; private set; } = null!;

        public ValueTask InitializeAsync()
        {
            Host = HostProcess.Start(null, "--call-time-limit", CallTimeLimitSeconds);
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }
}
