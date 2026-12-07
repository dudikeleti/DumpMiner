// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Cryptography;
using DumpMiner.Analysis;
using DumpMiner.Engine;

namespace DumpMiner.Mcp;

/// <summary>
/// The dumps the server has open, each in its own engine process, by handle. Requests on one dump run one at a time;
/// different dumps run in parallel. An engine that crashed is started again on the next request for its dump.
/// </summary>
internal sealed class DumpRegistry(McpServerSettings settings) : IAsyncDisposable
{
    // Paths name the same file regardless of case where the file system usually ignores it.
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    // A per-process prefix, so a handle from an earlier server process is very unlikely to match one of this process.
    private readonly string _prefix = RandomNumberGenerator.GetString("abcdefghijklmnopqrstuvwxyz234567", 4);
    private readonly Lock _lock = new();
    private readonly Dictionary<string, OpenDump> _dumps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<OpenDump>> _opening = new(PathComparer);
    private readonly CancellationTokenSource _stopping = new();
    private bool _stopped;
    private int _opened;
    private long _clock;

    /// <summary>
    /// Opens the dump at <paramref name="path"/>, or returns the handle it is already open under. Calls for the same
    /// path while it opens share one engine. When more than <see cref="McpServerSettings.MaxOpenDumps"/> dumps are then
    /// open, the one used least recently is closed, preferring one that is not busy.
    /// </summary>
    /// <exception cref="EngineException">The engine could not start or open the dump.</exception>
    public async Task<OpenDump> OpenAsync(string path, CancellationToken cancellationToken)
    {
        string fullPath = Path.GetFullPath(path);
        Task<OpenDump> opening;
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
                opening = Task.Run(() => OpenNewAsync(fullPath), CancellationToken.None);
                _opening.Add(fullPath, opening);
            }
        }

        return await opening.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs <paramref name="action"/> with the engine of <paramref name="handle"/>, after the requests already
    /// running on it, and starts the engine again first if it crashed. The action gets
    /// <paramref name="cancellationToken"/> limited to <see cref="McpServerSettings.CallTimeLimit"/>, and the part of the
    /// limit that is left when it starts.
    /// </summary>
    /// <exception cref="EngineException">
    /// The handle is unknown or was closed, the engine could not start again, the action failed, or it ran out of time.
    /// </exception>
    public async Task<T> UseAsync<T>(string handle, Func<OpenDump, EngineClient, CallBudget, Task<T>> action, CancellationToken cancellationToken)
    {
        OpenDump dump = Find(handle);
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
        OpenDump dump = Find(handle);
        lock (_lock)
        {
            _dumps.Remove(handle);
        }

        await dump.DisposeAsync().ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        OpenDump[] dumps;
        Task<OpenDump>[] opening;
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
                    settings.Log($"Opening a dump failed while the server stopped: {ex}");
                }
            })).ConfigureAwait(false);
        }
        finally
        {
            await Task.WhenAll(dumps.Select(d => d.DisposeAsync().AsTask())).ConfigureAwait(false);
            _stopping.Dispose();
        }
    }

    private async Task<OpenDump> OpenNewAsync(string fullPath)
    {
        try
        {
            var request = new OpenRequest
            {
                Path = fullPath,
                VerifyDacSignature = settings.VerifyDacSignature,
                SymbolServers = settings.SymbolServers,
                SymbolCache = settings.SymbolCache,
                Offline = settings.Offline,
            };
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
            var dump = new OpenDump(handle, fullPath, request, engine, info);
            dump.Touch(Tick());
            OpenDump? evicted;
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
                _opening.Remove(fullPath);
            }
        }
    }

    // An idle dump first: closing a busy one ends the request that runs on it.
    private OpenDump? LeastRecentlyUsed(OpenDump except) =>
        _dumps.Values.Where(d => d != except).OrderBy(d => d.IsBusy).ThenBy(d => d.LastUsed).FirstOrDefault();

    private async Task<EngineClient> RestartAsync(OpenDump dump, CancellationToken cancellationToken)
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

    private OpenDump Find(string handle)
    {
        lock (_lock)
        {
            if (_dumps.TryGetValue(handle, out OpenDump? dump))
            {
                return dump;
            }
        }

        throw UnknownHandle(handle, closedWhileRunning: false);
    }

    private static EngineException Stopping() => new(new ErrorDetail { Code = ErrorCode.Cancelled, Message = "The server is stopping." });

    private static EngineException UnknownHandle(string handle, bool closedWhileRunning) => new(new ErrorDetail
    {
        Code = ErrorCode.UnknownHandle,
        Message = closedWhileRunning ? $"The dump with the handle {handle} was closed while the request ran." : $"There is no open dump with the handle {handle}.",
        Hint = "Call open_dump to get a handle; handles end when the dump is closed, when too many dumps are open, or when the server restarts.",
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
                ? $"The dump's engine was ended because {what} ran longer than the server's limit of {seconds} seconds and did not stop when cancelled."
                : $"{char.ToUpperInvariant(what[0])}{what[1..]} was cancelled because it ran longer than the server's limit of {seconds} seconds.",
            Hint = "The runtime's DAC can loop on a damaged dump. The user can change the limit with --call-time-limit when starting the server.",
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

/// <summary>A dump the server has open.</summary>
internal sealed class OpenDump(string handle, string path, OpenRequest request, EngineClient engine, DumpInfo info) : IAsyncDisposable
{
    private readonly Lock _lock = new();
    private EngineClient? _engine = engine;
    private bool _closed;
    private long _lastUsed;

    public string Handle { get; } = handle;

    public string Path { get; } = path;

    public OpenRequest Request { get; } = request;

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

    /// <summary>The latest complete analysis report, which <c>get_finding</c> and <c>get_evidence</c> read.</summary>
    public AnalysisReport? LatestReport { get; set; }

    /// <summary>Lets one request at a time use the engine.</summary>
    public SemaphoreSlim Gate { get; } = new(1, 1);

    public bool IsBusy => Gate.CurrentCount == 0;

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

    public long LastUsed => Interlocked.Read(ref _lastUsed);

    public void Touch(long tick) => Interlocked.Exchange(ref _lastUsed, tick);

    /// <summary>Takes the engine out, to replace it.</summary>
    public EngineClient? TakeEngine()
    {
        lock (_lock)
        {
            EngineClient? engine = _engine;
            _engine = null;
            return engine;
        }
    }

    /// <summary>Sets a new engine, unless the dump was closed meanwhile.</summary>
    public bool TrySetEngine(EngineClient engine)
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
internal readonly record struct CallBudget(TimeSpan Remaining, CancellationToken Token);
