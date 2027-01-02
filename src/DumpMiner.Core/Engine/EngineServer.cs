// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using DumpMiner.Analysis;
using DumpMiner.Code;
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
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly TextWriter _log;
    private readonly Func<string, string?> _environment;
    private readonly AnalysisRunner _runner;
    private readonly JsonRpcWriter _rpc;
    private readonly Lock _currentLock = new();
    private readonly CancellationTokenSource _sessionCancellation;
    private readonly HashSet<string> _queued = [];
    private readonly HashSet<string> _cancelledBeforeStart = [];
    private readonly IdleCollector _idle = new();
    private DumpSession? _session;
    private ThreadReport? _threads;
    private LockReport? _locks;
    private HeapMeasurements? _heap;
    private HandleTable? _handles;
    private FinalizationQueues? _finalizer;
    private SegmentReport? _segments;
    private SyncBlockTable? _syncBlocks;
    private MemberSearch? _members;
    private HeapVerification? _verification;
    private OutOfMemoryReport? _outOfMemory;
    private HeapExceptions? _exceptions;
    private ThreadPoolSnapshot? _threadPool;
    private TimerSnapshot? _timers;
    private AsyncSnapshot? _async;
    private RootIndex? _roots;
    private (JsonElement Id, CancellationTokenSource Cancellation)? _current;

    private EngineServer(Stream output, TextWriter log, Func<string, string?> environment, AnalysisRunner runner, CancellationToken cancellationToken)
    {
        _sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _rpc = new JsonRpcWriter(output);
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
        _idle.Dispose();
        _roots?.Dispose();
        _heap?.Dispose();
        _members?.Dispose();
        _session?.Dispose();
        _sessionCancellation.Dispose();
        _rpc.Dispose();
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
            await _rpc.WriteErrorAsync(null, JsonRpc.ParseError, $"The line is not JSON: {ex.Message}", null).ConfigureAwait(false);
            return;
        }

        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("method", out JsonElement method) || method.ValueKind != JsonValueKind.String)
        {
            await _rpc.WriteErrorAsync(JsonRpc.IdOf(message), JsonRpc.InvalidRequest, "A request needs a method.", null).ConfigureAwait(false);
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

        if (JsonRpc.IdOf(message) is not { } requestId)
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
            if (_current is { } current && JsonRpc.IdEquals(current.Id, id))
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
            JsonElement id = JsonRpc.IdOf(request)!.Value;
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

            _idle.Enter();
            try
            {
                await DispatchAsync(id, method, parameters, opening ? _sessionCancellation.Token : requestCancellation.Token).ConfigureAwait(false);
            }
            finally
            {
                _idle.Exit();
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
            _log.WriteLine($"{EngineProtocol.HangOnVariable} made the engine hang on {point} (process {Environment.ProcessId}).");
            _log.Flush();
            Thread.Sleep(Timeout.Infinite);
        }
    }

    private async Task DispatchAsync(JsonElement id, string method, JsonElement parameters, CancellationToken cancellationToken)
    {
        TestHook(method);

        try
        {
            if (_environment(EngineProtocol.OutOfMemoryOnVariable) == method)
            {
                throw new InsufficientMemoryException($"{EngineProtocol.OutOfMemoryOnVariable} asked the engine to run out of memory on {method}.");
            }

            switch (method)
            {
                case EngineProtocol.Initialize:
                    await _rpc.WriteResultAsync(id, EngineInfo.Current, EngineJsonContext.Default.EngineInfo).ConfigureAwait(false);
                    break;
                case EngineProtocol.Open:
                    await _rpc.WriteResultAsync(id, Open(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.OpenRequest), cancellationToken), AnalysisJsonContext.Default.DumpInfo).ConfigureAwait(false);
                    break;
                case EngineProtocol.Analyze:
                    await _rpc.WriteResultAsync(id, await AnalyzeAsync(id, JsonRpc.ReadParams(parameters, EngineJsonContext.Default.AnalyzeRequest), cancellationToken).ConfigureAwait(false), AnalysisJsonContext.Default.AnalysisReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Modules:
                    await _rpc.WriteResultAsync(id, ListModules(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.ModulesRequest), cancellationToken), AnalysisJsonContext.Default.ModuleReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Extract:
                    await _rpc.WriteResultAsync(id, ExtractModules(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.ExtractRequest), cancellationToken), AnalysisJsonContext.Default.ModuleReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Threads:
                    await _rpc.WriteResultAsync(id, ReadThreads(cancellationToken), AnalysisJsonContext.Default.ThreadReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Locks:
                    await _rpc.WriteResultAsync(id, ReadLocks(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.LockOptions), cancellationToken), AnalysisJsonContext.Default.LockReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Types:
                    await _rpc.WriteResultAsync(id, CountTypes(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.TypeOptions), cancellationToken), AnalysisJsonContext.Default.TypeReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Objects:
                    await _rpc.WriteResultAsync(id, ListObjects(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.ObjectListOptions), cancellationToken), AnalysisJsonContext.Default.ObjectListReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Strings:
                    await _rpc.WriteResultAsync(id, CountStrings(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.StringOptions), cancellationToken), AnalysisJsonContext.Default.StringReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Query:
                    await _rpc.WriteResultAsync(id, Query(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.QueryRequest), cancellationToken), AnalysisJsonContext.Default.HeapQueryReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Fields:
                    await _rpc.WriteResultAsync(id, ListFields(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.FieldListOptions), cancellationToken), AnalysisJsonContext.Default.FieldListReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.SyncBlocks:
                    await _rpc.WriteResultAsync(id, ListSyncBlocks(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.SyncBlockOptions)), AnalysisJsonContext.Default.SyncBlockReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.VerifyHeap:
                    await _rpc.WriteResultAsync(id, VerifyHeap(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.HeapVerificationOptions), cancellationToken), AnalysisJsonContext.Default.HeapVerificationReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.OutOfMemory:
                    await _rpc.WriteResultAsync(id, _outOfMemory ??= OutOfMemoryReport.Read(SessionOrFail()), AnalysisJsonContext.Default.OutOfMemoryReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Handles:
                    await _rpc.WriteResultAsync(id, ListHandles(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.HandleOptions), cancellationToken), AnalysisJsonContext.Default.HandleReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Finalizer:
                    await _rpc.WriteResultAsync(id, ListFinalizable(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.FinalizerQueueOptions), cancellationToken), AnalysisJsonContext.Default.FinalizerQueueReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Segments:
                    await _rpc.WriteResultAsync(id, ReadSegments(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.SegmentOptions)), AnalysisJsonContext.Default.SegmentReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Exceptions:
                    await _rpc.WriteResultAsync(id, ListExceptions(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.ExceptionListOptions), cancellationToken), AnalysisJsonContext.Default.ExceptionListReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.ThreadPool:
                    await _rpc.WriteResultAsync(id, ReadThreadPool(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.ThreadPoolOptions), cancellationToken), AnalysisJsonContext.Default.ThreadPoolReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Timers:
                    await _rpc.WriteResultAsync(id, ListTimers(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.TimerOptions), cancellationToken), AnalysisJsonContext.Default.TimerReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Async:
                    await _rpc.WriteResultAsync(id, ListAsync(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.AsyncOptions), cancellationToken), AnalysisJsonContext.Default.AsyncReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.ReadObject:
                    await _rpc.WriteResultAsync(id, ReadObject(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.ObjectRequest), cancellationToken), AnalysisJsonContext.Default.ObjectReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.CompareObjects:
                    await _rpc.WriteResultAsync(id, CompareObjects(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.CompareObjectsRequest), cancellationToken), AnalysisJsonContext.Default.ObjectComparison).ConfigureAwait(false);
                    break;
                case EngineProtocol.Stack:
                    await _rpc.WriteResultAsync(id, ReadStack(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.StackRequest), cancellationToken), AnalysisJsonContext.Default.StackReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.ReadMethod:
                    await _rpc.WriteResultAsync(id, ReadMethod(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.MethodRequest)), AnalysisJsonContext.Default.MethodReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Decompile:
                    await _rpc.WriteResultAsync(id, Decompile(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.DecompileRequest), cancellationToken), AnalysisJsonContext.Default.DecompileReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Metadata:
                    await _rpc.WriteResultAsync(id, ReadMetadata(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.MetadataRequest), cancellationToken), AnalysisJsonContext.Default.MetadataReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Usages:
                    await _rpc.WriteResultAsync(id, FindUsages(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.UsagesRequest), cancellationToken), AnalysisJsonContext.Default.MemberUsageReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Runtime:
                    await _rpc.WriteResultAsync(id, ReadRuntime(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.RuntimeRequest), cancellationToken), AnalysisJsonContext.Default.RuntimeReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.WhatIs:
                    await _rpc.WriteResultAsync(id, WhatIs(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.WhatIsRequest), cancellationToken), AnalysisJsonContext.Default.WhatIsReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.ReadMemory:
                    await _rpc.WriteResultAsync(id, ReadMemory(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.MemoryReadRequest), cancellationToken), AnalysisJsonContext.Default.MemoryReadReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Roots:
                    await _rpc.WriteResultAsync(id, FindRoots(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.RootsRequest), cancellationToken), AnalysisJsonContext.Default.RootPathReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Referrers:
                    await _rpc.WriteResultAsync(id, FindReferrers(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.ReferrersRequest), cancellationToken), AnalysisJsonContext.Default.ReferrerReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Retained:
                    await _rpc.WriteResultAsync(id, MeasureRetained(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.RetainedOptions), cancellationToken), AnalysisJsonContext.Default.RetainedReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.WhatIf:
                    await _rpc.WriteResultAsync(id, MeasureWhatIf(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.WhatIfRequest), cancellationToken), AnalysisJsonContext.Default.WhatIfReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Memory:
                    await _rpc.WriteResultAsync(id, MeasureMemory(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.MemoryOptions), cancellationToken), AnalysisJsonContext.Default.MemoryReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Reproduce:
                    await _rpc.WriteResultAsync(id, Reproduce(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.ReproduceRequest), cancellationToken), AnalysisJsonContext.Default.ReproduceReport).ConfigureAwait(false);
                    break;
                case EngineProtocol.Census:
                    await _rpc.WriteResultAsync(id, TakeCensus(JsonRpc.ReadParams(parameters, EngineJsonContext.Default.CensusRequest), cancellationToken), EngineJsonContext.Default.HeapCensus).ConfigureAwait(false);
                    break;
                case EngineProtocol.Close:
                    Close();
                    await _rpc.WriteResultAsync(id, new Empty(), EngineJsonContext.Default.Empty).ConfigureAwait(false);
                    break;
                default:
                    await _rpc.WriteErrorAsync(id, JsonRpc.MethodNotFound, $"There is no method {method}.", null).ConfigureAwait(false);
                    break;
            }
        }
        catch (JsonRpcParamsException ex)
        {
            await _rpc.WriteErrorAsync(id, JsonRpc.InvalidParams, ex.Message, Detail(ErrorCode.InvalidArguments, ex.Message)).ConfigureAwait(false);
        }
        catch (RequestFailedException ex)
        {
            await _rpc.WriteErrorAsync(id, EngineProtocol.RequestFailed, ex.Error.Message, ex.Error).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await Fail(id, ErrorCode.Cancelled, $"The {method} request was cancelled.").ConfigureAwait(false);
        }
        catch (FileNotFoundException ex) when (method == EngineProtocol.Open)
        {
            await Fail(id, ErrorCode.DumpNotFound, $"Dump not found: {ex.FileName ?? ex.Message}").ConfigureAwait(false);
        }
        catch (DumpFileException ex) when (method == EngineProtocol.Open)
        {
            await Fail(id, ex.Code, ex.Message, ex.Hint).ConfigureAwait(false);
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
        catch (Exception ex) when (OutOfResources.Error(ex, $"it worked on the {method} request") is { } limit)
        {
            _log.WriteLine($"The {method} request ran out of resources: {ex}");
            await Fail(id, limit.Code, limit.Message, limit.Hint).ConfigureAwait(false);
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
        _rpc.WriteErrorAsync(id, EngineProtocol.RequestFailed, message, Detail(code, message, hint));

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
            ProgramFolder = request.ProgramFolder,
        };
        DumpSession session;
        try
        {
            session = DumpSession.Open(request.Path, options, cancellationToken);
        }
        catch (ArgumentException ex) when (ex is not ArgumentNullException && DumpSession.ClrMDFailure(ex) is null)
        {
            // A bad path; the same exception from ClrMD, such as for two entries of a damaged core's auxiliary vector
            // with one type, is a dump that cannot be read.
            throw new JsonRpcParamsException(ex.Message);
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
        _members?.Dispose();
        _members = null;
        _session?.Dispose();
        _session = null;
        _threads = null;
        _locks = null;
        _heap?.Dispose();
        _heap = null;
        _handles = null;
        _finalizer = null;
        _segments = null;
        _syncBlocks = null;
        _verification = null;
        _outOfMemory = null;
        _exceptions = null;
        _threadPool = null;
        _timers = null;
        _async = null;
    }

    // A host pages through the groups with one request per page, so the stacks are read once per dump.
    private ThreadReport ReadThreads(CancellationToken cancellationToken) =>
        _threads ??= ThreadReport.Read(SessionOrFail(), cancellationToken);

    private LockReport ReadLocks(LockOptions options, CancellationToken cancellationToken)
    {
        ThrowIfNegativePage(options.Skip, options.Top);
        return (_locks ??= LockReport.ReadAll(SessionOrFail(), cancellationToken)).PageOf(options);
    }

    private SegmentReport ReadSegments(SegmentOptions options)
    {
        ThrowIfNegativePage(options.Skip, options.Top);
        return (_segments ??= SegmentReport.ReadAll(SessionOrFail())).PageOf(options);
    }

    // As with the threads, one walk of the heap serves every page and filter.
    private TypeReport CountTypes(TypeOptions options, CancellationToken cancellationToken)
    {
        if (options.Skip < 0 || options.Top < 0 || options.MinBytes < 0)
        {
            throw new JsonRpcParamsException("skip, top and minBytes must be 0 or more.");
        }

        if (options.Generation is ObjectGeneration.Unknown)
        {
            throw new JsonRpcParamsException("generation must be gen0, gen1, gen2, large, pinned or frozen.");
        }

        return Heap().Types(options, cancellationToken);
    }

    private ObjectListReport ListObjects(ObjectListOptions options, CancellationToken cancellationToken)
    {
        try
        {
            ObjectListOptions.Validate(options);
        }
        catch (ArgumentException e)
        {
            throw new JsonRpcParamsException(
                $"Name a type, or a method table as {ObjectReport.AddressFormat}, or a minBytes above 0; not a type and a method table; maxBytes at least minBytes; minBytes, skip and top 0 or more; a generation of gen0, gen1, gen2, large, pinned or frozen. {e.Message}");
        }

        return Heap().Objects(options, cancellationToken);
    }

    // The strings are counted once per liveness, the sync block table read and the heap checked once per dump; every
    // request pages through them with its own options.
    private StringReport CountStrings(StringOptions options, CancellationToken cancellationToken)
    {
        ThrowIfNegativePage(options.Skip, options.Top);
        if (options.MinCount < 1 || options.MaxLength is < 0 or > StringOptions.MaxMaxLength)
        {
            throw new JsonRpcParamsException(string.Create(CultureInfo.InvariantCulture, $"minCount must be 1 or more, and maxLength from 0 to {StringOptions.MaxMaxLength}."));
        }

        return Heap().Strings(options, cancellationToken);
    }

    // The answer to the last query is kept, so a host pages through it, or asks for more of its texts, without another walk.
    private HeapQueryReport Query(QueryRequest request, CancellationToken cancellationToken)
    {
        ThrowIfNegativePage(request.Skip, request.Top);
        if (request.MaxTextLength < 0)
        {
            throw new JsonRpcParamsException("maxTextLength must be 0 or more.");
        }

        var options = new HeapQueryOptions { Skip = request.Skip, Top = request.Top, MaxTextLength = request.MaxTextLength, WithholdText = request.WithholdText };
        HeapMeasurements heap = Heap();
        return OrInvalidQuery(() => OrResourceLimit(() => heap.Query(request.Query, options, onePage: false, cancellationToken)));
    }

    private FieldListReport ListFields(FieldListOptions options, CancellationToken cancellationToken)
    {
        HeapMeasurements heap = Heap();
        return OrInvalidQuery(() => OrResourceLimit(() => heap.Fields(options, cancellationToken)));
    }

    // A query says what is wrong with it, for this dump or for any, by an exception of exactly this type; those that
    // derive from it are bugs, and those from ClrMD a damaged dump.
    private static T OrInvalidQuery<T>(Func<T> answer)
    {
        try
        {
            return answer();
        }
        catch (WithheldTextException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.InvalidArguments, ex.Message, HeapQueryOptions.WithheldHint));
        }
        catch (ArgumentException ex) when (ex.GetType() == typeof(ArgumentException) && DumpSession.ClrMDFailure(ex) is null)
        {
            throw new RequestFailedException(Detail(ErrorCode.InvalidArguments, ex.Message));
        }
    }

    private SyncBlockReport ListSyncBlocks(SyncBlockOptions options)
    {
        ThrowIfNegativePage(options.Skip, options.Top);
        return SyncBlockTable().Report(options);
    }

    private HeapVerificationReport VerifyHeap(HeapVerificationOptions options, CancellationToken cancellationToken)
    {
        ThrowIfNegativePage(options.Skip, options.Top);
        return (_verification ??= HeapVerification.Take(SessionOrFail(), SyncBlockTable(), cancellationToken)).Report(options);
    }

    private SyncBlockTable SyncBlockTable() => _syncBlocks ??= Analysis.SyncBlockTable.Read(SessionOrFail());

    // The handle table, the finalization queues and the exceptions are each read once per dump, and every request pages
    // through them with its own filters.
    private HandleReport ListHandles(HandleOptions options, CancellationToken cancellationToken)
    {
        ThrowIfNegativePage(options.Skip, options.Top);
        if (options.Kinds.Contains(GCHandleKind.Unknown))
        {
            throw new JsonRpcParamsException("kinds must name kinds of handles.");
        }

        return (_handles ??= HandleTable.Take(SessionOrFail(), cancellationToken)).Report(options);
    }

    private FinalizerQueueReport ListFinalizable(FinalizerQueueOptions options, CancellationToken cancellationToken)
    {
        ThrowIfNegativePage(options.Skip, options.Top);
        return (_finalizer ??= FinalizationQueues.Take(SessionOrFail(), cancellationToken)).Report(options);
    }

    private ExceptionListReport ListExceptions(ExceptionListOptions options, CancellationToken cancellationToken)
    {
        ThrowIfNegativePage(options.Skip, options.Top);
        DumpSession session = SessionOrFail();
        return (_exceptions ??= OrResourceLimit(() => HeapExceptions.Take(session, cancellationToken))).Report(options);
    }

    // The thread pool, the timers and the async chains are each read once per dump, and every request pages through them.
    private ThreadPoolReport ReadThreadPool(ThreadPoolOptions options, CancellationToken cancellationToken)
    {
        ThrowIfNegativePage(options.Skip, options.Top);
        if (options.Queue == WorkQueueKind.Unknown)
        {
            throw new JsonRpcParamsException("queue must name a queue of the thread pool.");
        }

        return (_threadPool ??= ThreadPoolSnapshot.Take(SessionOrFail(), cancellationToken)).Report(options);
    }

    private TimerReport ListTimers(TimerOptions options, CancellationToken cancellationToken)
    {
        ThrowIfNegativePage(options.Skip, options.Top);
        if (options.Kind == TimerKind.Unknown)
        {
            throw new JsonRpcParamsException("kind must name a kind of timer.");
        }

        return (_timers ??= TimerSnapshot.Take(SessionOrFail(), cancellationToken)).Report(options);
    }

    private AsyncReport ListAsync(AsyncOptions options, CancellationToken cancellationToken)
    {
        ThrowIfNegativePage(options.Skip, options.Top);
        if (options.MaxFrames < 0)
        {
            throw new JsonRpcParamsException("maxFrames must be 0 or more.");
        }

        if (options.Address is { } address && !ObjectReport.TryParseAddress(address, out _))
        {
            throw new JsonRpcParamsException($"address must be {ObjectReport.AddressFormat}.");
        }

        DumpSession session = SessionOrFail();
        return (_async ??= OrResourceLimit(() => AsyncSnapshot.Take(session, cancellationToken))).Report(options);
    }

    private static void ThrowIfNegativePage(int skip, int top)
    {
        if (skip < 0 || top < 0)
        {
            throw new JsonRpcParamsException("skip and top must be 0 or more.");
        }
    }

    private ObjectReport ReadObject(ObjectRequest request, CancellationToken cancellationToken)
    {
        ulong address = AddressOf(request.Address);
        if (request.ElementOffset < 0 || request.MaxElements < 0 || request.MaxTextLength < 0)
        {
            throw new JsonRpcParamsException("elementOffset, maxElements and maxTextLength must be 0 or more.");
        }

        if (request.Save is { } save && !Path.IsPathFullyQualified(save.Path))
        {
            throw new JsonRpcParamsException("save.path must be a full path: the engine's working folder is not the host's.");
        }

        var options = new ObjectOptions { ElementOffset = request.ElementOffset, MaxElements = request.MaxElements, MaxTextLength = request.MaxTextLength, Retained = request.Retained, Save = request.Save };
        try
        {
            // The dominator tree is kept for the next object, so a host that walks from object to object measures once.
            return ObjectReport.Read(SessionOrFail(), address, options, () => OrResourceLimit(() => Heap().Dominators(cancellationToken)), cancellationToken);
        }
        catch (UnknownObjectException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.UnknownObject, ex.Message, ObjectReport.AddressHint));
        }
        catch (ObjectSaveException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.OutputNotWritable, ex.Message));
        }
    }

    private ObjectComparison CompareObjects(CompareObjectsRequest request, CancellationToken cancellationToken)
    {
        ulong left = AddressOf(request.Left, "left");
        ulong right = AddressOf(request.Right, "right");
        if (request.ElementOffset < 0 || request.MaxElements < 0)
        {
            throw new JsonRpcParamsException("elementOffset and maxElements must be 0 or more.");
        }

        try
        {
            return ObjectComparison.Compare(SessionOrFail(), left, right, new ComparisonOptions { ElementOffset = request.ElementOffset, MaxElements = request.MaxElements }, cancellationToken);
        }
        catch (UnknownObjectException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.UnknownObject, ex.Message));
        }
    }

    private StackReport ReadStack(StackRequest request, CancellationToken cancellationToken)
    {
        if (request.Skip < 0 || request.Top < 0)
        {
            throw new JsonRpcParamsException("skip and top must be 0 or more.");
        }

        if ((request.Thread is null) == (request.OSThread is null))
        {
            throw new JsonRpcParamsException("Give either thread or osThread.");
        }

        try
        {
            var options = new StackOptions { Skip = request.Skip, Top = request.Top };
            return request.Thread is { } managed
                ? StackReport.Read(SessionOrFail(), managed, options, cancellationToken)
                : StackReport.ReadOSThread(SessionOrFail(), request.OSThread!.Value, options, cancellationToken);
        }
        catch (UnknownThreadException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.UnknownThread, ex.Message));
        }
    }

    private MethodReport ReadMethod(MethodRequest request)
    {
        ulong address = AddressOf(request.Address);
        try
        {
            return MethodReport.Read(SessionOrFail(), address);
        }
        catch (UnknownMethodException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.UnknownMethod, ex.Message));
        }
    }

    private DecompileReport Decompile(DecompileRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Target))
        {
            throw new JsonRpcParamsException("target is empty.");
        }

        if (DecompileReport.IsModuleTarget(request.Target.Trim()))
        {
            throw new JsonRpcParamsException($"{request.Target} is a module: a module decompiles into a project of files, which the engine does not write.");
        }

        var options = new DecompileOptions { WithholdStrings = request.WithholdStrings };
        try
        {
            return DecompileReport.Read(SessionOrFail(), request.Target, options, cancellationToken);
        }
        catch (UnknownMethodException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.UnknownMethod, ex.Message, ex.InDynamicMethod ? null : MethodReport.AddressHint));
        }
        catch (UnknownTypeException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.UnknownType, ex.Message, DecompileReport.TargetHint));
        }
        catch (ArgumentException ex) when (ex.GetType() == typeof(ArgumentException) && DumpSession.ClrMDFailure(ex) is null)
        {
            throw new JsonRpcParamsException(ex.Message);
        }
    }

    private MetadataReport ReadMetadata(MetadataRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Target) || request.Skip < 0 || request.Top < 0 || request.MemberSkip < 0 || request.MemberTop < 0)
        {
            throw new JsonRpcParamsException("target must not be empty, and skip, top, memberSkip and memberTop must be 0 or more.");
        }

        var options = new MetadataOptions
        {
            Name = request.Name,
            Skip = request.Skip,
            Top = request.Top,
            MemberSkip = request.MemberSkip,
            MemberTop = request.MemberTop,
            WithholdStrings = request.WithholdStrings,
        };
        try
        {
            return MetadataReport.Read(SessionOrFail(), request.Target, options, cancellationToken);
        }
        catch (UnknownMethodException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.UnknownMethod, ex.Message, ex.InDynamicMethod ? null : MethodReport.AddressHint));
        }
        catch (UnknownTypeException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.UnknownType, ex.Message, DecompileReport.TargetHint));
        }
        catch (ArgumentException ex) when (ex.GetType() == typeof(ArgumentException) && DumpSession.ClrMDFailure(ex) is null)
        {
            throw new JsonRpcParamsException(ex.Message);
        }
    }

    private MemberUsageReport FindUsages(UsagesRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Target))
        {
            throw new JsonRpcParamsException("target is empty.");
        }

        ThrowIfNegativePage(request.Skip, request.Top);
        try
        {
            return OrInvalidQuery(() => (_members ??= new MemberSearch(SessionOrFail())).Report(request.Target, new MemberUsageOptions { Skip = request.Skip, Top = request.Top }, cancellationToken));
        }
        catch (UnknownMethodException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.UnknownMethod, ex.Message, ex.InDynamicMethod ? null : MethodReport.AddressHint));
        }
        catch (UnknownTypeException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.UnknownType, ex.Message, ex.Hint ?? MemberUsageReport.TargetHint));
        }
    }

    private RuntimeReport ReadRuntime(RuntimeRequest request, CancellationToken cancellationToken)
    {
        if (request.Type is not { } type)
        {
            return RuntimeReport.ReadDomains(SessionOrFail(), cancellationToken);
        }

        try
        {
            return RuntimeReport.ReadType(SessionOrFail(), type, cancellationToken);
        }
        catch (UnknownTypeException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.UnknownType, ex.Message, ex.Hint ?? RuntimeReport.TypeHint));
        }
        catch (ArgumentException ex) when (ex.GetType() == typeof(ArgumentException) && DumpSession.ClrMDFailure(ex) is null)
        {
            throw new JsonRpcParamsException(ex.Message);
        }
    }

    private WhatIsReport WhatIs(WhatIsRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return WhatIsReport.Read(SessionOrFail(), request.Value, cancellationToken);
        }
        catch (ArgumentException ex) when (ex.GetType() == typeof(ArgumentException) && DumpSession.ClrMDFailure(ex) is null)
        {
            throw new JsonRpcParamsException(ex.Message);
        }
    }

    private MemoryReadReport ReadMemory(MemoryReadRequest request, CancellationToken cancellationToken)
    {
        ulong address = AddressOf(request.Address);
        if (request.Save is { } save && !Path.IsPathFullyQualified(save.Path))
        {
            throw new JsonRpcParamsException("save.path must be a full path: the engine's working folder is not the host's.");
        }

        try
        {
            return MemoryReadReport.Read(SessionOrFail(), address, new MemoryReadOptions { Length = request.Length, Unit = request.Unit, Save = request.Save }, cancellationToken);
        }
        catch (UnreadableMemoryException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.InvalidArguments, ex.Message, "Set fillUnreadable to write zeros for the bytes the dump does not hold, or save a range it holds."));
        }
        catch (ObjectSaveException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.OutputNotWritable, ex.Message));
        }
        catch (ArgumentException ex) when (ex.GetType() == typeof(ArgumentException))
        {
            throw new JsonRpcParamsException(ex.Message);
        }
    }

    // The first request walks the heap and turns its references around; every later object reuses them.
    private RootPathReport FindRoots(RootsRequest request, CancellationToken cancellationToken)
    {
        ulong address = AddressOf(request.Address);
        if (request.Skip < 0 || request.MaxPaths < 0 || request.MaxSteps < 0)
        {
            throw new JsonRpcParamsException("skip, maxPaths and maxSteps must be 0 or more.");
        }

        var options = new RootPathOptions { Skip = request.Skip, MaxPaths = request.MaxPaths, MaxSteps = request.MaxSteps };
        return SearchReferences(address, index => index.Find(address, options, cancellationToken), cancellationToken);
    }

    private ReferrerReport FindReferrers(ReferrersRequest request, CancellationToken cancellationToken)
    {
        ulong address = AddressOf(request.Address);
        if (request.Skip < 0 || request.Top < 0)
        {
            throw new JsonRpcParamsException("skip and top must be 0 or more.");
        }

        var options = new ReferrerOptions { Type = request.Type, Skip = request.Skip, Top = request.Top };
        return SearchReferences(address, index => index.Referrers(address, options, cancellationToken), cancellationToken);
    }

    // Roots and referrers share one index of who references each live object, built by the first of them; a heap that
    // cannot be measured gets an index that says why.
    private T SearchReferences<T>(ulong address, Func<RootIndex, T> search, CancellationToken cancellationToken)
    {
        DumpSession session = SessionOrFail();
        try
        {
            return OrResourceLimit(() =>
            {
                RootIndex.ThrowIfNoObjectAt(session, address);
                return search(RetainedAnalysis.Shortfall(session) is null ? Heap().Roots(cancellationToken) : _roots ??= RootIndex.Build(session, cancellationToken));
            });
        }
        catch (UnknownObjectException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.UnknownObject, ex.Message, ObjectReport.AddressHint));
        }
    }

    private RetainedReport MeasureRetained(RetainedOptions options, CancellationToken cancellationToken)
    {
        ThrowIfNegative(options.Skip, options.Top, options.MinBytes);
        HeapMeasurements heap = Heap();
        return OrResourceLimit(() => heap.Retained(options, cancellationToken));
    }

    private ReproduceReport Reproduce(ReproduceRequest request, CancellationToken cancellationToken)
    {
        if (request.TimeLimitSeconds is < 1 or > 3600)
        {
            throw new JsonRpcParamsException("timeLimitSeconds must be from 1 to 3600.");
        }

        if (request.Frame is < 0)
        {
            throw new JsonRpcParamsException("frame must not be negative.");
        }

        return ReproduceReport.Read(
            SessionOrFail(),
            new ReproduceOptions
            {
                Worker = request.Worker,
                ThreadId = request.Thread,
                ProgramFolder = Folder(request.Program, "program"),
                FixedFolder = Folder(request.Fixed, "fixed"),
                Frame = request.Frame,
                TimeLimit = TimeSpan.FromSeconds(request.TimeLimitSeconds),
            },
            cancellationToken);

        static string? Folder(string? path, string name)
        {
            if (path is null)
            {
                return null;
            }

            if (!Path.IsPathFullyQualified(path))
            {
                throw new JsonRpcParamsException($"{name} must be a full path.");
            }

            if (!Directory.Exists(path))
            {
                throw new RequestFailedException(Detail(ErrorCode.InvalidArguments, $"There is no folder {path}.", $"Give {name} as the full path of a folder with the program's build."));
            }

            return ReproduceOptions.Unreadable(path) is { } unreadable
                ? throw new RequestFailedException(Detail(ErrorCode.InvalidArguments, unreadable, $"Give {name} as the folder of the program's build itself."))
                : path;
        }
    }

    // The cuts come off the kept graph: only the dominators of the heap without them are computed for each request.
    private WhatIfReport MeasureWhatIf(WhatIfRequest request, CancellationToken cancellationToken)
    {
        ThrowIfNegative(request.Skip, request.Top, request.MinBytes);
        if (request.Cuts is not { Count: > 0 } texts || texts.Any(string.IsNullOrWhiteSpace))
        {
            throw new JsonRpcParamsException("cuts lists no cut or an empty one.");
        }

        List<HeapCut> cuts = [];
        foreach (string text in texts)
        {
            cuts.Add(HeapCut.TryParse(text, out HeapCut? cut, out string? error) ? cut : throw new JsonRpcParamsException(error));
        }

        DumpSession session = SessionOrFail();
        try
        {
            var options = new RetainedOptions { Skip = request.Skip, Top = request.Top, MinBytes = request.MinBytes };
            return OrResourceLimit(() => RetainedAnalysis.Shortfall(session) is null
                ? Heap().WhatIf(cuts, options, cancellationToken)
                : WhatIfAnalysis.Measure(session, cuts, options, cancellationToken));
        }
        catch (UnmatchedCutException ex)
        {
            throw new RequestFailedException(Detail(ErrorCode.InvalidArguments, ex.Message, WhatIfAnalysis.CutHint));
        }
    }

    private MemoryReport MeasureMemory(MemoryOptions options, CancellationToken cancellationToken) =>
        MemoryComposition.Measure(SessionOrFail(), options, cancellationToken);

    private HeapCensus TakeCensus(CensusRequest request, CancellationToken cancellationToken) =>
        Heap().Census(request.Owners, cancellationToken);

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

    private static void ThrowIfNegative(int skip, int top, long minBytes)
    {
        if (skip < 0 || top < 0 || minBytes < 0)
        {
            throw new JsonRpcParamsException("skip, top and minBytes must be 0 or more.");
        }
    }

    private static ulong AddressOf(string text, string name = "address") =>
        ObjectReport.TryParseAddress(text, out ulong address) ? address : throw new JsonRpcParamsException($"{name} must be {ObjectReport.AddressFormat}.");

    private async Task<AnalysisReport> AnalyzeAsync(JsonElement id, AnalyzeRequest request, CancellationToken cancellationToken)
    {
        if (request.Rules is { } ids && (ids.Count == 0 || ids.Any(string.IsNullOrWhiteSpace)))
        {
            throw new JsonRpcParamsException("rules lists no rule or an empty one; leave it out to run every rule.");
        }

        DumpSession session = SessionOrFail();

        if (request.TimeLimitSeconds is { } seconds && !(seconds > 0 && seconds <= AnalysisOptions.MaxTimeLimit.TotalSeconds))
        {
            throw new JsonRpcParamsException(string.Create(CultureInfo.InvariantCulture, $"timeLimitSeconds must be more than 0 and at most {AnalysisOptions.MaxTimeLimit.TotalSeconds}."));
        }

        var options = new AnalysisOptions
        {
            RuleIds = request.Rules is { } rules ? rules.Select(r => r.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal) : null,
            MaxCost = request.MaxCost,
            TimeLimit = request.TimeLimitSeconds is { } limit ? TimeSpan.FromSeconds(limit) : null,
            StatedTimeLimit = request.StatedTimeLimitSeconds is { } stated && stated > 0 && stated <= AnalysisOptions.MaxTimeLimit.TotalSeconds ? TimeSpan.FromSeconds(stated) : null,
        };

        IEnumerable<AnalysisUpdate> updates;
        try
        {
            updates = _runner.Run(session, Heap(), options, cancellationToken);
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
                await _rpc.WriteNotificationAsync(EngineProtocol.AnalyzeProgressNotification, progress, EngineJsonContext.Default.AnalyzeProgress).ConfigureAwait(false);
            }

            if (afterRule is not null)
            {
                TestHook(afterRule);
                afterRule = null;
            }
        }

        return report ?? throw new InvalidOperationException("The analysis ended without a report.");
    }

    private ModuleReport ListModules(ModulesRequest request, CancellationToken cancellationToken)
    {
        var extractor = new ModuleExtractor(SessionOrFail());
        IReadOnlyList<DumpModule> selected = Select(extractor, request.Names, request.ImageBases);
        // Native libraries are chosen by name only: image bases name PE modules, whose images are read.
        return extractor.Report(
            selected,
            [],
            request.Image ? [.. extractor.ReadImages(selected, cancellationToken)] : [],
            request.ImageBases.Count == 0 ? extractor.SelectNative(request.Names) : []);
    }

    /// <summary>The modules chosen by name or by address; both together are refused.</summary>
    private static IReadOnlyList<DumpModule> Select(ModuleExtractor extractor, IReadOnlyList<string> names, IReadOnlyList<string> imageBases)
    {
        if (imageBases.Count == 0)
        {
            return extractor.Select(names);
        }

        if (names.Count > 0)
        {
            throw new RequestFailedException(Detail(ErrorCode.InvalidArguments, "Give names or imageBases, not both."));
        }

        return extractor.SelectAt(imageBases, out string? unknown)
            ?? throw new RequestFailedException(Detail(ErrorCode.InvalidArguments, $"No module is loaded at {unknown}.", "Give each module's imageBase as the module report lists it."));
    }

    private ModuleReport ExtractModules(ExtractRequest request, CancellationToken cancellationToken)
    {
        DumpSession session = SessionOrFail();
        if (!Path.IsPathFullyQualified(request.Folder))
        {
            throw new RequestFailedException(Detail(ErrorCode.InvalidArguments, "folder must be a full path: the engine's working folder is not the host's."));
        }

        if (ModuleExtractor.CannotExtractInto(request.Folder) is { } problem)
        {
            throw new RequestFailedException(Detail(ErrorCode.OutputNotWritable, $"Refusing to extract into {request.Folder}: {problem}", "Choose a new or empty folder."));
        }

        var extractor = new ModuleExtractor(session);
        IReadOnlyList<DumpModule> selected = Select(extractor, request.Names, request.ImageBases);

        try
        {
            return extractor.Report(selected, [.. extractor.Extract(selected, request.Folder, cancellationToken)]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RequestFailedException(Detail(ErrorCode.OutputNotWritable, $"Cannot write to {request.Folder}: {ex.Message}"));
        }
    }

    private DumpSession SessionOrFail() =>
        _session ?? throw new RequestFailedException(Detail(ErrorCode.InvalidArguments, "No dump is open.", $"Send {EngineProtocol.Open} first."));

    // The types, objects, retained measurements and census of the open dump, which share walks of its heap.
    private HeapMeasurements Heap() => _heap ??= new HeapMeasurements(SessionOrFail());

    private sealed class RequestFailedException(ErrorDetail error) : Exception(error.Message)
    {
        public ErrorDetail Error { get; } = error;
    }
}
