// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>Kinds of object that rules look up by instance rather than by following references.</summary>
internal enum InstanceKind
{
    /// <summary>A <c>System.Threading.Tasks.Task</c> of any kind, such as an async method's state machine box or a promise.</summary>
    Task,

    /// <summary>A <c>TaskExceptionHolder</c>: the exceptions of a faulted or canceled task.</summary>
    TaskExceptionHolder,

    /// <summary>A <c>System.Threading.Timer</c>: what code holds to change or dispose a timer.</summary>
    ThreadingTimer,

    /// <summary>The <c>ITimer</c> that <c>TimeProvider.System</c> creates.</summary>
    TimeProviderTimer,

    /// <summary>A <c>System.Net.Http.HttpConnectionPool</c>: the connections one HTTP handler keeps to one origin.</summary>
    HttpConnectionPool,

    /// <summary>
    /// A <c>Microsoft.Extensions.Http.ExpiredHandlerTrackingEntry</c>: a handler that <c>IHttpClientFactory</c> rotated
    /// out, which it keeps until no client uses the handler, and then disposes.
    /// </summary>
    ExpiredHttpClientFactoryHandler,

    /// <summary>
    /// The last stage of a <c>SocketsHttpHandler</c>, which holds its pool manager: <c>System.Net.Http.HttpConnectionHandler</c>,
    /// or before .NET 10 also <c>HttpAuthenticatedConnectionHandler</c>.
    /// </summary>
    HttpConnectionHandler,

    /// <summary>A <c>Grpc.Net.Client.GrpcChannel</c>, which keeps the HTTP handler that a gRPC client's calls go through.</summary>
    GrpcChannel,

    /// <summary>A <c>Microsoft.Extensions.Caching.Memory.MemoryCache</c>, the <c>IMemoryCache</c> that <c>AddMemoryCache</c> registers, or a type derived from it.</summary>
    MemoryCache,

    /// <summary>A <c>System.Runtime.Caching.MemoryCacheStore</c>: a part of the entries of that library's <c>MemoryCache</c>.</summary>
    RuntimeCacheStore,

    /// <summary>A <c>StateManager</c>: the change tracker of an Entity Framework Core <c>DbContext</c>.</summary>
    ChangeTracker,

    /// <summary>A <c>ServiceProviderEngineScope</c>: a scope of a service provider of <c>Microsoft.Extensions.DependencyInjection</c>, its root scope included.</summary>
    ServiceScope,

    /// <summary>A <c>ServiceCallSite</c> of <c>Microsoft.Extensions.DependencyInjection</c>: how a provider makes a service, which keeps the singleton it made.</summary>
    ServiceCallSite,

    /// <summary>A <c>System.Exception</c> of any type, thrown or not.</summary>
    Exception,

    /// <summary>A <c>System.Collections.Concurrent.ConcurrentDictionary</c>.</summary>
    ConcurrentDictionary,

    /// <summary>A <c>System.Threading.SemaphoreSlim</c>: a gate that async calls wait for with <c>WaitAsync</c>.</summary>
    SemaphoreSlim,

    /// <summary>A channel that keeps only so many items, which <c>Channel.CreateBounded</c> makes: a write to a full one waits.</summary>
    BoundedChannel,

    /// <summary>The <c>ApplicationLifetime</c> of a generic host of <c>Microsoft.Extensions.Hosting</c>, which signals that the application has started and stops.</summary>
    HostLifetime,

    /// <summary>A <c>System.Diagnostics.Process</c>: a process that the program started or looks at.</summary>
    Process,

    /// <summary>
    /// A continuation of a call that .NET 11's runtime async runs: a <c>System.Runtime.CompilerServices.Continuation</c>,
    /// which keeps the locals of one method of the call until it resumes.
    /// </summary>
    AsyncContinuation,

    /// <summary>A <c>SourceCore</c> of <c>System.Threading.Tasks.Dataflow</c>: the part of a block that passes its items on to the blocks it is linked to.</summary>
    DataflowSource,

    /// <summary>A <c>System.IO.StreamWriter</c>.</summary>
    StreamWriter,

    /// <summary>A <c>System.IO.StreamReader</c>.</summary>
    StreamReader,
}

/// <summary>
/// The objects of the kinds in <see cref="InstanceKind"/>, found in one pass over every object of the managed heap and
/// shared by every rule. The pass includes objects that nothing references any more but that no garbage collection has
/// freed yet; <see cref="HeapGraph"/> tells the live ones apart. Built on first use; not thread-safe.
/// </summary>
internal sealed class HeapInstances
{
    private const int CancellationInterval = 4096;

    private readonly Dictionary<InstanceKind, List<ClrObject>> _instances = [];
    private readonly List<UnreadStretch> _unread = [];
    private readonly HashSet<string> _filesOfNames = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="heap">The heap to walk.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <param name="only">The kinds to keep; every kind when empty.</param>
    internal HeapInstances(ClrHeap heap, CancellationToken cancellationToken, params ReadOnlySpan<InstanceKind> only)
        : this(heap, pastFailures: false, cancellationToken, only)
    {
    }

    /// <param name="heap">The heap to walk.</param>
    /// <param name="pastFailures">
    /// Whether to go on with the next segment where ClrMD's walk fails, which is for a caller that looks at <see cref="Unread"/>.
    /// </param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <param name="only">The kinds to keep; every kind when empty.</param>
    internal HeapInstances(ClrHeap heap, bool pastFailures, CancellationToken cancellationToken, params ReadOnlySpan<InstanceKind> only)
        : this(heap, pastFailures, only.IsEmpty ? KindOf : OneOf([.. only]), cancellationToken)
    {
    }

    private HeapInstances(ClrHeap heap, bool pastFailures, Func<ClrType, InstanceKind?> kindOf, CancellationToken cancellationToken)
    {
        Dictionary<ClrType, InstanceKind?> kinds = [];
        ClrType? last = null;
        InstanceKind? known = null;
        long count = 0;
        foreach (ClrSegment segment in heap.Segments)
        {
            ulong? unread = null;
            ClrObject previous = default;
            foreach (ClrObject obj in pastFailures ? UntilFailure(segment) : segment.EnumerateObjects(carefully: true))
            {
                if (++count % CancellationInterval == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (obj.Type is not { } type)
                {
                    // A walk that failed did so at the object before.
                    unread ??= obj.Address != 0 ? obj.Address : previous.Address != 0 ? previous.Address : segment.ObjectRange.Start;
                    continue;
                }

                if (unread is { } start)
                {
                    _unread.Add(new UnreadStretch(start, obj.Address, segment.Kind));
                    unread = null;
                }

                if (!ObjectReader.FitsIn(segment, obj))
                {
                    // Its number of elements was overwritten, so nothing tells where the next object starts.
                    unread = obj.Address;
                    break;
                }

                previous = obj;
                if (!ReferenceEquals(type, last))
                {
                    if (!kinds.TryGetValue(type, out known))
                    {
                        kinds.Add(type, known = kindOf(type));
                        if (MetadataNames.MissingFileOf(type) is { } file)
                        {
                            _filesOfNames.Add(file);
                        }
                    }

                    last = type;
                }

                if (known is { } found)
                {
                    (CollectionsMarshal.GetValueRefOrAddDefault(_instances, found, out _) ??= []).Add(obj);
                }
            }

            if (unread is { } rest)
            {
                _unread.Add(new UnreadStretch(rest, segment.ObjectRange.End, segment.Kind));
            }
        }
    }

    /// <summary>A walk that keeps no object, and only tells what of the heap cannot be read.</summary>
    internal static HeapInstances KeepingNone(ClrHeap heap, CancellationToken cancellationToken) => new(heap, pastFailures: true, static _ => null, cancellationToken);

    /// <summary>Where the walk found no object although one should have started there.</summary>
    public IReadOnlyList<UnreadStretch> Unread => _unread;

    /// <summary>The files that would name types of objects found, which neither the dump nor this machine has.</summary>
    public IReadOnlySet<string> FilesOfNames => _filesOfNames;

    /// <summary>The objects of one kind, in heap order.</summary>
    public IReadOnlyList<ClrObject> Of(InstanceKind kind) => _instances.GetValueOrDefault(kind) ?? [];

    /// <summary>
    /// The objects of <paramref name="segment"/> in order, up to where ClrMD's walk fails, as it does, with whatever exception the
    /// bad bytes lead to, at a type whose record a damaged dump lost. The last object given is then the default one.
    /// </summary>
    private static IEnumerable<ClrObject> UntilFailure(ClrSegment segment)
    {
        using IEnumerator<ClrObject> objects = segment.EnumerateObjects(carefully: true).GetEnumerator();
        while (Next(objects) is var (obj, failed))
        {
            yield return obj;
            if (failed)
            {
                break;
            }
        }
    }

    private static (ClrObject Object, bool Failed)? Next(IEnumerator<ClrObject> objects)
    {
        try
        {
            return objects.MoveNext() ? (objects.Current, false) : null;
        }
        catch (Exception ex) when (OutOfResources.What(ex) is null)
        {
            return (default, true);
        }
    }

    private static Func<ClrType, InstanceKind?> OneOf(InstanceKind[] kinds) => type => KindOf(type) is { } kind && kinds.Contains(kind) ? kind : null;

    private static InstanceKind? KindOf(ClrType type) => type.DisplayName switch
    {
        "System.Threading.Tasks.TaskExceptionHolder" => InstanceKind.TaskExceptionHolder,
        "System.Threading.Timer" => InstanceKind.ThreadingTimer,
        "System.TimeProvider+SystemTimeProviderTimer" => InstanceKind.TimeProviderTimer,
        "System.Net.Http.HttpConnectionPool" => InstanceKind.HttpConnectionPool,
        "Microsoft.Extensions.Http.ExpiredHandlerTrackingEntry" => InstanceKind.ExpiredHttpClientFactoryHandler,
        ClrHttp.GrpcChannelType => InstanceKind.GrpcChannel,
        ClrHttp.ConnectionHandlerType or ClrHttp.AuthenticatedConnectionHandlerType => InstanceKind.HttpConnectionHandler,
        ClrChangeTrackers.StateManagerType => InstanceKind.ChangeTracker,
        ClrServiceScopes.ScopeType => InstanceKind.ServiceScope,
        ClrRuntimeCaches.StoreType => InstanceKind.RuntimeCacheStore,
        SemaphoreWaiters.SemaphoreType => InstanceKind.SemaphoreSlim,
        ClrHosts.LifetimeType => InstanceKind.HostLifetime,
        ClrProcesses.ProcessType => InstanceKind.Process,
        "System.IO.StreamWriter" => InstanceKind.StreamWriter,
        "System.IO.StreamReader" => InstanceKind.StreamReader,
        { } name when name.StartsWith(ClrDataflow.SourceCoreType, StringComparison.Ordinal) && name.EndsWith('>') => InstanceKind.DataflowSource,
        { } name when ClrChannels.IsBounded(name) => InstanceKind.BoundedChannel,
        { } name when name.StartsWith($"{HashSpread.ConcurrentDictionary}<", StringComparison.Ordinal) && name.EndsWith('>') => InstanceKind.ConcurrentDictionary,
        _ when ClrTasks.IsTask(type) => InstanceKind.Task,
        _ when type.IsException => InstanceKind.Exception,
        _ when ClrMapping.IsOrDerivesFrom(type, ClrMemoryCaches.MemoryCacheType) => InstanceKind.MemoryCache,
        _ when ClrMapping.IsOrDerivesFrom(type, ClrServiceScopes.CallSiteType) => InstanceKind.ServiceCallSite,
        _ when ClrTasks.IsRuntimeAsyncContinuation(type) => InstanceKind.AsyncContinuation,
        _ => null,
    };
}
