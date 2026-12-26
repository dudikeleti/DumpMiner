// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using DumpMiner.AI;
using DumpMiner.Analysis;
using DumpMiner.Diff;
using DumpMiner.Dumps;
using DumpMiner.Engine;
using DumpMiner.Mcp;
using DumpMiner.Modules;

namespace DumpMiner.Desktop;

/// <summary>
/// The desktop host: serves the app's page over JSON-RPC (<see cref="HostProtocol"/>) and runs one engine process per
/// open dump. Requests on different dumps run at the same time; those on one dump run one after another.
/// </summary>
public sealed class HostServer : IAsyncDisposable
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly HostSettings _settings;
    private readonly JsonRpcWriter _rpc;
    private readonly DumpRegistry _dumps;

    // The folder each dump's objects are saved into, by the folder the user chose for them, kept until the dump closes.
    private readonly ConcurrentDictionary<(string Handle, string Parent), string> _objectFolders = new();
    private readonly AnalysisRunner _runner;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _running = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Task, byte> _requests = new();
    private readonly IdleCollector _idle = new();

    // The report each dump's last analysis returned to the page, stopped ones too, until the page closes the dump: explain
    // explains what the page shows. Kept by the host, not the registry, so a dump that the registry closed to open
    // another, while the page still shows it, can still be explained.
    private readonly ConcurrentDictionary<string, AnalysisReport> _reports = new(StringComparer.Ordinal);

    // The path each open dump was opened with, by handle.
    private readonly ConcurrentDictionary<string, string> _paths = new(StringComparer.Ordinal);

    // Each dump's conversation with a model, from the question that started it until a new one starts or the dump closes.
    private readonly ConcurrentDictionary<string, Conversation> _conversations = new(StringComparer.Ordinal);

    // The dumps a question is being answered about, or prepared for: one at a time per dump.
    private readonly ConcurrentDictionary<string, byte> _asking = new(StringComparer.Ordinal);

    // The OpenAI key the person saved in the app, from the shell; null until the shell sends it.
    private volatile SavedKey? _savedKey;

    private HostServer(Stream output, HostSettings settings, AnalysisRunner runner)
    {
        _settings = settings;
        _rpc = new JsonRpcWriter(output);
        _dumps = new DumpRegistry(settings.ToRegistrySettings());
        _runner = runner;
    }

    /// <summary>
    /// Serves requests from <paramref name="input"/> until it ends or <paramref name="cancellationToken"/> is cancelled,
    /// then cancels the requests that still run and ends every engine.
    /// </summary>
    /// <param name="input">Requests and notifications, one JSON object per line.</param>
    /// <param name="output">Responses and notifications, one JSON object per line.</param>
    /// <param name="settings">How to run engines.</param>
    /// <param name="runner">The rules the engines run; null for the built-in rules.</param>
    /// <param name="cancellationToken">Stops the host.</param>
    public static async Task RunAsync(Stream input, Stream output, HostSettings settings, AnalysisRunner? runner, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(settings);
        await using var server = new HostServer(output, settings, runner ?? AnalysisRunner.CreateDefault());
        await server.ServeAsync(input, cancellationToken).ConfigureAwait(false);
    }

    // Only RunAsync makes a server, so stopping it is not part of the public surface.
    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        try
        {
            foreach (CancellationTokenSource running in _running.Values)
            {
                await CancelAsync(running).ConfigureAwait(false);
            }

            await Task.WhenAll(_requests.Keys).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                foreach (Conversation conversation in _conversations.Values)
                {
                    await conversation.DisposeAsync().ConfigureAwait(false);
                }

                await _dumps.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                _idle.Dispose();
                _rpc.Dispose();
            }
        }
    }

    // The request may end, and dispose its source, between finding the source and cancelling it.
    private static async Task CancelAsync(CancellationTokenSource running)
    {
        try
        {
            await running.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // It ended: nothing is left to cancel.
        }
    }

    private async Task ServeAsync(Stream input, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(input, Utf8);
        try
        {
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                if (line.Length > 0)
                {
                    await ReceiveAsync(line).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stopping, as when the input ends.
        }
    }

    private async Task ReceiveAsync(string line)
    {
        JsonElement message;
        try
        {
            message = JsonElement.Parse(line);
        }
        catch (JsonException ex)
        {
            await _rpc.WriteErrorAsync(null, JsonRpc.ParseError, $"The line is not JSON: {ex.Message}", null).ConfigureAwait(false);
            return;
        }

        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("method", out JsonElement methodElement) || methodElement.ValueKind != JsonValueKind.String)
        {
            await _rpc.WriteErrorAsync(JsonRpc.IdOf(message), JsonRpc.InvalidRequest, "A request needs a method.", null).ConfigureAwait(false);
            return;
        }

        message.TryGetProperty("params", out JsonElement parameters);
        if (methodElement.ValueEquals(EngineProtocol.CancelRequest))
        {
            if (parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("id", out JsonElement cancelled)
                && _running.TryGetValue(cancelled.GetRawText(), out CancellationTokenSource? running))
            {
                await CancelAsync(running).ConfigureAwait(false);
            }

            return;
        }

        if (methodElement.ValueEquals(HostProtocol.ShellApiKey))
        {
            ReceiveSavedKey(parameters);
            return;
        }

        if (JsonRpc.IdOf(message) is not { } id)
        {
            // An unknown notification: JSON-RPC says it gets no answer.
            return;
        }

        var cancellation = new CancellationTokenSource();
        string key = id.GetRawText();
        if (!_running.TryAdd(key, cancellation))
        {
            cancellation.Dispose();
            await _rpc.WriteErrorAsync(id, JsonRpc.InvalidRequest, $"A request with the id {id.GetRawText()} is still running.", null).ConfigureAwait(false);
            return;
        }

        string method = methodElement.GetString()!;
        Task request = Task.Run(() => ServeRequestAsync(id, key, method, parameters, cancellation), CancellationToken.None);
        _requests.TryAdd(request, 0);
        _ = request.ContinueWith(done => _requests.TryRemove(done, out _), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task ServeRequestAsync(JsonElement id, string key, string method, JsonElement parameters, CancellationTokenSource cancellation)
    {
        _idle.Enter();
        try
        {
            Func<Task> answer = await DispatchAsync(id, method, parameters, cancellation.Token).ConfigureAwait(false);

            // The page may send the ID again as soon as it reads the answer, so the ID is free before the answer goes.
            _running.TryRemove(KeyValuePair.Create(key, cancellation));
            await answer().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The shell stopped reading: no one is left to answer.
        }
        finally
        {
            // Only this request's own entry: a later request may already use the ID.
            _running.TryRemove(KeyValuePair.Create(key, cancellation));
            cancellation.Dispose();
            _idle.Exit();
        }
    }

    // Returns how to answer, so the answer is written after the request is done with its ID.
    private async Task<Func<Task>> DispatchAsync(JsonElement id, string method, JsonElement parameters, CancellationToken cancellationToken)
    {
        try
        {
            switch (method)
            {
                case HostProtocol.Initialize:
                    JsonRpc.ReadParams(parameters, HostJsonContext.Default.Empty);
                    return Result(id, HostInfo.Current, HostJsonContext.Default.HostInfo);
                case HostProtocol.Rules:
                    JsonRpc.ReadParams(parameters, HostJsonContext.Default.Empty);
                    return Result(id, RuleCatalog.Create(_runner.Rules), AnalysisJsonContext.Default.RuleCatalog);
                case HostProtocol.Open:
                    return Result(id, await OpenAsync(JsonRpc.ReadParams(parameters, HostJsonContext.Default.OpenParams), cancellationToken).ConfigureAwait(false), HostJsonContext.Default.OpenResult);
                case HostProtocol.Analyze:
                    return Result(id, await AnalyzeAsync(id, JsonRpc.ReadParams(parameters, HostJsonContext.Default.AnalyzeParams), cancellationToken).ConfigureAwait(false), AnalysisJsonContext.Default.AnalysisReport);
                case HostProtocol.Diff:
                    return Result(id, await DiffAsync(JsonRpc.ReadParams(parameters, HostJsonContext.Default.DiffParams), cancellationToken).ConfigureAwait(false), AnalysisJsonContext.Default.DiffReport);
                case HostProtocol.Explain:
                    return Result(id, await ExplainAsync(JsonRpc.ReadParams(parameters, HostJsonContext.Default.ExplainParams), cancellationToken).ConfigureAwait(false), AnalysisJsonContext.Default.Explanation);
                case HostProtocol.Ask:
                    return Result(id, await AskAsync(id, JsonRpc.ReadParams(parameters, HostJsonContext.Default.AskParams), cancellationToken).ConfigureAwait(false), AnalysisJsonContext.Default.Investigation);
                case HostProtocol.Models:
                    return Result(id, await ListModelsAsync(JsonRpc.ReadParams(parameters, HostJsonContext.Default.ModelsParams), cancellationToken).ConfigureAwait(false), HostJsonContext.Default.ModelList);
                case HostProtocol.PullModel:
                    await PullModelAsync(id, JsonRpc.ReadParams(parameters, HostJsonContext.Default.PullModelParams), cancellationToken).ConfigureAwait(false);
                    return Result(id, new Empty(), HostJsonContext.Default.Empty);
                case HostProtocol.SaveModules:
                    return Result(id, await SaveModulesAsync(JsonRpc.ReadParams(parameters, HostJsonContext.Default.SaveModulesParams), cancellationToken).ConfigureAwait(false), AnalysisJsonContext.Default.ModuleReport);
                case HostProtocol.SaveObject:
                    return Result(id, await SaveObjectAsync(JsonRpc.ReadParams(parameters, HostJsonContext.Default.SaveObjectParams), cancellationToken).ConfigureAwait(false), AnalysisJsonContext.Default.ObjectReport);
                case HostProtocol.SaveMemory:
                    return Result(id, await SaveMemoryAsync(JsonRpc.ReadParams(parameters, HostJsonContext.Default.SaveMemoryParams), cancellationToken).ConfigureAwait(false), AnalysisJsonContext.Default.MemoryReadReport);
                case HostProtocol.Reproduce:
                    return Result(id, await ReproduceAsync(JsonRpc.ReadParams(parameters, HostJsonContext.Default.ReproduceParams), cancellationToken).ConfigureAwait(false), AnalysisJsonContext.Default.ReproduceReport);
                case HostProtocol.DumpsBeside:
                    return Result(id, DumpsBeside(JsonRpc.ReadParams(parameters, HostJsonContext.Default.HandleParams).Handle), HostJsonContext.Default.DumpFolder);
                case HostProtocol.DumpsIn:
                    return Result(id, DumpsIn(JsonRpc.ReadParams(parameters, HostJsonContext.Default.FolderParams).Folder), HostJsonContext.Default.DumpList);
                case HostProtocol.Queries:
                    JsonRpc.ReadParams(parameters, HostJsonContext.Default.Empty);
                    return Result(id, QueryCatalog.Create(), AnalysisJsonContext.Default.QueryCatalog);
                case HostProtocol.ReadyQuery:
                    return Result(id, await ReadyQueryAsync(JsonRpc.ReadParams(parameters, HostJsonContext.Default.ReadyQueryParams), cancellationToken).ConfigureAwait(false), AnalysisJsonContext.Default.HeapQueryReport);
                case HostProtocol.Close:
                    string closed = JsonRpc.ReadParams(parameters, HostJsonContext.Default.HandleParams).Handle;
                    _reports.TryRemove(closed, out _);
                    _paths.TryRemove(closed, out _);
                    if (_conversations.TryRemove(closed, out Conversation? ended))
                    {
                        await ended.DisposeAsync().ConfigureAwait(false);
                    }

                    foreach (var folder in _objectFolders.Keys.Where(k => k.Handle == closed))
                    {
                        _objectFolders.TryRemove(folder, out _);
                    }

                    await _dumps.CloseAsync(closed).ConfigureAwait(false);
                    return Result(id, new Empty(), HostJsonContext.Default.Empty);
                case var engineMethod when HostProtocol.EngineMethods.Contains(engineMethod):
                    return Result(id, await ForwardAsync(engineMethod, parameters, cancellationToken).ConfigureAwait(false), HostJsonContext.Default.JsonElement);
                default:
                    return Error(id, JsonRpc.MethodNotFound, $"There is no method {method}.", null);
            }
        }
        catch (JsonRpcParamsException ex)
        {
            return Error(id, JsonRpc.InvalidParams, ex.Message, Detail(ErrorCode.InvalidArguments, ex.Message));
        }
        catch (EngineException ex)
        {
            return Error(id, ex.Error.Code == ErrorCode.InvalidArguments ? JsonRpc.InvalidParams : EngineProtocol.RequestFailed, ex.Error.Message, WithLog(ex.Error));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Failure(id, ErrorCode.Cancelled, $"The {method} request was cancelled.");
        }
        catch (Exception ex) when (OutOfResources.Error(ex, $"it worked on the {method} request") is { } limit)
        {
            _settings.Log($"The {method} request ran out of resources: {ex}");
            return Failure(id, limit.Code, limit.Message, limit.Hint);
        }
        catch (Exception ex) when (ex is not (IOException or ObjectDisposedException))
        {
            _settings.Log($"The {method} request failed: {ex}");
            return Failure(id, ErrorCode.InternalError, $"DumpMiner failed unexpectedly: {ex.GetType().Name}: {ex.Message}", ReportHint);
        }
    }

    /// <summary>Where to report a bug in DumpMiner, and the log to attach when the shell keeps one.</summary>
    private string ReportHint => _settings.LogFile is { } log
        ? $"Please report it at https://github.com/dudikeleti/DumpMiner/issues, and attach {log}."
        : "Please report it at https://github.com/dudikeleti/DumpMiner/issues.";

    /// <summary>
    /// An engine's error with the shell's log named where the person needs it: a bug to report, or an engine that ended,
    /// whose last lines are in the log.
    /// </summary>
    private ErrorDetail WithLog(ErrorDetail error) => (error.Code, _settings.LogFile) switch
    {
        (ErrorCode.InternalError, not null) => error with { Hint = ReportHint },
        (ErrorCode.EngineCrashed, { } log) => error with { Hint = $"{error.Hint} What the engine wrote before it ended is in {log}." },
        _ => error,
    };

    private Func<Task> Result<T>(JsonElement id, T result, JsonTypeInfo<T> type) => () => _rpc.WriteResultAsync(id, result, type);

    private Func<Task> Error(JsonElement id, int code, string message, ErrorDetail? data) => () => _rpc.WriteErrorAsync(id, code, message, data);

    private Func<Task> Failure(JsonElement id, ErrorCode code, string message, string? hint = null) =>
        Error(id, EngineProtocol.RequestFailed, message, Detail(code, message, hint));

    private async Task<OpenResult> OpenAsync(OpenParams parameters, CancellationToken cancellationToken)
    {
        string path = parameters.Path;

        // The page names files the user chose, but a script injected into it could name others: a network path would
        // make Windows sign in to that host with the user's credentials, so only paths on this machine are opened.
        if (!DacLocator.IsLocalPath(path))
        {
            throw new JsonRpcParamsException("path must be a full path on this machine, such as C:\\dumps\\app.dmp or /dumps/app.dmp: network and device paths are not opened.");
        }

        if (!File.Exists(path))
        {
            throw new EngineException(FolderDumps.NotFound(path));
        }

        if (parameters.ProgramFolder is { } programFolder)
        {
            if (!DacLocator.IsLocalPath(programFolder))
            {
                throw new JsonRpcParamsException("programFolder must be a full path on this machine, such as C:\\apps\\shop or /apps/shop: network and device paths are not read.");
            }

            if (ProgramFiles.Unusable(programFolder) is { } unusable)
            {
                throw new EngineException(Detail(ErrorCode.InvalidArguments, unusable, "Choose the folder that holds the program's files, such as its publish folder."));
            }
        }

        // The page never names a DAC: one it chose would load native code into the engine.
        var request = new OpenRequest
        {
            Path = path,
            VerifyDacSignature = _settings.VerifyDacSignature,
            SymbolServers = _settings.SymbolServers,
            SymbolCache = _settings.SymbolCache,
            Offline = _settings.Offline,
            ProgramFolder = parameters.ProgramFolder,
        };
        RegisteredDump dump = await _dumps.OpenAsync(request, cancellationToken).ConfigureAwait(false);
        _paths[dump.Handle] = dump.Path;
        return new OpenResult { Handle = dump.Handle, Info = dump.Info, NotCompared = HeapCensus.Shortfall(dump.Info.Dump) };
    }

    private static DumpList DumpsIn(string folder)
    {
        // As for a dump: a network path would make Windows sign in to that host with the user's credentials.
        if (!DacLocator.IsLocalPath(folder))
        {
            throw new JsonRpcParamsException("folder must be a full path on this machine, such as C:\\dumps or /dumps: network and device paths are not read.");
        }

        return Directory.Exists(folder)
            ? FolderDumps.In(folder)
            : throw new EngineException(Detail(ErrorCode.DumpNotFound, $"Folder not found: {folder}"));
    }

    // From the path the dump was opened with, so that the list does not wait for the dump's engine.
    private DumpFolder DumpsBeside(string handle) =>
        _paths.TryGetValue(handle, out string? path)
            ? FolderDumps.Beside(path)
            : throw new EngineException(Detail(ErrorCode.UnknownHandle, $"There is no open dump with the handle {handle}.", HostSettings.UnknownHandleHint));

    private async Task<DiffReport> DiffAsync(DiffParams parameters, CancellationToken cancellationToken)
    {
        if (parameters.Handles.Count < 2)
        {
            throw new JsonRpcParamsException("handles must name at least two dumps.");
        }

        if (parameters.Handles.Any(string.IsNullOrWhiteSpace))
        {
            throw new JsonRpcParamsException("handles has an empty handle.");
        }

        if (parameters.Handles.Distinct(StringComparer.Ordinal).Count() != parameters.Handles.Count)
        {
            throw new JsonRpcParamsException("handles names a dump more than once.");
        }

        // More dumps than the host keeps open cannot all be open: opening the last closed the first.
        if (parameters.Handles.Count > _settings.MaxOpenDumps)
        {
            throw new JsonRpcParamsException(string.Create(CultureInfo.InvariantCulture, $"handles names {parameters.Handles.Count} dumps, but this host keeps at most {_settings.MaxOpenDumps} open."));
        }

        if (parameters.MinBytes < 0 || parameters.MinCount < 0 || parameters.Top < 0)
        {
            throw new JsonRpcParamsException("minBytes, minCount and top must not be negative.");
        }

        // Each dump's engine takes its census, at once: they are separate processes. The diff of the censuses is cheap.
        long start = Stopwatch.GetTimestamp();
        var request = new CensusRequest { Owners = parameters.Owners };
        HeapCensus[] censuses = await Task.WhenAll(parameters.Handles.Select(handle => _dumps.UseAsync(
            handle,
            (_, engine, budget) => engine.RequestAsync(EngineProtocol.Census, request, EngineJsonContext.Default.CensusRequest, EngineJsonContext.Default.HeapCensus, null, budget.Token),
            cancellationToken))).ConfigureAwait(false);
        try
        {
            return DumpDiff.Compare(censuses, new DiffOptions { MinBytes = parameters.MinBytes, MinCount = parameters.MinCount, Top = parameters.Top, Owners = parameters.Owners }, start);
        }
        catch (ArgumentException ex) when (ex.ParamName == "censuses")
        {
            // The censuses come from one build, so only a dump can make them unfit: owners that do not form a tree.
            throw new EngineException(Detail(
                ErrorCode.DumpUnreadable,
                "The dumps cannot be compared: the owners measured in one of them do not form a tree.",
                "A dump is probably damaged. Compare the types of the dumps alone."));
        }
    }

    private Task<AnalysisReport> AnalyzeAsync(JsonElement id, AnalyzeParams parameters, CancellationToken cancellationToken)
    {
        if (parameters.Rules is { Count: 0 })
        {
            throw new JsonRpcParamsException("rules lists no rule; leave it out to run every rule.");
        }

        if (parameters.Rules?.Any(string.IsNullOrWhiteSpace) == true)
        {
            throw new JsonRpcParamsException("rules has an empty rule ID.");
        }

        if (parameters.TimeLimitSeconds is { } seconds && (seconds <= 0 || seconds > AnalysisOptions.MaxTimeLimit.TotalSeconds))
        {
            throw new JsonRpcParamsException(string.Create(CultureInfo.InvariantCulture, $"timeLimitSeconds must be more than 0 and at most {AnalysisOptions.MaxTimeLimit.TotalSeconds}."));
        }

        return _dumps.UseAsync(
            parameters.Handle,
            async (dump, engine, budget) =>
            {
                // The analysis stops at the chosen limit or at the call's, whichever comes first; the verdict names that
                // limit as it was set, not the part of the call's left after opening the dump.
                TimeSpan? chosen = parameters.TimeLimitSeconds is { } requested ? TimeSpan.FromSeconds(requested) : null;
                var options = new AnalysisOptions
                {
                    RuleIds = parameters.Rules?.Select(r => r.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal),
                    MaxCost = parameters.MaxCost ?? RuleCost.Heap,
                    TimeLimit = chosen < budget.Remaining ? chosen : budget.Remaining,
                    StatedTimeLimit = chosen <= budget.Limit ? chosen : budget.Limit,
                };
                AnalysisReport report;
                try
                {
                    report = await EngineAnalysis.AnalyzeAsync(
                        engine,
                        _runner,
                        dump.Info.Dump,
                        options,
                        opening: TimeSpan.Zero,
                        rule => Notify(new AnalysisProgress { RequestId = id, Handle = dump.Handle, Run = rule.Run, Findings = rule.Findings }),
                        stage => Notify(new AnalysisProgress { RequestId = id, Handle = dump.Handle, StageCost = stage.Cost, Verdict = stage.Verdict }),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (ArgumentException ex)
                {
                    throw new EngineException(Detail(ErrorCode.UnknownRule, ex.Message));
                }

                // A cancelled analysis lacks rules the page did not stop on purpose; later requests must not take it
                // for the dump's result.
                if (!cancellationToken.IsCancellationRequested)
                {
                    dump.LatestReport = report;
                }

                // The page shows it either way, so it is the one to explain.
                _reports[dump.Handle] = report;
                return report;
            },
            cancellationToken);
    }

    private async Task<Explanation> ExplainAsync(ExplainParams parameters, CancellationToken cancellationToken)
    {
        if (parameters.Question is { Length: > ExplainParams.MaxQuestionLength })
        {
            throw new JsonRpcParamsException(string.Create(CultureInfo.InvariantCulture, $"question has more than {ExplainParams.MaxQuestionLength} characters."));
        }

        if (parameters.FindingIds?.Any(string.IsNullOrWhiteSpace) == true)
        {
            throw new JsonRpcParamsException("findingIds has an empty finding ID.");
        }

        ModelSettings model = ResolveModel(parameters.Provider, parameters.Model, parameters.Endpoint, parameters.Send);
        if (!_reports.TryGetValue(parameters.Handle, out AnalysisReport? report))
        {
            throw new JsonRpcParamsException($"There is no analysis of {parameters.Handle} to explain: analyze the dump first.");
        }

        var request = new ExplanationRequest
        {
            Question = string.IsNullOrWhiteSpace(parameters.Question) ? null : parameters.Question.Trim(),
            FindingIds = [.. (parameters.FindingIds ?? []).Select(f => f.ToUpperInvariant()).Distinct(StringComparer.Ordinal)],
            IncludeExceptionMessages = parameters.IncludeExceptionMessages,
            IncludePaths = parameters.IncludePaths,
        };
        if (request.FindingIds.FirstOrDefault(f => !report.Findings.Any(found => found.Id == f)) is { } unknown)
        {
            throw new JsonRpcParamsException($"The report has no finding {unknown}.");
        }

        using ModelConnection connection = ModelConnection.Create(model);
        var explainer = new Explainer(connection);
        return parameters.Send
            ? await explainer.ExplainAsync(report, request, cancellationToken).ConfigureAwait(false)
            : explainer.Prepare(report, request);
    }

    private async Task<Investigation> AskAsync(JsonElement id, AskParams parameters, CancellationToken cancellationToken)
    {
        string question = parameters.Question.Trim();
        if (question.Length == 0)
        {
            throw new JsonRpcParamsException("question is empty.");
        }

        if (question.Length > ExplainParams.MaxQuestionLength)
        {
            throw new JsonRpcParamsException(string.Create(CultureInfo.InvariantCulture, $"question has more than {ExplainParams.MaxQuestionLength} characters."));
        }

        if (parameters.MaxToolCalls is < 0 or > Investigator.MostToolCalls)
        {
            throw new JsonRpcParamsException(string.Create(CultureInfo.InvariantCulture, $"maxToolCalls must be from 0 to {Investigator.MostToolCalls}."));
        }

        InvestigationPlace? place = parameters.Place is { } given ? given with { Value = given.Value.Trim() } : null;
        if (place is not null && Investigator.PlaceProblem(place) is { } problem)
        {
            throw new JsonRpcParamsException($"place: {problem}");
        }

        if (parameters.Continue && !parameters.Send)
        {
            throw new JsonRpcParamsException("Only a new conversation can be prepared without sending: leave out continue, or send.");
        }

        ModelSettings model = ResolveModel(parameters.Provider, parameters.Model, parameters.Endpoint, parameters.Send);
        if (!_reports.TryGetValue(parameters.Handle, out AnalysisReport? report))
        {
            throw new JsonRpcParamsException($"There is no analysis of {parameters.Handle} to ask about: analyze the dump first.");
        }

        string dumpName = Path.GetFileName(report.Dump.Path);
        var request = new InvestigationRequest
        {
            Question = question,
            Place = place,
            MaxToolCalls = parameters.MaxToolCalls,
            IncludePaths = parameters.IncludePaths,
            IncludeExceptionMessages = parameters.IncludeExceptionMessages,
            IncludeObjectContents = parameters.IncludeObjectContents,
        };
        var terms = new ConversationTerms(model, request.IncludePaths, request.IncludeExceptionMessages, request.IncludeObjectContents);
        if (!_asking.TryAdd(parameters.Handle, 0))
        {
            throw new JsonRpcParamsException($"A question about {parameters.Handle} is still being answered: stop it, or wait for its answer.");
        }

        try
        {
            if (!parameters.Send)
            {
                await using InvestigationToolHost tools = Tools(parameters.Handle, dumpName, request);
                using var connection = ModelConnection.Create(model);
                return await new Investigator(connection, _runner.Rules).PrepareAsync(tools, request, cancellationToken).ConfigureAwait(false);
            }

            Conversation conversation;
            if (parameters.Continue)
            {
                if (!_conversations.TryGetValue(parameters.Handle, out Conversation? going))
                {
                    throw new JsonRpcParamsException($"There is no conversation about {parameters.Handle} to continue: ask without continue to start one.");
                }

                if (going.Terms != terms)
                {
                    throw new JsonRpcParamsException("The conversation continues only with the model and the privacy settings it started with: ask without continue to start a new one.");
                }

                conversation = going;
            }
            else
            {
                conversation = new Conversation(terms, Tools(parameters.Handle, dumpName, request), _runner.Rules);
                if (_conversations.TryRemove(parameters.Handle, out Conversation? ended))
                {
                    await ended.DisposeAsync().ConfigureAwait(false);
                }

                _conversations[parameters.Handle] = conversation;
            }

            var observer = new AskObserver(this, id, parameters.Handle);
            return await conversation.Questions.AskAsync(request, observer, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _asking.TryRemove(parameters.Handle, out _);
        }
    }

    // The MCP server's tools on the dump's own engine, with the question's privacy settings; the analysis is the
    // report the page shows.
    private InvestigationToolHost Tools(string handle, string dumpName, InvestigationRequest request)
    {
        var settings = new McpServerSettings
        {
            Engine = _settings.Engine,
            Log = _settings.Log,
            IncludePaths = request.IncludePaths,
            IncludeExceptionMessages = request.IncludeExceptionMessages,
            IncludeObjectContents = request.IncludeObjectContents,
            VerifyDacSignature = _settings.VerifyDacSignature,
            SymbolServers = _settings.SymbolServers,
            SymbolCache = _settings.SymbolCache,
            Offline = _settings.Offline,
        };
        return InvestigationToolHost.Over(_dumps, handle, dumpName, () => _reports.GetValueOrDefault(handle), settings);
    }

    // What a conversation keeps from its first question: a question with other terms starts a new one.
    private sealed record ConversationTerms(ModelSettings Model, bool IncludePaths, bool IncludeExceptionMessages, bool IncludeObjectContents);

    private sealed class Conversation : IAsyncDisposable
    {
        private readonly InvestigationToolHost _tools;
        private readonly ModelConnection _connection;

        public Conversation(ConversationTerms terms, InvestigationToolHost tools, IEnumerable<RuleDescriptor> rules)
        {
            Terms = terms;
            _tools = tools;
            _connection = ModelConnection.Create(terms.Model);
            Questions = new Investigator(_connection, rules).Converse(tools);
        }

        public ConversationTerms Terms { get; }

        public Investigator.Conversation Questions { get; }

        public async ValueTask DisposeAsync()
        {
            _connection.Dispose();
            await _tools.DisposeAsync().ConfigureAwait(false);
        }
    }

    // Tells the page of each step as it starts and ends, in order, on the investigation's own thread.
    private sealed class AskObserver(HostServer host, JsonElement id, string handle) : IInvestigationObserver
    {
        public void Calling(InvestigationCall starting) => Notify(new AskProgress { RequestId = id, Handle = handle, Calling = starting });

        public void Called(InvestigationStep ended) => Notify(new AskProgress { RequestId = id, Handle = handle, Called = ended });

        public void Asking(int request) => Notify(new AskProgress { RequestId = id, Handle = handle, Asking = request });

        private void Notify(AskProgress progress) => host.Notify(HostProtocol.AskProgressNotification, progress, HostJsonContext.Default.AskProgress);
    }

    private async Task<ModelList> ListModelsAsync(ModelsParams parameters, CancellationToken cancellationToken)
    {
        ModelEndpoint endpoint = ResolveEndpoint(parameters.Provider, parameters.Endpoint);
        ModelList list = await ModelCatalog.ListAsync(endpoint, ReadApiKey(endpoint), cancellationToken).ConfigureAwait(false);
        return list is { ApiKeyFound: false, Error.Code: ErrorCode.AINotConfigured } && _settings.ShellToken is not null ? list with { Error = NoSavedKey() } : list;
    }

    // Only the shell knows the token; a message without it, which only the page could have sent, changes nothing and
    // is answered with nothing, so the page cannot learn whether a key is saved either.
    private void ReceiveSavedKey(JsonElement parameters)
    {
        ShellApiKeyParams given;
        try
        {
            given = JsonRpc.ReadParams(parameters, HostJsonContext.Default.ShellApiKeyParams);
        }
        catch (JsonRpcParamsException)
        {
            given = new ShellApiKeyParams { Token = "" };
        }

        if (_settings.ShellToken is not { } token || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given.Token), Encoding.UTF8.GetBytes(token)))
        {
            _settings.Log($"Ignored a {HostProtocol.ShellApiKey} message that does not carry the shell's token.");
            return;
        }

        _savedKey = new SavedKey(given.Key is { } key && key.Trim() is { Length: > 0 } trimmed ? trimmed : null, given.Error);
    }

    // The saved key wins over the environment's: the person typed it in the app, where they also see which key is used.
    private ApiKey? ReadApiKey(ModelEndpoint endpoint)
    {
        if (endpoint.ApiKeyVariable == ModelSettings.DefaultApiKeyVariable && _savedKey?.Value is { } saved)
        {
            return new ApiKey { Value = saved, Source = SavedKeySource, ReplaceHint = "Change the OpenAI key in the AI settings." };
        }

        ApiKey? key = ModelSettings.ReadApiKey(endpoint, _settings.Environment);
        return key is not null && _settings.ShellToken is not null
            ? key with { ReplaceHint = $"Set a valid key in the AI settings: DumpMiner uses the key saved there instead of {endpoint.ApiKeyVariable}." }
            : key;
    }

    // The environment the model settings are read from, with the saved key in place of the environment's.
    private string? ReadVariable(string name) =>
        name == ModelSettings.DefaultApiKeyVariable && _savedKey?.Value is { } saved ? saved : _settings.Environment(name);

    private const string SavedKeySource = "the key saved in DumpMiner";

    private ErrorDetail NoSavedKey() => _savedKey?.Error is { } error
        ? Detail(ErrorCode.AINotConfigured, error, $"Set the OpenAI key again in the AI settings, or set {ModelSettings.DefaultApiKeyVariable} in DumpMiner's environment.")
        : Detail(ErrorCode.AINotConfigured, "DumpMiner has no OpenAI API key yet.", "Set the OpenAI key in the AI settings.");

    // A class, not a record: a record's ToString would print the key.
    private sealed class SavedKey(string? value, string? error)
    {
        public string? Value { get; } = value;

        public string? Error { get; } = error;
    }

    private async Task PullModelAsync(JsonElement id, PullModelParams parameters, CancellationToken cancellationToken)
    {
        if (!ModelCatalog.DownloadableOllamaModels.Contains(parameters.Model, StringComparer.Ordinal))
        {
            throw new JsonRpcParamsException($"The app downloads only {string.Join(", ", ModelCatalog.DownloadableOllamaModels)}. Download other models with ollama pull.");
        }

        ModelEndpoint endpoint = ResolveEndpoint("ollama", endpoint: null);
        ErrorDetail? failure = await ModelCatalog.PullAsync(
            endpoint,
            parameters.Model,
            step => Notify(HostProtocol.PullModelProgressNotification, new PullModelProgress { RequestId = id, Step = step }, HostJsonContext.Default.PullModelProgress),
            cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            throw new EngineException(failure);
        }
    }

    // Where a provider is, refused before its key is read unless it is a destination of the app.
    private ModelEndpoint ResolveEndpoint(string? provider, string? endpoint)
    {
        try
        {
            ModelEndpoint resolved = ModelSettings.ResolveEndpoint(provider, endpoint, ReadVariable);
            return IsAppDestination(resolved.Endpoint) ? resolved : throw new EngineException(NotAppDestination(resolved.Endpoint));
        }
        catch (ModelConfigurationException ex)
        {
            throw new EngineException(Detail(ex.Code, ex.Message, AppHint(ex)));
        }
    }

    private static ErrorDetail NotAppDestination(Uri endpoint) => Detail(
        ErrorCode.InvalidArguments,
        $"The app sends to a model on this machine or to {OpenAIHost}, not to {endpoint.Host}.",
        $"Use a model on this machine, or OpenAI. To reach another service, use dumpminer explain. Check DUMPMINER_AI_ENDPOINT and OLLAMA_HOST in DumpMiner's environment if the AI settings name no other server.");

    /// <summary>
    /// The model to ask, as <c>dumpminer explain</c> resolves it from its options and the environment, but only on this
    /// machine or at api.openai.com: the page shows text from the dump, and a script that got into it must not be able to
    /// make the host send the report, or a key, to a server of its choosing.
    /// </summary>
    private ModelSettings ResolveModel(string? provider, string? model, string? endpoint, bool send)
    {
        try
        {
            // First without the key, so a destination the app does not send to is refused before a key is read for it.
            ModelSettings settings = ModelSettings.Resolve(provider, model, endpoint, apiKeyVariable: null, ReadVariable, dryRun: true);
            if (!IsAppDestination(settings.Endpoint))
            {
                throw new EngineException(NotAppDestination(settings.Endpoint));
            }

            return send ? ModelSettings.Resolve(provider, model, endpoint, apiKeyVariable: null, ReadVariable) : settings;
        }
        catch (ModelConfigurationException ex) when (IsMissingKey(ex) && _settings.ShellToken is not null)
        {
            throw new EngineException(NoSavedKey());
        }
        catch (ModelConfigurationException ex)
        {
            throw new EngineException(Detail(ex.Code, ex.Message, AppHint(ex)));
        }
    }

    private const string OpenAIHost = "api.openai.com";

    private static bool IsAppDestination(Uri endpoint) =>
        (endpoint.Scheme == Uri.UriSchemeHttps && string.Equals(endpoint.IdnHost, OpenAIHost, StringComparison.OrdinalIgnoreCase)) || IsLoopback(endpoint);

    private static bool IsLoopback(Uri endpoint) =>
        endpoint.IsLoopback || (System.Net.IPAddress.TryParse(endpoint.Host.Trim('[', ']'), out System.Net.IPAddress? address) && System.Net.IPAddress.IsLoopback(address));

    private static bool IsMissingKey(ModelConfigurationException ex) => ex.Code == ErrorCode.AINotConfigured && ex.Message.Contains("API key", StringComparison.Ordinal);

    // The command-line tool's hints name its options; the app has settings instead.
    private static string AppHint(ModelConfigurationException ex) => ex.Code switch
    {
        ErrorCode.AINotConfigured when IsMissingKey(ex) => $"Set {ModelSettings.DefaultApiKeyVariable} in DumpMiner's environment, then start DumpMiner again.",
        ErrorCode.AINotConfigured => "Choose a model in the AI settings.",
        _ => $"Check the AI settings, and {ModelSettings.EndpointVariable}, OLLAMA_HOST and {ModelSettings.TimeoutVariable} in DumpMiner's environment.",
    };

    // Progress arrives on the engine's reader thread, in order; writing it there keeps it in order and ahead of the
    // report.
    private void Notify(AnalysisProgress progress) => Notify(HostProtocol.AnalyzeProgressNotification, progress, HostJsonContext.Default.AnalysisProgress);

    private void Notify<T>(string method, T value, JsonTypeInfo<T> type)
    {
        try
        {
            _rpc.WriteNotificationAsync(method, value, type).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The shell stopped reading; the request ends when the host stops.
        }
    }

    private Task<JsonElement> ForwardAsync(string method, JsonElement parameters, CancellationToken cancellationToken)
    {
        if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("handle", out JsonElement value) || value.ValueKind != JsonValueKind.String)
        {
            throw new JsonRpcParamsException("handle is missing: name the open dump with the handle that open returned.");
        }

        // Only the host chooses the files a request writes: see SaveObjectAsync and SaveMemoryAsync.
        if (method == EngineProtocol.ReadObject && parameters.TryGetProperty("save", out _))
        {
            throw new JsonRpcParamsException("object does not save: saveObject writes an object into a new file in a folder the user chose.");
        }

        if (method == EngineProtocol.ReadMemory && parameters.TryGetProperty("save", out _))
        {
            throw new JsonRpcParamsException("read-memory does not save: saveMemory writes a range into a new file in a folder the user chose.");
        }

        string handle = value.GetString()!;
        JsonElement forwarded = WithoutHandle(parameters);
        Func<RegisteredDump, EngineClient, CallBudget, Task<JsonElement>> forward =
            (_, engine, budget) => engine.RequestAsync(method, forwarded, HostJsonContext.Default.JsonElement, HostJsonContext.Default.JsonElement, notification: null, budget.Token);

        // An object's retained size needs the heap's dominators, which only the dump's first engine keeps.
        bool quick = EngineProtocol.QuickMethods.Contains(method) && !(forwarded.TryGetProperty("retained", out JsonElement retained) && retained.ValueKind == JsonValueKind.True);
        return quick ? _dumps.UseAnyAsync(handle, forward, cancellationToken) : _dumps.UseAsync(handle, forward, cancellationToken);
    }

    // The page names folders the user chose; the engine checks that they are full paths of folders it may show a rerun.
    private Task<ReproduceReport> ReproduceAsync(ReproduceParams parameters, CancellationToken cancellationToken)
    {
        EngineLaunch worker = _settings.Rerun ?? throw new EngineException(Detail(ErrorCode.InvalidArguments, "This host does not run frames again.", "Start the host with the command-line tool's host command."));
        if (parameters.TimeLimitSeconds is < 1 or > ReproduceParams.MaxTimeLimitSeconds)
        {
            throw new JsonRpcParamsException($"timeLimitSeconds must be from 1 to {ReproduceParams.MaxTimeLimitSeconds}.");
        }

        var request = new ReproduceRequest
        {
            Worker = worker,
            Thread = parameters.Thread,
            Frame = parameters.Frame,
            Program = parameters.Program,
            Fixed = parameters.Fixed,
            TimeLimitSeconds = parameters.TimeLimitSeconds,
        };
        return _dumps.UseAsync(
            parameters.Handle,
            (_, engine, budget) => engine.RequestAsync(EngineProtocol.Reproduce, request, EngineJsonContext.Default.ReproduceRequest, AnalysisJsonContext.Default.ReproduceReport, notification: null, budget.Token),
            cancellationToken);
    }

    private Task<ModuleReport> SaveModulesAsync(SaveModulesParams parameters, CancellationToken cancellationToken) =>
        _dumps.UseAsync(
            parameters.Handle,
            (dump, engine, budget) =>
            {
                string folder = NewFolder(parameters.Folder, () => OutputFolder.Create(parameters.Folder, dump.Path, "modules"));
                var request = new ExtractRequest { Folder = folder, Names = parameters.Names, ImageBases = parameters.ImageBases };
                return engine.RequestAsync(EngineProtocol.Extract, request, EngineJsonContext.Default.ExtractRequest, AnalysisJsonContext.Default.ModuleReport, notification: null, budget.Token);
            },
            cancellationToken);

    private Task<ObjectReport> SaveObjectAsync(SaveObjectParams parameters, CancellationToken cancellationToken) =>
        _dumps.UseAsync(
            parameters.Handle,
            async (dump, engine, budget) =>
            {
                // What the object is decides the file's name and extension, so it is read before the file is chosen.
                var read = new ObjectRequest { Address = parameters.Address, MaxElements = 1, MaxTextLength = 1 };
                ObjectReport target = await engine.RequestAsync(EngineProtocol.ReadObject, read, EngineJsonContext.Default.ObjectRequest, AnalysisJsonContext.Default.ObjectReport, notification: null, budget.Token).ConfigureAwait(false);
                if (target.Target is not { } heapObject)
                {
                    return target;
                }

                string folder = NewFolder(parameters.Folder, () => ObjectFolder(dump, parameters.Folder));
                SavedContent content = ObjectFile.ContentOf(heapObject.Type, target.Elements?.ElementType, parameters.Raw);
                var save = read with { Save = new ObjectSave { Path = ObjectFile.NewPath(folder, heapObject.Address, heapObject.Type, content), Raw = parameters.Raw } };
                return await engine.RequestAsync(EngineProtocol.ReadObject, save, EngineJsonContext.Default.ObjectRequest, AnalysisJsonContext.Default.ObjectReport, notification: null, budget.Token).ConfigureAwait(false);
            },
            cancellationToken);

    // One folder for the objects and ranges of memory each dump saves into each folder the user chose, made on its first save.
    private string ObjectFolder(RegisteredDump dump, string parent) =>
        _objectFolders.AddOrUpdate(
            (dump.Handle, Path.GetFullPath(parent)),
            _ => OutputFolder.Create(parent, dump.Path, "objects"),
            (_, kept) => Directory.Exists(kept) ? kept : OutputFolder.Create(parent, dump.Path, "objects"));

    private Task<MemoryReadReport> SaveMemoryAsync(SaveMemoryParams parameters, CancellationToken cancellationToken) =>
        _dumps.UseAsync(
            parameters.Handle,
            (dump, engine, budget) =>
            {
                if (!ObjectReport.TryParseAddress(parameters.Address, out _))
                {
                    throw new JsonRpcParamsException($"address must be {ObjectReport.AddressFormat}.");
                }

                string folder = NewFolder(parameters.Folder, () => ObjectFolder(dump, parameters.Folder));
                var request = new MemoryReadRequest
                {
                    Address = parameters.Address,
                    Length = parameters.Length,
                    Save = new MemorySave { Path = MemoryReadReport.NewPath(folder, parameters.Address.ToLowerInvariant(), parameters.Length), FillUnreadable = parameters.FillUnreadable },
                };
                return engine.RequestAsync(EngineProtocol.ReadMemory, request, EngineJsonContext.Default.MemoryReadRequest, AnalysisJsonContext.Default.MemoryReadReport, notification: null, budget.Token);
            },
            cancellationToken);

    private Task<HeapQueryReport> ReadyQueryAsync(ReadyQueryParams parameters, CancellationToken cancellationToken)
    {
        var request = new QueryRequest { Query = QueryOf(parameters), Skip = parameters.Skip, Top = parameters.Top };
        return _dumps.UseAsync(
            parameters.Handle,
            (_, engine, budget) => engine.RequestAsync(EngineProtocol.Query, request, EngineJsonContext.Default.QueryRequest, AnalysisJsonContext.Default.HeapQueryReport, notification: null, budget.Token),
            cancellationToken);
    }

    private static HeapQuery QueryOf(ReadyQueryParams parameters)
    {
        ReadyQuery ready;
        HeapQuery query;
        try
        {
            ready = ReadyQueries.Get(parameters.Ready);
            query = ready.With(parameters.Set);
        }
        catch (ArgumentException ex)
        {
            throw new JsonRpcParamsException(ex.Message);
        }

        if (parameters.Group is not { } group)
        {
            return query;
        }

        // With a key too few, the query would find the objects of other groups too.
        return group.Keys.Count == (query.GroupBy?.Count ?? 0) && ready.ObjectsOf(query, group) is { } members
            ? members
            : throw new JsonRpcParamsException($"group is no group of {parameters.Ready} whose objects a query can list.");
    }

    /// <summary>A new folder inside the one the user chose, which must be a full path on this machine.</summary>
    private static string NewFolder(string parent, Func<string> create)
    {
        // As for open: a network path would make Windows sign in to that host with the user's credentials.
        if (!Path.IsPathFullyQualified(parent) || !DacLocator.IsLocalPath(parent))
        {
            throw new JsonRpcParamsException($"{parent} is not a full path to a folder on this machine.");
        }

        try
        {
            return create();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new EngineException(Detail(ErrorCode.OutputNotWritable, $"Cannot create a folder in {parent}: {ex.Message}", "Choose another folder."));
        }
    }

    private static JsonElement WithoutHandle(JsonElement parameters)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (JsonProperty property in parameters.EnumerateObject())
            {
                if (!property.NameEquals("handle"))
                {
                    property.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        return JsonElement.Parse(buffer.WrittenSpan);
    }

    private static ErrorDetail Detail(ErrorCode code, string message, string? hint = null) => new() { Code = code, Message = message, Hint = hint };
}
