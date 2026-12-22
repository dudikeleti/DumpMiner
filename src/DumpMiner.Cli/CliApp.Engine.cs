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
    /// failed, go to standard error.
    /// </summary>
    /// <exception cref="EngineException">The engine could not start, open the dump or run the analysis; the error says why.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled before the dump was open.</exception>
    private AnalysisReport RunAnalysis(string dump, AnalysisOptions options, CancellationToken cancellationToken)
    {
        var engines = new AnalysisEngines(EngineLaunch, TextWriter.Synchronized(_error));
        try
        {
            return RunAnalysis(dump, options, engines, cancellationToken);
        }
        finally
        {
            engines.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>Analyses <paramref name="dump"/> in an engine that <paramref name="engines"/> starts or keeps.</summary>
    /// <inheritdoc cref="RunAnalysis(string, AnalysisOptions, CancellationToken)"/>
    private AnalysisReport RunAnalysis(string dump, AnalysisOptions options, AnalysisEngines engines, CancellationToken cancellationToken) =>
        RunAnalysisAsync(dump, options, engines, cancellationToken).GetAwaiter().GetResult();

    private async Task<AnalysisReport> RunAnalysisAsync(string dump, AnalysisOptions options, AnalysisEngines engines, CancellationToken cancellationToken)
    {
        TimeProvider time = TimeProvider.System;
        long started = time.GetTimestamp();
        using var limit = new CancellationTokenSource(options.TimeLimit ?? Timeout.InfiniteTimeSpan);
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        EngineClient? engine = null;

        // Whether the engine answered on its own, and so can analyse another dump.
        bool answered = false;
        try
        {
            DumpInfo opened;
            long openStarted;
            try
            {
                engine = await engines.TakeAsync(opening.Token).ConfigureAwait(false);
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
            catch (EngineException)
            {
                answered = true;
                throw;
            }

            // Times count from when the engine started opening the dump, as they did when the command opened it itself.
            AnalysisReport report = await EngineAnalysis.AnalyzeAsync(
                engine,
                _runner,
                opened.Dump,
                options with { TimeLimit = options.TimeLimit - time.GetElapsedTime(started), StatedTimeLimit = options.StatedTimeLimit ?? options.TimeLimit },
                time.GetElapsedTime(openStarted),
                completed: null,
                cancellationToken).ConfigureAwait(false);
            answered = true;
            return report;
        }
        finally
        {
            if (engine is not null)
            {
                await engines.ReturnAsync(engine, answered).ConfigureAwait(false);
            }
        }
    }

    /// <summary>This executable's engine, with the engine test hooks of this command's environment.</summary>
    private EngineLaunch EngineLaunch() => CurrentEngine() with
    {
        Environment = ((string[])[EngineProtocol.CrashOnVariable, EngineProtocol.HangOnVariable, EngineProtocol.OutOfMemoryOnVariable]).ToDictionary(name => name, name => _environment(name)),
    };

    private static OpenRequest OpenRequestOf(string dump, DumpOpenOptions options) => new()
    {
        Path = dump,
        DacPath = options.DacPath,
        VerifyDacSignature = options.VerifyDacSignature,
        SymbolServers = options.Symbols.Servers,
        SymbolCache = options.Symbols.CacheDirectory,
        Offline = options.Symbols.Offline,
        ProgramFolder = options.ProgramFolder,
    };

    private static string Seconds(TimeSpan time) => string.Create(CultureInfo.InvariantCulture, $"{time.TotalSeconds:0.###} s");

    /// <summary>The exit code of a command whose dump an engine could not open.</summary>
    private static int ExitCodeOf(ErrorDetail error) => error.Code switch
    {
        ErrorCode.Cancelled or ErrorCode.TimeLimit => Incomplete,
        ErrorCode.InternalError => InternalError,
        _ => UsageError,
    };

    /// <summary>
    /// Starts engines for analyses that run one after another, and keeps an engine that answered its analysis for the
    /// next dump: <c>eval</c> then starts one engine process for a corpus instead of one per case, which on Windows
    /// costs over a second each.
    /// </summary>
    internal sealed class AnalysisEngines(Func<EngineLaunch> launch, TextWriter log) : IAsyncDisposable
    {
        /// <summary>The longest wait for an engine to close its dump before it is ended instead.</summary>
        private static readonly TimeSpan CloseTimeLimit = TimeSpan.FromSeconds(5);

        private EngineClient? _idle;

        /// <summary>Text before each line an engine writes to standard error, such as the corpus case it analyses.</summary>
        public string Context { get; set; } = string.Empty;

        /// <summary>The kept engine, or a new one.</summary>
        public async Task<EngineClient> TakeAsync(CancellationToken cancellationToken)
        {
            if (_idle is { } idle)
            {
                _idle = null;
                if (!idle.HasEnded)
                {
                    return idle;
                }

                await idle.DisposeAsync().ConfigureAwait(false);
            }

            return await EngineClient.StartAsync(launch(), line => log.WriteLine($"{Context}{line}"), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Keeps <paramref name="engine"/> for the next dump when it <paramref name="answered"/> its requests itself and
        /// closes its dump in time; otherwise ends it.
        /// </summary>
        public async Task ReturnAsync(EngineClient engine, bool answered)
        {
            if (answered && !engine.HasEnded)
            {
                using var closing = new CancellationTokenSource(CloseTimeLimit);
                try
                {
                    await engine.RequestAsync(EngineProtocol.Close, new Empty(), EngineJsonContext.Default.Empty, EngineJsonContext.Default.Empty, null, closing.Token).ConfigureAwait(false);
                    _idle = engine;
                    return;
                }
                catch (EngineException)
                {
                    // Ended below; the next dump gets a new engine.
                }
            }

            await engine.DisposeAsync().ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync()
        {
            if (_idle is { } idle)
            {
                _idle = null;
                await idle.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
