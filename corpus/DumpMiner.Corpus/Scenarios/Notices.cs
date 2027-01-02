// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace DumpMiner.Corpus.Scenarios.Notices;

/// <summary>A message to a customer, which it sends itself.</summary>
internal sealed class Notice(int customer) : IDisposable
{
    // The defect: a client, with a handler and a connection of its own, for each notice.
    private readonly HttpClient _http = new();

    /// <summary>What was sent today, for the report in the evening.</summary>
    public static List<Notice> Sent { get; } = [];

    public int Customer { get; } = customer;

    public async Task SendAsync(Uri service)
    {
        await _http.GetStringAsync(new Uri(service, string.Create(CultureInfo.InvariantCulture, $"notices/{Customer}"))).ConfigureAwait(false);
        lock (Sent)
        {
            Sent.Add(this);
        }
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>A shop's line to the head office, which it asks for new prices all day.</summary>
internal sealed class ShopLine(int shop) : IDisposable
{
    private readonly HttpClient _http = new();

    public static List<ShopLine> Open { get; } = [];

    public int Shop { get; } = shop;

    public Task AskAsync(Uri office) => _http.GetStringAsync(new Uri(office, string.Create(CultureInfo.InvariantCulture, $"prices/{Shop}")));

    public void Dispose() => _http.Dispose();
}
