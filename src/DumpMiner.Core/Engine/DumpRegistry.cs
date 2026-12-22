// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Cryptography;
using DumpMiner.Analysis;

namespace DumpMiner.Engine;

/// <summary>
/// Open dumps, each in its own engine process, by handle: the part of a host that the MCP server and the desktop host
/// share. Requests on one dump run one at a time, but for quick ones (<see cref="UseAnyAsync{T}"/>), which a second
/// engine of the dump serves while the first runs a long request; different dumps run in parallel. An engine that
/// crashed is started again on the next request for it.
/// </summary>
public sealed class DumpRegistry(DumpRegistrySettings settings) : IAsyncDisposable
{
    // Paths name the same file regardless of case where the file system usually ignores it.
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    // A per-process prefix, so a handle from an earlier server process is very unlikely to match one of this process.
    private readonly string _prefix = RandomNumberGenerator.GetString("abcdefghijklmnopqrstuvwxyz234567", 4);
    private readonly Lock _lock = new();
    private readonly Dictionary<string, RegisteredDump> _dumps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<RegisteredDump>> _opening = new(PathComparer);
    private readonly CancellationTokenSource _stopping = new();
    private bool _stopped;
    private int _opened;
    private long _clock;

    /// <summary>
    /// Opens the dump that <paramref name="request"/> names, or returns the handle it is already open under, whatever
    /// options that open used, but for the folder with the program's files: a dump opened without the folder that
    /// <paramref name="request"/> names is opened again with it, under a handle of its own, since what was read without
    /// those files can differ. Calls for the same path while it opens share one engine. When more than
    /// <see cref="DumpRegistrySettings.MaxOpenDumps"/> dumps are then open, the one used least recently is closed,
    /// preferring one that is not busy.
    /// </summary>
    /// <exception cref="EngineException">The engine could not start or open the dump.</exception>
    public async Task<RegisteredDump> OpenAsync(OpenRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        string fullPath = Path.GetFullPath(request.Path);
        string? programFolder = request.ProgramFolder is { } folder ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) : null;
        request = request with { Path = fullPath, ProgramFolder = programFolder };
        Task<RegisteredDump> opening;
        lock (_lock)
        {
            if (_stopped)
            {
                throw Stopping();
            }

            if (_dumps.Values
                .Where(d => PathComparer.Equals(d.Path, fullPath) && (programFolder is null || PathComparer.Equals(d.Request.ProgramFolder, programFolder)))
                .MaxBy(static d => d.LastUsed) is { } open)
            {
                open.Touch(Tick());
                return open;
            }

            string key = OpeningKey(request);
            if (!_opening.TryGetValue(key, out opening!))
            {
                // Not cancelled by the caller: another call for the same path may wait for it. The server's stop cancels
                // it. It runs on the thread pool, so it removes itself from _opening only after it was added.
                opening = Task.Run(() => OpenNewAsync(request), CancellationToken.None);
                _opening.Add(key, opening);
            }
        }

        return await opening.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs <paramref name="action"/> with the engine of <paramref name="handle"/>, after the requests already
    /// running on it, and starts the engine again first if it crashed. The action gets
    /// <paramref name="cancellationToken"/> limited to <see cref="DumpRegistrySettings.CallTimeLimit"/>, and the part of the
    /// limit that is left when it starts.
    /// </summary>
    /// <exception cref="EngineException">
    /// The handle is unknown or was closed, the engine could not start again, the action failed, or it ran out of time.
    /// </exception>
    public async Task<T> UseAsync<T>(string handle, Func<RegisteredDump, EngineClient, CallBudget, Task<T>> action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        RegisteredDump dump = Find(handle);
        await dump.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return await RunAsync(dump, second: false, action, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs <paramref name="action"/>, a request that every engine of the dump answers alike without walking its heap,
    /// such as reading threads, a stack, locks, an object or code: on the dump's engine when that is free or serves
    /// another such request, else on a second engine of the dump, started the first time it is needed and kept until
    /// the dump closes. So it does not wait for a long request, such as an analysis's heap stage. Otherwise as
    /// <see cref="UseAsync{T}"/>.
    /// </summary>
    /// <exception cref="EngineException">
    /// The handle is unknown or was closed, the engine could not start, the action failed, or it ran out of time.
    /// </exception>
    public async Task<T> UseAnyAsync<T>(string handle, Func<RegisteredDump, EngineClient, CallBudget, Task<T>> action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        RegisteredDump dump = Find(handle);
        CancellationToken longRequest = dump.LongRequest;
        if (!longRequest.IsCancellationRequested)
        {
            // Waits for the dump's engine until a long request takes it.
            using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, longRequest);
            bool entered = false;
            try
            {
                await dump.Gate.WaitAsync(wait.Token).ConfigureAwait(false);
                entered = true;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // A long request took the engine first.
            }

            if (entered)
            {
                return await RunAsync(dump, second: false, action, cancellationToken, quick: true).ConfigureAwait(false);
            }
        }

        await dump.SecondGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return await RunAsync(dump, second: true, action, cancellationToken, quick: true).ConfigureAwait(false);
    }

    // Runs the action with the dump's first or second engine, whose gate the caller holds, and releases the gate.
    private async Task<T> RunAsync<T>(RegisteredDump dump, bool second, Func<RegisteredDump, EngineClient, CallBudget, Task<T>> action, CancellationToken cancellationToken, bool quick = false)
    {
        SemaphoreSlim gate = second ? dump.SecondGate : dump.Gate;
        bool longRequest = !second && !quick;
        if (longRequest)
        {
            dump.LongRequestStarts();
        }

        try
        {
            if (dump.IsClosed)
            {
                throw UnknownHandle(dump.Handle, closedWhileRunning: false);
            }

            dump.Touch(Tick());
            long started = TimeProvider.System.GetTimestamp();
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(settings.CallTimeLimit);
            try
            {
                EngineClient engine = dump.EngineOf(second) is { HasEnded: false } running ? running : await StartAgainAsync(dump, second, limit.Token).ConfigureAwait(false);
                T result = await action(dump, engine, new CallBudget(settings.CallTimeLimit - TimeProvider.System.GetElapsedTime(started), settings.CallTimeLimit, limit.Token)).ConfigureAwait(false);

                // Closing ends the engine, and an analysis then reports its rules as stopped instead of failing.
                return dump.IsClosed ? throw UnknownHandle(dump.Handle, closedWhileRunning: true) : result;
            }
            catch (EngineException) when (dump.IsClosed)
            {
                throw UnknownHandle(dump.Handle, closedWhileRunning: true);
            }
            catch (Exception ex) when (OutOfTime(ex, limit, cancellationToken))
            {
                throw TimedOut("the request", ex);
            }
        }
        finally
        {
            if (longRequest)
            {
                dump.LongRequestEnds();
            }

            dump.Touch(Tick());
            gate.Release();
        }
    }

    /// <summary>Closes the dump of <paramref name="handle"/> and ends its engine, without waiting for a request that runs on it.</summary>
    /// <exception cref="EngineException">The handle is unknown.</exception>
    public async Task CloseAsync(string handle)
    {
        RegisteredDump dump = Find(handle);
        lock (_lock)
        {
            _dumps.Remove(handle);
        }

        await dump.DisposeAsync().ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        RegisteredDump[] dumps;
        Task<RegisteredDump>[] opening;
        lock (_lock)
        {
            _stopped = true;
            dumps = [.. _dumps.Values];
            _dumps.Clear();
            opening = [.. _opening.Values];
        }

        await _stopping.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(opening.Select(async task =>
            {
                try
                {
                    await (await task.ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is EngineException or OperationCanceledException)
                {
                    // It never opened.
                }
                catch (Exception ex)
                {
                    settings.Log($"Opening a dump failed while the {settings.Owner} stopped: {ex}");
                }
            })).ConfigureAwait(false);
        }
        finally
        {
            await Task.WhenAll(dumps.Select(d => d.DisposeAsync().AsTask())).ConfigureAwait(false);
            _stopping.Dispose();
        }
    }

    private async Task<RegisteredDump> OpenNewAsync(OpenRequest request)
    {
        try
        {
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
            limit.CancelAfter(settings.CallTimeLimit);
            EngineClient engine;
            DumpInfo info;
            try
            {
                (engine, info) = await StartAsync(request, limit.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (OutOfTime(ex, limit, _stopping.Token))
            {
                throw TimedOut("opening the dump", ex);
            }
            catch (Exception ex) when (_stopping.IsCancellationRequested && ex is OperationCanceledException or EngineException)
            {
                throw Stopping();
            }

            string handle = string.Create(CultureInfo.InvariantCulture, $"{_prefix}-{Interlocked.Increment(ref _opened)}");
            var dump = new RegisteredDump(handle, request.Path, request, engine, info);
            dump.Touch(Tick());
            RegisteredDump? evicted;
            lock (_lock)
            {
                if (_stopped)
                {
                    evicted = dump;
                }
                else
                {
                    _dumps.Add(handle, dump);
                    evicted = _dumps.Count > settings.MaxOpenDumps ? LeastRecentlyUsed(except: dump) : null;
                    if (evicted is not null)
                    {
                        _dumps.Remove(evicted.Handle);
                    }
                }
            }

            if (evicted is not null)
            {
                if (evicted != dump)
                {
                    settings.Log($"Closed {evicted.Handle}, the dump used least recently, because {settings.MaxOpenDumps} dumps are open.");
                }

                await evicted.DisposeAsync().ConfigureAwait(false);
            }

            return evicted == dump ? throw Stopping() : dump;
        }
        finally
        {
            lock (_lock)
            {
                _opening.Remove(OpeningKey(request));
            }
        }
    }

    // No path holds the separator.
    private static string OpeningKey(OpenRequest request) => $"{request.Path}\0{request.ProgramFolder}";

    // An idle dump first: closing a busy one ends the request that runs on it.
    private RegisteredDump? LeastRecentlyUsed(RegisteredDump except) =>
        _dumps.Values.Where(d => d != except).OrderBy(d => d.IsBusy).ThenBy(d => d.LastUsed).FirstOrDefault();

    // Starts the dump's first engine again after it ended, or its second engine the first time it is needed.
    private async Task<EngineClient> StartAgainAsync(RegisteredDump dump, bool second, CancellationToken cancellationToken)
    {
        if (dump.TakeEngine(second) is { } ended)
        {
            await ended.DisposeAsync().ConfigureAwait(false);
        }
        else if (second)
        {
            settings.Log($"Started a second engine for {dump.Handle}, which answers quick requests while the first runs a long one.");
        }

        EngineClient engine = await EngineClient.StartAsync(settings.Engine, settings.Log, cancellationToken).ConfigureAwait(false);

        // Set before it opens the dump, which can take long, so that closing the dump or stopping the server ends it.
        if (!dump.TrySetEngine(engine, second))
        {
            await engine.DisposeAsync().ConfigureAwait(false);
            throw UnknownHandle(dump.Handle, closedWhileRunning: true);
        }

        try
        {
            await engine.RequestAsync(EngineProtocol.Open, dump.Request, EngineJsonContext.Default.OpenRequest, AnalysisJsonContext.Default.DumpInfo, null, cancellationToken).ConfigureAwait(false);
            return engine;
        }
        catch
        {
            if (dump.TakeEngine(second) is { } failed)
            {
                await failed.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }
    }

    private RegisteredDump Find(string handle)
    {
        lock (_lock)
        {
            if (_dumps.TryGetValue(handle, out RegisteredDump? dump))
            {
                return dump;
            }
        }

        throw UnknownHandle(handle, closedWhileRunning: false);
    }

    private EngineException Stopping() => new(new ErrorDetail { Code = ErrorCode.Cancelled, Message = $"The {settings.Owner} is stopping." });

    private EngineException UnknownHandle(string handle, bool closedWhileRunning) => new(new ErrorDetail
    {
        Code = ErrorCode.UnknownHandle,
        Message = closedWhileRunning ? $"The dump with the handle {handle} was closed while the request ran." : $"There is no open dump with the handle {handle}.",
        Hint = settings.UnknownHandleHint,
    });

    private long Tick() => Interlocked.Increment(ref _clock);

    // The limit, and not the caller or the server's stop, ended the request: by cancelling it, or by ending an engine
    // that did not stop when asked.
    private static bool OutOfTime(Exception ex, CancellationTokenSource limit, CancellationToken outer) =>
        limit.IsCancellationRequested && !outer.IsCancellationRequested
        && ex is OperationCanceledException or EngineCrashedException or EngineException { Error.Code: ErrorCode.Cancelled };

    private EngineException TimedOut(string what, Exception ex)
    {
        string seconds = settings.CallTimeLimit.TotalSeconds.ToString(CultureInfo.InvariantCulture);
        settings.Log($"Stopped {what} after the call time limit of {seconds} s: {ex.Message}");
        return new EngineException(new ErrorDetail
        {
            Code = ErrorCode.TimeLimit,
            Message = ex is EngineCrashedException
                ? $"The dump's engine was ended because {what} ran longer than the {settings.Owner}'s limit of {seconds} seconds and did not stop when cancelled."
                : $"{char.ToUpperInvariant(what[0])}{what[1..]} was cancelled because it ran longer than the {settings.Owner}'s limit of {seconds} seconds.",
            Hint = settings.TimeLimitHint,
        });
    }

    private async Task<(EngineClient Engine, DumpInfo Info)> StartAsync(OpenRequest request, CancellationToken cancellationToken)
    {
        EngineClient engine = await EngineClient.StartAsync(settings.Engine, settings.Log, cancellationToken).ConfigureAwait(false);
        try
        {
            DumpInfo info = await engine.RequestAsync(EngineProtocol.Open, request, EngineJsonContext.Default.OpenRequest, AnalysisJsonContext.Default.DumpInfo, null, cancellationToken).ConfigureAwait(false);
            return (engine, info);
        }
        catch
        {
            await engine.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}

/// <summary>A dump that a <see cref="DumpRegistry"/> has open.</summary>
public sealed class RegisteredDump(string handle, string path, OpenRequest request, EngineClient engine, DumpInfo info) : IAsyncDisposable
{
    private readonly Lock _lock = new();
    private EngineClient? _engine = engine;
    private EngineClient? _second;
    private CancellationTokenSource _longRequest = new();
    private bool _closed;
    private long _lastUsed;

    /// <summary>The handle that names the dump in requests.</summary>
    public string Handle { get; } = handle;

    /// <summary>The dump's full path.</summary>
    public string Path { get; } = path;

    /// <summary>How the dump was opened; a new engine for the dump opens it the same way.</summary>
    public OpenRequest Request { get; } = request;

    /// <summary>What the engine read when it opened the dump.</summary>
    public DumpInfo Info { get; } = info;

    /// <summary>The engine; null once the dump is closed, or while a crashed engine is replaced.</summary>
    public EngineClient? Engine
    {
        get
        {
            lock (_lock)
            {
                return _engine;
            }
        }
    }

    /// <summary>The latest complete analysis report, which later requests on the dump can read without analysing again.</summary>
    public AnalysisReport? LatestReport { get; set; }

    /// <summary>Lets one request at a time use the engine.</summary>
    internal SemaphoreSlim Gate { get; } = new(1, 1);

    /// <summary>Lets one quick request at a time use the second engine.</summary>
    internal SemaphoreSlim SecondGate { get; } = new(1, 1);

    /// <summary>Cancelled while a long request uses the engine, so that quick requests turn to the second engine.</summary>
    internal CancellationToken LongRequest
    {
        get
        {
            lock (_lock)
            {
                return _longRequest.Token;
            }
        }
    }

    internal bool IsBusy => Gate.CurrentCount == 0;

    /// <summary>Whether the dump was closed; its handle is then unknown.</summary>
    public bool IsClosed
    {
        get
        {
            lock (_lock)
            {
                return _closed;
            }
        }
    }

    internal long LastUsed => Interlocked.Read(ref _lastUsed);

    internal void Touch(long tick) => Interlocked.Exchange(ref _lastUsed, tick);

    internal void LongRequestStarts()
    {
        CancellationTokenSource longRequest;
        lock (_lock)
        {
            longRequest = _longRequest;
        }

        // Outside the lock: the quick requests that wait for the engine turn to the second one in its callbacks.
        longRequest.Cancel();
    }

    internal void LongRequestEnds()
    {
        lock (_lock)
        {
            _longRequest = new CancellationTokenSource();
        }
    }

    /// <summary>The first engine, or the second; null while it is not running.</summary>
    internal EngineClient? EngineOf(bool second)
    {
        lock (_lock)
        {
            return second ? _second : _engine;
        }
    }

    /// <summary>Takes the first engine or the second out, to replace it.</summary>
    internal EngineClient? TakeEngine(bool second)
    {
        lock (_lock)
        {
            EngineClient? engine = second ? _second : _engine;
            if (second)
            {
                _second = null;
            }
            else
            {
                _engine = null;
            }

            return engine;
        }
    }

    /// <summary>Sets a new first or second engine, unless the dump was closed meanwhile.</summary>
    internal bool TrySetEngine(EngineClient engine, bool second)
    {
        lock (_lock)
        {
            if (_closed)
            {
                return false;
            }

            if (second)
            {
                _second = engine;
            }
            else
            {
                _engine = engine;
            }

            return true;
        }
    }

    /// <summary>Ends the engines at once: a request that runs on one fails, and no new engine starts for this dump.</summary>
    public async ValueTask DisposeAsync()
    {
        EngineClient? engine;
        EngineClient? second;
        lock (_lock)
        {
            _closed = true;
            (engine, second) = (_engine, _second);
            (_engine, _second) = (null, null);
        }

        foreach (EngineClient? running in (EngineClient?[])[engine, second])
        {
            if (running is not null)
            {
                await running.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}

/// <summary>What a request on an open dump may spend: <see cref="Token"/> ends at the call time limit, and <see cref="Remaining"/> is the time left when the request started.</summary>
/// <param name="Remaining">The part of the call time limit left when the request started.</param>
/// <param name="Limit">The call time limit, as it was set.</param>
/// <param name="Token">Cancelled at the call time limit, or when the caller cancels.</param>
public readonly record struct CallBudget(TimeSpan Remaining, TimeSpan Limit, CancellationToken Token);
