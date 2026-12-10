// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Cryptography;
using DumpMiner.Analysis;

namespace DumpMiner.Engine;

/// <summary>
/// Open dumps, each in its own engine process, by handle: the part of a host that the MCP server and the desktop host
/// share. Requests on one dump run one at a time; different dumps run in parallel. An engine that crashed is started
/// again on the next request for its dump.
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
    /// options that open used. Calls for the same path while it opens share one engine. When more than
    /// <see cref="DumpRegistrySettings.MaxOpenDumps"/> dumps are then open, the one used least recently is closed,
    /// preferring one that is not busy.
    /// </summary>
    /// <exception cref="EngineException">The engine could not start or open the dump.</exception>
    public async Task<RegisteredDump> OpenAsync(OpenRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        string fullPath = Path.GetFullPath(request.Path);
        Task<RegisteredDump> opening;
        lock (_lock)
        {
            if (_stopped)
            {
                throw Stopping();
            }

            if (_dumps.Values.FirstOrDefault(d => PathComparer.Equals(d.Path, fullPath)) is { } open)
            {
                open.Touch(Tick());
                return open;
            }

            if (!_opening.TryGetValue(fullPath, out opening!))
            {
                // Not cancelled by the caller: another call for the same path may wait for it. The server's stop cancels
                // it. It runs on the thread pool, so it removes itself from _opening only after it was added.
                opening = Task.Run(() => OpenNewAsync(request with { Path = fullPath }), CancellationToken.None);
                _opening.Add(fullPath, opening);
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
        try
        {
            if (dump.IsClosed)
            {
                throw UnknownHandle(handle, closedWhileRunning: false);
            }

            dump.Touch(Tick());
            long started = TimeProvider.System.GetTimestamp();
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(settings.CallTimeLimit);
            try
            {
                EngineClient engine = dump.Engine is { HasEnded: false } running ? running : await RestartAsync(dump, limit.Token).ConfigureAwait(false);
                T result = await action(dump, engine, new CallBudget(settings.CallTimeLimit - TimeProvider.System.GetElapsedTime(started), limit.Token)).ConfigureAwait(false);

                // Closing ends the engine, and an analysis then reports its rules as stopped instead of failing.
                return dump.IsClosed ? throw UnknownHandle(handle, closedWhileRunning: true) : result;
            }
            catch (EngineException) when (dump.IsClosed)
            {
                throw UnknownHandle(handle, closedWhileRunning: true);
            }
            catch (Exception ex) when (OutOfTime(ex, limit, cancellationToken))
            {
                throw TimedOut("the request", ex);
            }
        }
        finally
        {
            dump.Touch(Tick());
            dump.Gate.Release();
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
                _opening.Remove(request.Path);
            }
        }
    }

    // An idle dump first: closing a busy one ends the request that runs on it.
    private RegisteredDump? LeastRecentlyUsed(RegisteredDump except) =>
        _dumps.Values.Where(d => d != except).OrderBy(d => d.IsBusy).ThenBy(d => d.LastUsed).FirstOrDefault();

    private async Task<EngineClient> RestartAsync(RegisteredDump dump, CancellationToken cancellationToken)
    {
        if (dump.TakeEngine() is { } ended)
        {
            await ended.DisposeAsync().ConfigureAwait(false);
        }

        EngineClient engine = await EngineClient.StartAsync(settings.Engine, settings.Log, cancellationToken).ConfigureAwait(false);

        // Set before it opens the dump, which can take long, so that closing the dump or stopping the server ends it.
        if (!dump.TrySetEngine(engine))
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
            if (dump.TakeEngine() is { } failed)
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

    /// <summary>Takes the engine out, to replace it.</summary>
    internal EngineClient? TakeEngine()
    {
        lock (_lock)
        {
            EngineClient? engine = _engine;
            _engine = null;
            return engine;
        }
    }

    /// <summary>Sets a new engine, unless the dump was closed meanwhile.</summary>
    internal bool TrySetEngine(EngineClient engine)
    {
        lock (_lock)
        {
            if (_closed)
            {
                return false;
            }

            _engine = engine;
            return true;
        }
    }

    /// <summary>Ends the engine at once: a request that runs on it fails, and no new engine starts for this dump.</summary>
    public async ValueTask DisposeAsync()
    {
        EngineClient? engine;
        lock (_lock)
        {
            _closed = true;
            engine = _engine;
            _engine = null;
        }

        if (engine is not null)
        {
            await engine.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>What a request on an open dump may spend: <see cref="Token"/> ends at the call time limit, and <see cref="Remaining"/> is the time left when the request started.</summary>
/// <param name="Remaining">The part of the call time limit left when the request started.</param>
/// <param name="Token">Cancelled at the call time limit, or when the caller cancels.</param>
public readonly record struct CallBudget(TimeSpan Remaining, CancellationToken Token);
