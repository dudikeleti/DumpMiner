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

    /// <param name="heap">The heap to walk.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <param name="only">The kinds to keep; every kind when empty.</param>
    internal HeapInstances(ClrHeap heap, CancellationToken cancellationToken, params ReadOnlySpan<InstanceKind> only)
    {
        Dictionary<ClrType, InstanceKind?> kinds = [];
        long count = 0;
        foreach (ClrObject obj in heap.EnumerateObjects(carefully: true))
        {
            if (++count % CancellationInterval == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (obj.Type is not { } type)
            {
                continue;
            }

            if (!kinds.TryGetValue(type, out InstanceKind? kind))
            {
                kinds.Add(type, kind = KindOf(type) is { } of && (only.IsEmpty || only.Contains(of)) ? of : null);
            }

            if (kind is { } found)
            {
                (CollectionsMarshal.GetValueRefOrAddDefault(_instances, found, out _) ??= []).Add(obj);
            }
        }
    }

    /// <summary>The objects of one kind, in heap order.</summary>
    public IReadOnlyList<ClrObject> Of(InstanceKind kind) => _instances.GetValueOrDefault(kind) ?? [];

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
