// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Reads the service providers of <c>Microsoft.Extensions.DependencyInjection</c>, the container of ASP.NET Core and of
/// the generic host. A provider keeps each singleton in the call site that made it, and the instance registered as one
/// in its own call site; its root scope keeps every scoped service that was resolved from the provider itself instead of
/// from a scope, and every disposable service it made. All of them live until the provider is disposed: in an app, for
/// as long as the app runs.
/// </summary>
internal static class ClrServiceScopes
{
    public const string ScopeType = "Microsoft.Extensions.DependencyInjection.ServiceLookup.ServiceProviderEngineScope";

    /// <summary>The base type of the provider's recipes for making a service, which keep the singletons they made.</summary>
    public const string CallSiteType = "Microsoft.Extensions.DependencyInjection.ServiceLookup.ServiceCallSite";

    // Items read from one scope's list of disposables at most, so a damaged count cannot make the read endless.
    private const int MaxItems = 1_000_000;

    /// <summary>
    /// The addresses of the services that live as long as their provider: the singletons that call sites keep, the
    /// services that root scopes resolved, and the disposable services they made, which they dispose only with the provider.
    /// </summary>
    public static HashSet<ulong> RootServices(IEnumerable<ClrObject> scopes, IEnumerable<ClrObject> callSites)
    {
        HashSet<ulong> services = [];
        foreach (ClrObject callSite in callSites)
        {
            // A call site cached at the root keeps what it made in Value; a constant one, an instance registered as a
            // singleton, in DefaultValue.
            if (ReadReference(callSite, "Value") is { } singleton)
            {
                services.Add(singleton.Address);
            }

            if (ReadReference(callSite, "DefaultValue") is { } instance)
            {
                services.Add(instance.Address);
            }
        }

        foreach (ClrObject scope in scopes)
        {
            if (!IsRoot(scope))
            {
                continue;
            }

            if (ReadReference(scope, "ResolvedServices") is { } resolved
                && ClrCollections.Layout(resolved.Type!) is { Kind: CollectionKind.Dictionary } layout
                && layout.Storage.ReadObject(resolved.Address, interior: false) is { IsValid: true, IsArray: true } entries)
            {
                ClrArray array = entries.AsArray();
                for (int i = 0; i < array.Length; i++)
                {
                    if (array.ObjectIn(i, "value") is { IsValid: true } service)
                    {
                        services.Add(service.Address);
                    }
                }
            }

            if (ReadReference(scope, "_disposables") is { } disposables
                && disposables.TryReadField("_size", out int size)
                && disposables.TryReadObjectField("_items", out ClrObject items)
                && ClrCollections.Elements(items, Math.Min(size, MaxItems)) is { } elements)
            {
                foreach (ClrObject service in elements)
                {
                    services.Add(service.Address);
                }
            }
        }

        return services;
    }

    /// <summary>Whether a scope is its provider's root scope, which lives as long as the provider.</summary>
    public static bool IsRoot(ClrObject scope) =>
        scope.TryReadField("<IsRootScope>k__BackingField", out bool root) ? root
        : scope.TryReadField("IsRootScope", out root) && root;

    // A property's backing field, or a field of that name.
    private static ClrObject? ReadReference(ClrObject obj, string name) =>
        (obj.TryReadObjectField($"<{name}>k__BackingField", out ClrObject value) || obj.TryReadObjectField(name, out value)) && value is { IsValid: true, Type: not null }
            ? value
            : null;
}
