// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Engine;

namespace DumpMiner.Tests.Cli;

/// <summary>Analyses that run one after another, as <c>eval</c> runs them, share an engine while it answers.</summary>
public sealed class AnalysisEnginesTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_engine_that_answered_is_kept_for_the_next_dump()
    {
        await using var engines = new CliApp.AnalysisEngines(CliApp.CurrentEngine, TextWriter.Null);
        EngineClient first = await engines.TakeAsync(Cancellation);

        await engines.ReturnAsync(first, answered: true);
        EngineClient second = await engines.TakeAsync(Cancellation);
        await engines.ReturnAsync(second, answered: true);

        Assert.Same(first, second);
        Assert.False(first.HasEnded);
    }

    [Fact]
    public async Task An_engine_that_did_not_answer_is_ended_and_replaced()
    {
        await using var engines = new CliApp.AnalysisEngines(CliApp.CurrentEngine, TextWriter.Null);
        EngineClient first = await engines.TakeAsync(Cancellation);

        await engines.ReturnAsync(first, answered: false);
        EngineClient second = await engines.TakeAsync(Cancellation);
        await engines.ReturnAsync(second, answered: true);

        Assert.NotSame(first, second);
        Assert.True(first.HasEnded);
    }

    [Fact]
    public async Task An_engine_that_crashed_is_replaced()
    {
        EngineLaunch launch = CliApp.CurrentEngine() with
        {
            Environment = new Dictionary<string, string?> { [EngineProtocol.CrashOnVariable] = EngineProtocol.Open },
        };
        await using var engines = new CliApp.AnalysisEngines(() => launch, TextWriter.Null);
        EngineClient first = await engines.TakeAsync(Cancellation);
        await Assert.ThrowsAsync<EngineCrashedException>(() => first.RequestAsync(
            EngineProtocol.Open, new OpenRequest { Path = "crash.dmp" }, EngineJsonContext.Default.OpenRequest, AnalysisJsonContext.Default.DumpInfo, null, Cancellation));

        await engines.ReturnAsync(first, answered: true);
        EngineClient second = await engines.TakeAsync(Cancellation);

        Assert.NotSame(first, second);
        Assert.False(second.HasEnded);
    }

    [Fact]
    public async Task An_engine_that_cannot_close_its_dump_is_replaced()
    {
        var lines = new List<string>();
        EngineLaunch launch = CliApp.CurrentEngine() with
        {
            Environment = new Dictionary<string, string?> { [EngineProtocol.CrashOnVariable] = EngineProtocol.Close },
        };
        await using var engines = new CliApp.AnalysisEngines(() => launch, TextWriter.Synchronized(new LineWriter(lines))) { Context = "case: " };
        EngineClient first = await engines.TakeAsync(Cancellation);

        await engines.ReturnAsync(first, answered: true);
        EngineClient second = await engines.TakeAsync(Cancellation);

        Assert.NotSame(first, second);
        Assert.True(first.HasEnded);
        Assert.Contains(lines, line => line.StartsWith("case: ", StringComparison.Ordinal) && line.Contains("asked the engine to fail on close", StringComparison.Ordinal));
    }

    private sealed class LineWriter(List<string> lines) : StringWriter
    {
        public override void WriteLine(string? value)
        {
            lock (lines)
            {
                lines.Add(value ?? string.Empty);
            }
        }
    }
}
