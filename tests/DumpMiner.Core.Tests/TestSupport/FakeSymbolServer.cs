// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Net;

namespace DumpMiner.Tests.TestSupport;

/// <summary>
/// An in-memory symbol server. Answers with the configured file for a path, 404 otherwise, and records every request.
/// </summary>
internal sealed class FakeSymbolServer : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpResponseMessage>> _responses = new(StringComparer.Ordinal);

    public List<Uri> Requests { get; } = [];

    public void Serve(Uri uri, byte[] content) => _responses[uri.AbsoluteUri] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };

    public void Answer(Uri uri, HttpStatusCode status) => _responses[uri.AbsoluteUri] = () => new HttpResponseMessage(status);

    public void Respond(Uri uri, Func<HttpResponseMessage> respond) => _responses[uri.AbsoluteUri] = respond;

    public void Fail(Uri uri, Exception exception) => _responses[uri.AbsoluteUri] = () => throw exception;

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Uri uri = request.RequestUri!;
        Requests.Add(uri);
        return _responses.TryGetValue(uri.AbsoluteUri, out var respond) ? respond() : new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(Send(request, cancellationToken));
}
