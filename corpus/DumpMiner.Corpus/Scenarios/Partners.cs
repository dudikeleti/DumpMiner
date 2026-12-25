// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;

namespace DumpMiner.Corpus.Scenarios.Partners;

/// <summary>Whom a request goes to. Two that say the same are not equal, which is the defect when one is a key.</summary>
internal sealed class Partner(string name, Uri address)
{
    public string Name { get; } = name;

    public Uri Address { get; } = address;
}

/// <summary>The clients of partners, each made once and used again, as its author means it.</summary>
internal static class PartnerClients
{
    /// <summary>The key never matches an earlier one, so each request makes a client.</summary>
    public static readonly ConcurrentDictionary<Partner, HttpClient> ByPartner = [];

    /// <summary>One client for each name.</summary>
    public static readonly ConcurrentDictionary<string, HttpClient> ByName = [];

    public static Task<string> GetOrdersAsync(string name, Uri address) =>
        ByPartner.GetOrAdd(new Partner(name, address), static partner => Create(partner.Address)).GetStringAsync(new Uri("orders", UriKind.Relative));

    public static Task<string> GetInvoicesAsync(string name, Uri address) =>
        ByName.GetOrAdd(name, static (_, address) => Create(address), address).GetStringAsync(new Uri("invoices", UriKind.Relative));

    private static HttpClient Create(Uri address) => new(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = address };
}
