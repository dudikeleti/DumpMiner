// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>The memory in which a runtime keeps its types and methods.</summary>
internal static class LoaderHeaps
{
    /// <summary>The heaps of every domain, and those that each collectible assembly has of its own.</summary>
    public static IEnumerable<ClrNativeHeapInfo> Of(ClrRuntime runtime)
    {
        HashSet<ulong> domains = [.. Domains(runtime).Select(static d => d.LoaderAllocator)];
        return OfDomains(runtime).Concat(runtime.EnumerateModules()
            .Where(m => m.LoaderAllocator != 0 && !domains.Contains(m.LoaderAllocator))
            .DistinctBy(static m => m.LoaderAllocator)
            .SelectMany(static m => m.EnumerateLoaderAllocatorHeaps()));
    }

    /// <summary>The heaps of the domains.</summary>
    public static IEnumerable<ClrNativeHeapInfo> OfDomains(ClrRuntime runtime) => Domains(runtime).SelectMany(static d => d.EnumerateLoaderAllocatorHeaps());

    private static IEnumerable<ClrAppDomain> Domains(ClrRuntime runtime) =>
        runtime.AppDomains.Append(runtime.SystemDomain).Append(runtime.SharedDomain).OfType<ClrAppDomain>().DistinctBy(static d => d.Address);
}
