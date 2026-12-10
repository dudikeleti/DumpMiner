// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Channels;
using DumpMiner.Analysis;
using DumpMiner.Diff;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using DumpMiner.Modules;
using DumpMiner.Symbols;

namespace DumpMiner.Engine;

/// <summary>
/// The engine side of <see cref="EngineProtocol"/>: keeps one dump open and serves requests on it, one at a time and
/// in the order they arrive. A cancel notification is read while a request runs. When the input ends, the requests
/// already read are answered, then the engine stops.
/// </summary>
public sealed class EngineServer : IDisposable
{
    private const int ParseError = -32700;
    private const int InvalidRequest = -32600;
    private const int MethodNotFound = -32601;
    private const int InvalidParams = -32602;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Stream _output;
    private readonly TextWriter _log;
    private readonly Func<string, string?> _environment;
    private readonly AnalysisRunner _runner;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Lock _currentLock = new();
    private readonly CancellationTokenSource _sessionCancellation;
    private readonly HashSet<string> _queued = [];
    private readonly HashSet<string> _cancelledBeforeStart = [];
    private DumpSession? _session;
    private ThreadReport? _threads;
    private TypeCensus? _types;
    private ObjectList? _objects;
    private RootIndex? _roots;
    private RetainedReport? _retained;

    // The census, and whether owners were asked for when it was taken: they can be missing because they could not be measured.
    private (HeapCensus Census, bool Owners)? _census;
    private (JsonElement Id, CancellationTokenSource Cancellation)? _current;

    private EngineServer(Stream output, TextWriter log, Func<string, string?> environment, AnalysisRunner runner, CancellationToken cancellationToken)
    {
        _sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _output = output;
        _log = log;
        _environment = environment;
        _runner = runner;
    }

    /// <summary>
    /// Serves requests from <paramref name="input"/> until it ends or <paramref name="cancellationToken"/> is cancelled,
    /// then closes the dump.
    /// </summary>
    /// <param name="input">Requests and notifications, one JSON object per line.</param>
    /// <param name="output">Responses and notifications, one JSON object per line.</param>
    /// <param name="log">Diagnostics, such as the stack trace of a rule that failed.</param>
    /// <param name="environment">Reads environment variables; see <see cref="EngineProtocol.CrashOnVariable"/>.</param>
    /// <param name="runner">The rules to run; null for the built-in rules.</param>
    /// <param name="cancellationToken">Stops the engine.</param>
    public static async Task RunAsync(
        Stream input, Stream output, TextWriter log, Func<string, string?> environment, AnalysisRunner? runner = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(environment);
        using var server = new EngineServer(output, log, environment, runner ?? AnalysisRunner.CreateDefault(), cancellationToken);
        await server.ServeAsync(input, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _sessionCancellation.Cancel();
        _roots?.Dispose();
        _session?.Dispose();
        _sessionCancellation.Dispose();
        _writeLock.Dispose();
    }

    private async Task ServeAsync(Stream input, CancellationToken cancellationToken)
    {
        var requests = Channel.CreateUnbounded<JsonElement>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        Task worker = Task.Run(() => WorkAsync(requests.Reader), CancellationToken.None);
        using var reader = new StreamReader(input, Utf8);
        try
        {
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                if (line.Length > 0)
                {
                    await ReceiveAsync(line, requests.Writer).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stopping, as when the input ends.
        }
        finally
        {
            // Requests already read still get their answers; a host that wants them stopped cancels them or ends the process.
            requests.Writer.Complete();
        }

        await worker.ConfigureAwait(false);
    }

    private async Task ReceiveAsync(string line, ChannelWriter<JsonElement> requests)
    {
        JsonElement message;
        try
        {
            message = JsonElement.Parse(line);
        }
        catch (JsonException ex)
        {
            await WriteErrorAsync(null, ParseError, $"The line is not JSON: {ex.Message}", null).ConfigureAwait(false);
            return;
        }

        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("method", out JsonElement method) || method.ValueKind != JsonValueKind.String)
        {
            await WriteErrorAsync(IdOf(message), InvalidRequest, "A request needs a method.", null).ConfigureAwait(false);
            return;
        }

        if (method.ValueEquals(EngineProtocol.CancelRequest))
        {
            if (message.TryGetProperty("params", out JsonElement parameters) && parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("id", out JsonElement id))
            {
                Cancel(id);
            }

            return;
        }

        if (IdOf(message) is not { } requestId)
        {
            // An unknown notification: JSON-RPC says it gets no answer.
            return;
        }

        lock (_currentLock)
        {
            _queued.Add(requestId.GetRawText());
        }

        await requests.WriteAsync(message).ConfigureAwait(false);
    }

    // Cancels the request being served, or marks a queued one so that it is answered without being served.
    private void Cancel(JsonElement id)
    {
        lock (_currentLock)
        {
            if (_current is { } current && IdEquals(current.Id, id))
            {
                current.Cancellation.Cancel();
            }
            else if (_queued.Contains(id.GetRawText()))
            {
                _cancelledBeforeStart.Add(id.GetRawText());
            }
        }
    }

    private async Task WorkAsync(ChannelReader<JsonElement> requests)
    {
        await foreach (JsonElement request in requests.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
        {
            JsonElement id = IdOf(request)!.Value;
            string method = request.GetProperty("method").GetString()!;
            JsonElement parameters = request.TryGetProperty("params", out JsonElement p) ? p : default;

            // The dump's own cancellation serves opening, because the runtime reader keeps it for later downloads.
            using var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(_sessionCancellation.Token);
            bool opening = method == EngineProtocol.Open;
            bool cancelled;
            lock (_currentLock)
            {
                _queued.Remove(id.GetRawText());
                cancelled = _cancelledBeforeStart.Remove(id.GetRawText());
                _current = cancelled ? null : (id, opening ? _sessionCancellation : requestCancellation);
            }

            if (cancelled)
            {
                await Fail(id, ErrorCode.Cancelled, $"The {method} request was cancelled before it started.").ConfigureAwait(false);
                continue;
            }

            try
            {
                await DispatchAsync(id, method, parameters, opening ? _sessionCancellation.Token : requestCancellation.Token).ConfigureAwait(false);
            }
            finally
            {
                lock (_currentLock)
                {
                    _current = null;
                }
            }
        }
    }

    /// <summary>
    /// Crashes or hangs the engine when a test hook names <paramref name="point"/>: a method, when the engine starts to
    /// serve it, or a rule ID, right after the engine reports the rule's outcome.
    /// </summary>
    private void TestHook(string point)
    {
        if (_environment(EngineProtocol.CrashOnVariable) == point)
        {
            Environment.FailFast($"{EngineProtocol.CrashOnVariable} asked the engine to fail on {point}.");
        }

        if (_environment(EngineProtocol.HangOnVariable) == point)
        {
            // The line tells a test that the hang has started, so its cancel cannot arrive while the request is queued.
            _log.WriteLine($"{EngineProtocol.HangOnVariable} made the engine hang on {point}.");
            _log.Flush();
            Thread.Sleep(Timeout.Infinite);
        }
    }

    private async Task DispatchAsync(JsonElement id, string method, JsonElement parameters, CancellationToken cancellationToken)
    {
        TestHook(method);

        try
        {
            switch (method)
            {
                case EngineProtocol.Initialize:
                    await WriteResultAsync(id, EngineInfo.Current, EngineJsonContext.Default.EngineInfo).ConfigureAwait(false);
                    break;
                case EngineProtocol.Open:
                    await WriteResultAsync(id, Open(Read(parameters, EngineJsonContext.Default.OpenRequest), cancellationToken), AnalysisJsonContext.Default.DumpInfo).ConfigureAwait(false);
                    break;
                case EngineProtocol.Analyze:
                    await WriteResultAsync(id, await AnalyzeAsync(id, Read(parameters, EngineJsonContext.Default.AnalyzeRequest), cancellationToken).ConfigureAwait(false), AnalysisJsonContext.Default.AnalysisReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Modules:
                    await WriteResultAsync(id, ListModules(Read(parameters, EngineJsonContext.Default.ModulesRequest)), AnalysisJsonContext.Default.ModuleReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Threads:
                    await WriteResultAsync(id, ReadThreads(cancellationToken), AnalysisJsonContext.Default.ThreadReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Types:
                    await WriteResultAsync(id, CountTypes(Read(parameters, EngineJsonContext.Default.TypeOptions), cancellationToken), AnalysisJsonContext.Default.TypeReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Objects:
                    await WriteResultAsync(id, ListObjects(Read(parameters, EngineJsonContext.Default.ObjectListOptions), cancellationToken), AnalysisJsonContext.Default.ObjectListReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.ReadObject:
                    await WriteResultAsync(id, ReadObject(Read(parameters, EngineJsonContext.Default.ObjectRequest), cancellationToken), AnalysisJsonContext.Default.ObjectReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Roots:
                    await WriteResultAsync(id, FindRoots(Read(parameters, EngineJsonContext.Default.RootsRequest), cancellationToken), AnalysisJsonContext.Default.RootPathReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Retained:
                    await WriteResultAsync(id, MeasureRetained(Read(parameters, EngineJsonContext.Default.RetainedOptions), cancellationToken), AnalysisJsonContext.Default.RetainedReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.WhatIf:
                    await WriteResultAsync(id, MeasureWhatIf(Read(parameters, EngineJsonContext.Default.WhatIfRequest), cancellationToken), AnalysisJsonContext.Default.WhatIfReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Memory:
                    await WriteResultAsync(id, MeasureMemory(Read(parameters, EngineJsonContext.Default.MemoryOptions), cancellationToken), AnalysisJsonContext.Default.MemoryReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Census:
                    await WriteResultAsync(id, TakeCensus(Read(parameters, EngineJsonContext.Default.CensusRequest), cancellationToken), EngineJsonContext.Default.HeapCensus).ConfigureAwait(false);
                    break;
                case EngineProtocol.Close:
                    Close();
                    await WriteResultAsync(id, new Empty(), EngineJsonContext.Default.Empty).ConfigureAwait(false);
                    break;
                default:
                    await WriteErrorAsync(id, MethodNotFound, $"There is no method {method}.", null).ConfigureAwait(false);
                    break;
            }
        }
        catch (InvalidParamsException ex)
        {
            await WriteErrorAsync(id, InvalidParams, ex.Message, Detail(ErrorCode.InvalidArguments, ex.Message)).ConfigureAwait(false);
        }
        catch (RequestFailedException ex)
        {
            await WriteErrorAsync(id, EngineProtocol.RequestFailed, ex.Error.Message, ex.Error).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await Fail(id, ErrorCode.Cancelled, $"The {method} request was cancelled.").ConfigureAwait(false);
        }
        catch (FileNotFoundException ex) when (method == EngineProtocol.Open)
        {
            await Fail(id, ErrorCode.DumpNotFound, $"Dump not found: {ex.FileName ?? ex.Message}").ConfigureAwait(false);
        }
        catch (Exception ex) when (method == EngineProtocol.Open && DumpSession.IsUnreadable(ex))
        {
            await Fail(id, ErrorCode.DumpUnreadable, $"Cannot read the dump: {ex.Message}").ConfigureAwait(false);
        }
        catch (InvalidDataException ex)
        {
            // A damaged part of an open dump, found while it is read; before the next catch, to keep ClrMD's message.
            await Fail(id, ErrorCode.DumpUnreadable, $"Cannot read the dump: {ex.Message}").ConfigureAwait(false);
        }
        catch (Exception ex) when (DumpSession.ClrMDFailure(ex) is { } failure)
        {
            _log.WriteLine($"The {method} request failed in ClrMD: {ex}");
            await Fail(id, ErrorCode.DumpUnreadable, $"Cannot read the dump: {failure}.", DumpSession.ClrMDFailureHint).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.WriteLine($"The {method} request failed: {ex}");
            await Fail(id, ErrorCode.InternalError, $"DumpMiner failed unexpectedly: {ex.GetType().Name}: {ex.Message}", "Please report it at https://github.com/dudikeleti/DumpMiner/issues.").ConfigureAwait(false);
        }
    }

    private Task Fail(JsonElement id, ErrorCode code, string message, string? hint = null) =>
        WriteErrorAsync(id, EngineProtocol.RequestFailed, message, Detail(code, message, hint));

    private static ErrorDetail Detail(ErrorCode code, string message, string? hint = null) => new() { Code = code, Message = message, Hint = hint };

    private DumpInfo Open(OpenRequest request, CancellationToken cancellationToken)
    {
        if (_session is not null)
        {
            throw new RequestFailedException(Detail(ErrorCode.InvalidArguments, "This engine already has a dump open.", $"Send {EngineProtocol.Close} first, or start another engine for another dump."));
        }

        var symbols = new SymbolStoreOptions { CacheDirectory = request.SymbolCache, Offline = request.Offline };
        var options = new DumpOpenOptions
        {
            DacPath = request.DacPath,
            VerifyDacSignature = request.VerifyDacSignature,
            Symbols = request.SymbolServers is { Count: > 0 } servers ? symbols with { Servers = [.. servers] } : symbols,
        };
        DumpSession session;
        try
        {
            session = DumpSession.Open(request.Path, options, cancellationToken);
        }
        catch (ArgumentException ex) when (ex is not ArgumentNullException)
        {
            throw new InvalidParamsException(ex.Message);
        }

        // A cancel that arrives from here on is too late for this request, and would cancel the session it opened.
        lock (_currentLock)
        {
            _current = null;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            session.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
        }

        _session = session;
        return DumpInfo.Create(session.Summary);
    }

    private void Close()
    {
        _roots?.Dispose();
        _roots = null;
        _session?.Dispose();
        _session = null;
        _threads = null;
        _types = null;
        _objects = null;
        _retained = null;
        _census = null;
    }

    // A host pages through the groups with one request per page, so the stacks are read once per dump.
    private ThreadReport ReadThreads(CancellationToken cancellationToken) =>
        _threads ??= ThreadReport.Read(SessionOrFail(), cancellationToken);

    // As with the threads, one walk of the heap serves every page and filter.
    private TypeReport CountTypes(TypeOptions options, CancellationToken cancellationToken)
    {
        ThrowIfNegative(options.Top, options.MinBytes);

        DumpSession session = SessionOrFail();
        return (_types ??= TypeCensus.Take(session, cancellationToken)).Report(options);
    }

    // A host pages through one type's objects, so the last type's list serves every page; another type walks again.
    private ObjectListReport ListObjects(ObjectListOptions options, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(options.Type) || options.Skip < 0 || options.Top < 0)
        {
            throw new InvalidParamsException("type must name a type, and skip and top must be 0 or more.");
        }

        DumpSession session = SessionOrFail();
        if (_objects?.Type != options.Type)
        {
            // Let the last type's list go before the walk, which may take a while and allocate much; a cancelled walk
            // keeps none.
            _objects = null;
            _objects = ObjectList.Take(session, options.Type, cancellationToken);
        }

        return _objects.Report(options);
    }

    private ObjectReport ReadObject(ObjectRequest request, CancellationToken cancellationToken)
    {
        ulong address = AddressOf(request.Address);
        if (request.ElementOffset < 0 || request.MaxElements < 0 || request.MaxTextLength < 0)
        {
            throw new InvalidParamsException("elementOffset, maxElements and maxTextLength must be 0 or more.");
        }

        var options = new ObjectOptions { ElementOffset = request.ElementOffset, MaxElements = request.MaxElements, MaxTextLength = request.MaxTextLength };
        try
        {
            return ObjectReport.Read(SessionOrFail(), address, options, cancellationToken);
        }
        catch (UnknownObjectException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.UnknownObject, ex.Message));
        }
    }

    // The first request walks the heap and turns its references around; every later object reuses them.
    private RootPathReport FindRoots(RootsRequest request, CancellationToken cancellationToken)
    {
        ulong address = AddressOf(request.Address);
        if (request.MaxPaths < 0 || request.MaxSteps < 0)
        {
            throw new InvalidParamsException("maxPaths and maxSteps must be 0 or more.");
        }

        DumpSession session = SessionOrFail();
        try
        {
            return OrResourceLimit(() =>
            {
                if (_roots is null)
                {
                    RootIndex.ThrowIfNoObjectAt(session, address);
                    _roots = RootIndex.Build(session, cancellationToken);
                }

                return _roots.Find(address, new RootPathOptions { MaxPaths = request.MaxPaths, MaxSteps = request.MaxSteps }, cancellationToken);
            });
        }
        catch (UnknownObjectException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.UnknownObject, ex.Message));
        }
    }

    // A page with a larger minimum lists from the measurement of a smaller one, so paging measures the heap once. That
    // measurement keeps every owner of its minimum until the dump closes.
    private RetainedReport MeasureRetained(RetainedOptions options, CancellationToken cancellationToken)
    {
        ThrowIfNegative(options.Top, options.MinBytes);

        DumpSession session = SessionOrFail();
        if (_retained is not { } measured || measured.Thresholds.MinBytes > options.MinBytes)
        {
            _retained = measured = OrResourceLimit(() => RetainedAnalysis.Measure(session, new RetainedOptions { Top = 0, MinBytes = options.MinBytes }, cancellationToken));
        }

        return RetainedAnalysis.Narrow(measured, options);
    }

    // Each request measures the heap again: the graph depends on the cuts.
    private WhatIfReport MeasureWhatIf(WhatIfRequest request, CancellationToken cancellationToken)
    {
        ThrowIfNegative(request.Top, request.MinBytes);
        if (request.Cuts is not { Count: > 0 } texts || texts.Any(string.IsNullOrWhiteSpace))
        {
            throw new InvalidParamsException("cuts lists no cut or an empty one.");
        }

        List<HeapCut> cuts = [];
        foreach (string text in texts)
        {
            cuts.Add(HeapCut.TryParse(text, out HeapCut? cut, out string? error) ? cut : throw new InvalidParamsException(error));
        }

        DumpSession session = SessionOrFail();
        try
        {
            return OrResourceLimit(() => WhatIfAnalysis.Measure(session, cuts, new RetainedOptions { Top = request.Top, MinBytes = request.MinBytes }, cancellationToken));
        }
        catch (UnmatchedCutException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.InvalidArguments, ex.Message, WhatIfAnalysis.CutHint));
        }
    }

    private MemoryReport MeasureMemory(MemoryOptions options, CancellationToken cancellationToken) =>
        MemoryComposition.Measure(SessionOrFail(), options, cancellationToken);

    // Each diff that includes this dump compares the same census. One taken with owners serves a request without them,
    // which leaves them out so that the diff does not compare them.
    private HeapCensus TakeCensus(CensusRequest request, CancellationToken cancellationToken)
    {
        DumpSession session = SessionOrFail();
        if (_census is not { } taken || (request.Owners && !taken.Owners))
        {
            _census = taken = (HeapCensus.Take(session, request.Owners, cancellationToken), request.Owners);
        }

        return request.Owners || taken.Census.Heap is not { Owners: not null } heap
            ? taken.Census
            : taken.Census with { Heap = heap with { Owners = null } };
    }

    // A heap too large to index in memory, or a temporary folder too small for its graph. ClrMD failing on a damaged
    // dump can throw the same types: those go on to be reported as an unreadable dump.
    private static T OrResourceLimit<T>(Func<T> measure)
    {
        try
        {
            return measure();
        }
        catch (NotSupportedException ex) when (DumpSession.ClrMDFailure(ex) is null)
        {
            throw new RequestFailedException(Detail(ErrorCode.ResourceLimit, ex.Message));
        }
        catch (IOException ex) when (DumpSession.ClrMDFailure(ex) is null)
        {
            throw new RequestFailedException(Detail(ErrorCode.ResourceLimit, ex.Message, RetainedAnalysis.TemporarySpaceHint));
        }
    }

    private static void ThrowIfNegative(int top, long minBytes)
    {
        if (top < 0 || minBytes < 0)
        {
            throw new InvalidParamsException("top and minBytes must be 0 or more.");
        }
    }

    private static ulong AddressOf(string text) =>
        ObjectReport.TryParseAddress(text, out ulong address) ? address : throw new InvalidParamsException($"address must be {ObjectReport.AddressFormat}.");

    private async Task<AnalysisReport> AnalyzeAsync(JsonElement id, AnalyzeRequest request, CancellationToken cancellationToken)
    {
        if (request.Rules is { } ids && (ids.Count == 0 || ids.Any(string.IsNullOrWhiteSpace)))
        {
            throw new InvalidParamsException("rules lists no rule or an empty one; leave it out to run every rule.");
        }

        DumpSession session = SessionOrFail();

        if (request.TimeLimitSeconds is { } seconds && !(seconds > 0 && seconds <= AnalysisOptions.MaxTimeLimit.TotalSeconds))
        {
            throw new InvalidParamsException(string.Create(CultureInfo.InvariantCulture, $"timeLimitSeconds must be more than 0 and at most {AnalysisOptions.MaxTimeLimit.TotalSeconds}."));
        }

        var options = new AnalysisOptions
        {
            RuleIds = request.Rules is { } rules ? rules.Select(r => r.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal) : null,
            MaxCost = request.MaxCost,
            TimeLimit = request.TimeLimitSeconds is { } limit ? TimeSpan.FromSeconds(limit) : null,
        };

        IEnumerable<AnalysisUpdate> updates;
        try
        {
            updates = _runner.Run(session, options, cancellationToken);
        }
        catch (ArgumentException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.UnknownRule, ex.Message, "The rule catalog lists the rules of this version."));
        }

        long requestId = id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out long number) ? number : 0;
        AnalysisReport? report = null;
        string? afterRule = null;
        foreach (AnalysisUpdate update in updates)
        {
            AnalyzeProgress? progress = null;
            switch (update.Value)
            {
                case RuleCompleted completed:
                    if (completed.Error is { } error)
                    {
                        _log.WriteLine($"Rule {completed.Run.RuleId} failed: {error}");
                    }

                    afterRule = completed.Run.RuleId;

                    progress = new AnalyzeProgress
                    {
                        RequestId = requestId,
                        Run = completed.Run,
                        Findings = completed.Findings,
                        Evidence = completed.Evidence,
                        Links = completed.Links,
                        Ms = completed.Ms,
                    };
                    break;
                case StageCompleted stage:
                    progress = new AnalyzeProgress { RequestId = requestId, StageCost = stage.Cost, Verdict = stage.Verdict };
                    break;
                case AnalysisCompleted completed:
                    report = completed.Report;
                    break;
            }

            if (progress is not null)
            {
                await WriteNotificationAsync(EngineProtocol.AnalyzeProgressNotification, progress, EngineJsonContext.Default.AnalyzeProgress).ConfigureAwait(false);
            }

            if (afterRule is not null)
            {
                TestHook(afterRule);
                afterRule = null;
            }
        }

        return report ?? throw new InvalidOperationException("The analysis ended without a report.");
    }

    private ModuleReport ListModules(ModulesRequest request)
    {
        DumpSession session = SessionOrFail();
        var extractor = new ModuleExtractor(session);
        return ModuleReport.Create(session.Summary with { SymbolNotes = session.SymbolNotes }, extractor.Select(request.Names), extractor.ModulesWithoutImage, []);
    }

    private DumpSession SessionOrFail() =>
        _session ?? throw new RequestFailedException(Detail(ErrorCode.InvalidArguments, "No dump is open.", $"Send {EngineProtocol.Open} first."));

    private static T Read<T>(JsonElement parameters, JsonTypeInfo<T> type)
    {
        if (parameters.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            parameters = JsonElement.Parse("{}");
        }

        try
        {
            return parameters.Deserialize(type) ?? throw new InvalidParamsException("The parameters are null.");
        }
        catch (JsonException ex)
        {
            throw new InvalidParamsException($"The parameters are not valid: {ex.Message}");
        }
    }

    private static JsonElement? IdOf(JsonElement message) =>
        message.ValueKind == JsonValueKind.Object && message.TryGetProperty("id", out JsonElement id) && id.ValueKind is JsonValueKind.Number or JsonValueKind.String ? id : null;

    private static bool IdEquals(JsonElement a, JsonElement b) => a.ValueKind == b.ValueKind && a.GetRawText() == b.GetRawText();

    private Task WriteResultAsync<T>(JsonElement id, T result, JsonTypeInfo<T> type) =>
        WriteAsync(writer =>
        {
            writer.WritePropertyName("id");
            id.WriteTo(writer);
            writer.WritePropertyName("result");
            JsonSerializer.Serialize(writer, result, type);
        });

    private Task WriteNotificationAsync<T>(string method, T parameters, JsonTypeInfo<T> type) =>
        WriteAsync(writer =>
        {
            writer.WriteString("method", method);
            writer.WritePropertyName("params");
            JsonSerializer.Serialize(writer, parameters, type);
        });

    private Task WriteErrorAsync(JsonElement? id, int code, string message, ErrorDetail? data) =>
        WriteAsync(
            writer =>
            {
                writer.WritePropertyName("id");
                if (id is { } value)
                {
                    value.WriteTo(writer);
                }
                else
                {
                    writer.WriteNullValue();
                }

                writer.WriteStartObject("error");
                writer.WriteNumber("code", code);
                writer.WriteString("message", message);
                if (data is not null)
                {
                    writer.WritePropertyName("data");
                    JsonSerializer.Serialize(writer, data, EngineJsonContext.Default.ErrorDetail);
                }

                writer.WriteEndObject();
            });

    private async Task WriteAsync(Action<Utf8JsonWriter> body)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            body(writer);
            writer.WriteEndObject();
        }

        buffer.WriteByte((byte)'\n');
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await _output.WriteAsync(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), CancellationToken.None).ConfigureAwait(false);
            await _output.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private sealed class InvalidParamsException(string message) : Exception(message);

    private sealed class RequestFailedException(ErrorDetail error) : Exception(error.Message)
    {
        public ErrorDetail Error { get; } = error;
    }
}
