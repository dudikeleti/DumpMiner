// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Engine;

namespace DumpMiner.Cli;

/// <summary>
/// Analyses run in an engine process, so that a runtime DAC that crashes or never returns on a damaged dump ends the
/// analysis with a partial report instead of ending or hanging the command.
/// </summary>
internal sealed partial class CliApp
{
    /// <summary>The default of --time-limit, in seconds.</summary>
    private const int DefaultTimeLimitSeconds = 1800;

    private static Option<int> CreateTimeLimitOption(string what)
    {
        var option = new Option<int>("--time-limit")
        {
            Description = $"Most seconds {what} may take, opening the dump included; 0 for no limit. Rules still running when it passes are reported as cancelled with reason time-limit, because the runtime's DAC can loop on a damaged dump.",
            DefaultValueFactory = _ => DefaultTimeLimitSeconds,
        };
        option.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int>() is var seconds && (seconds < 0 || seconds > AnalysisOptions.MaxTimeLimit.TotalSeconds))
            {
                result.AddError(string.Create(CultureInfo.InvariantCulture, $"--time-limit must be from 0 to {(int)AnalysisOptions.MaxTimeLimit.TotalSeconds} seconds."));
            }
        });
        return option;
    }

    private static TimeSpan? TimeLimit(int seconds) => seconds == 0 ? null : TimeSpan.FromSeconds(seconds);

    /// <summary>
    /// Analyses <paramref name="dump"/> in an engine process. Engine log lines, such as the stack trace of a rule that
    /// failed, go to standard error after <paramref name="context"/>.
    /// </summary>
    /// <exception cref="EngineException">The engine could not start, open the dump or run the analysis; the error says why.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled before the dump was open.</exception>
    private AnalysisReport RunAnalysis(string dump, AnalysisOptions options, string context, CancellationToken cancellationToken) =>
        RunAnalysisAsync(dump, options, context, cancellationToken).GetAwaiter().GetResult();

    private async Task<AnalysisReport> RunAnalysisAsync(string dump, AnalysisOptions options, string context, CancellationToken cancellationToken)
    {
        TimeProvider time = TimeProvider.System;
        long started = time.GetTimestamp();
        using var limit = new CancellationTokenSource(options.TimeLimit ?? Timeout.InfiniteTimeSpan);
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        TextWriter log = TextWriter.Synchronized(_error);
        EngineClient? engine = null;
        try
        {
            DumpInfo opened;
            long openStarted;
            try
            {
                engine = await EngineClient.StartAsync(EngineLaunch(), line => log.WriteLine($"{context}{line}"), opening.Token).ConfigureAwait(false);
                openStarted = time.GetTimestamp();
                opened = await engine.RequestAsync(EngineProtocol.Open, OpenRequestOf(dump, options.Dump), EngineJsonContext.Default.OpenRequest, AnalysisJsonContext.Default.DumpInfo, null, opening.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when ((ex is OperationCanceledException or EngineException) && opening.IsCancellationRequested)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new EngineException(new ErrorDetail
                {
                    Code = ErrorCode.TimeLimit,
                    Message = $"Opening the dump took longer than the time limit of {Seconds(options.TimeLimit!.Value)}.",
                    Hint = "Raise --time-limit, or set it to 0 for no limit. A dump that takes this long to open may be damaged.",
                });
            }

            // Times count from when the engine started opening the dump, as they did when the command opened it itself.
            return await EngineAnalysis.AnalyzeAsync(
                engine,
                _runner,
                opened.Dump,
                options with { TimeLimit = options.TimeLimit - time.GetElapsedTime(started) },
                time.GetElapsedTime(openStarted),
                completed: null,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (engine is not null)
            {
                await engine.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>This executable's engine, with the engine test hooks of this command's environment.</summary>
    private EngineLaunch EngineLaunch() => CurrentEngine() with
    {
        Environment = ((string[])[EngineProtocol.CrashOnVariable, EngineProtocol.HangOnVariable]).ToDictionary(name => name, name => _environment(name)),
    };

    private static OpenRequest OpenRequestOf(string dump, DumpOpenOptions options) => new()
    {
        Path = dump,
        DacPath = options.DacPath,
        VerifyDacSignature = options.VerifyDacSignature,
        SymbolServers = options.Symbols.Servers,
        SymbolCache = options.Symbols.CacheDirectory,
        Offline = options.Symbols.Offline,
    };

    private static string Seconds(TimeSpan time) => string.Create(CultureInfo.InvariantCulture, $"{time.TotalSeconds:0.###} s");

    /// <summary>The exit code of a command whose dump an engine could not open.</summary>
    private static int ExitCodeOf(ErrorDetail error) => error.Code switch
    {
        ErrorCode.Cancelled or ErrorCode.TimeLimit => Incomplete,
        ErrorCode.InternalError => InternalError,
        _ => UsageError,
    };
}
