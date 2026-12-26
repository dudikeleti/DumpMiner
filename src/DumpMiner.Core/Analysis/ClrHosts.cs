// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>Reads the generic host of <c>Microsoft.Extensions.Hosting</c>, which ASP.NET Core apps and worker services run in, and the callbacks of cancellation tokens.</summary>
internal static class ClrHosts
{
    /// <summary>The host's <c>IHostApplicationLifetime</c>.</summary>
    public const string LifetimeType = "Microsoft.Extensions.Hosting.Internal.ApplicationLifetime";

    /// <summary>
    /// The method that starts the host. It awaits <c>StartingAsync</c>, <c>StartAsync</c> and <c>StartedAsync</c> of the
    /// hosted services, and signals <c>ApplicationStarted</c> last.
    /// </summary>
    public const string StartMethod = "Microsoft.Extensions.Hosting.Internal.Host.StartAsync";

    /// <summary>A callback that is registered with a cancellation token source.</summary>
    public const string CallbackType = "System.Threading.CancellationTokenSource+CallbackNode";

    private const string HostType = "Microsoft.Extensions.Hosting.Internal.Host";

    // More callbacks than this of one source is damage.
    private const int MaxCallbacks = 1_000_000;

    /// <summary>The cancellation source of a lifetime's <c>ApplicationStarted</c>; null when it cannot be read.</summary>
    public static ClrObject? StartedSource(ClrObject lifetime) => lifetime.TryReadObjectField("_startedSource", out ClrObject source) && source.IsValid ? source : null;

    /// <summary>Whether an object, such as the state machine of <see cref="StartMethod"/>, references the host whose lifetime <paramref name="lifetime"/> is.</summary>
    public static bool ReferencesHostOf(ClrObject obj, ClrObject lifetime) => obj.EnumerateReferences().Any(host =>
        host.Type?.DisplayName == HostType && host.TryReadObjectField("_applicationLifetime", out ClrObject own) && own.Address == lifetime.Address);

    /// <summary>
    /// What a cancellation token source will call when it is canceled, and what the sources linked to it will: each
    /// callback's delegate and the state it gets, and whether a linked source calls it, which something else can cancel
    /// too. A source that was canceled has no callbacks left.
    /// </summary>
    public static IEnumerable<(ClrObject Callback, ClrObject State, bool Linked)> Callbacks(ClrObject source)
    {
        HashSet<ulong> seen = [source.Address];
        Queue<(ClrObject Source, bool Linked)> sources = new([(source, false)]);
        while (sources.TryDequeue(out (ClrObject Source, bool Linked) current))
        {
            if (!current.Source.TryReadObjectField("_registrations", out ClrObject registrations) || !registrations.IsValid || !registrations.TryReadObjectField("Callbacks", out ClrObject node))
            {
                continue;
            }

            while (node.IsValid && !node.IsNull && seen.Add(node.Address) && seen.Count < MaxCallbacks)
            {
                if (node.TryReadObjectField("Callback", out ClrObject callback) && callback.IsValid && node.TryReadObjectField("CallbackState", out ClrObject state))
                {
                    if (state.IsValid && state.Type is { } type && ClrMapping.IsOrDerivesFrom(type, "System.Threading.CancellationTokenSource"))
                    {
                        if (seen.Add(state.Address))
                        {
                            sources.Enqueue((state, true));
                        }
                    }
                    else if (state.IsValid && state.IsDelegate)
                    {
                        // Register(Action) passes the delegate as the state of a callback of .NET's own.
                        yield return (state, default, current.Linked);
                    }
                    else
                    {
                        yield return (callback, state, current.Linked);
                    }
                }

                node = node.TryReadObjectField("Next", out ClrObject next) ? next : default;
            }
        }
    }
}
