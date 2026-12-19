// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>The reader of an app's service container, on the corpus apps whose labelled field a service holds.</summary>
public sealed class AppServicesTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    /// <summary>
    /// The holder of the labelled field is a singleton: the storefront's page cache, which is not disposable, and the
    /// shop's export worker, which is. The container keeps both in the call sites that made them, whatever their root
    /// scope keeps.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_singleton_is_a_root_service_whether_or_not_it_is_disposable(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (!corpusCase.Facts.ContainsKey("alsoHeldBy"))
        {
            return;
        }

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
        ClrHeap heap = session.Runtime!.Heap;
        var instances = new HeapInstances(heap, cancellationToken);

        HashSet<ulong> singletons = ClrServiceScopes.RootServices([], instances.Of(InstanceKind.ServiceCallSite));

        var (holderType, _) = OpenDump.SplitMember(corpusCase.Facts["heldBy"]!.GetValue<string>());
        ClrObject holder = Assert.Single(heap.EnumerateObjects(), o => o.Type?.DisplayName == holderType);
        Assert.Contains(holder.Address, singletons);
        Assert.Equal(holderType == "DumpMiner.Corpus.Scenarios.Shop.OrderExportWorker", IsDisposable(holder.Type));
    }

    private static bool IsDisposable(ClrType? type) =>
        type is not null && (type.EnumerateInterfaces().Any(static i => i.Name == "System.IDisposable") || IsDisposable(type.BaseType));
}
