// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Http.Headers;

namespace DumpMiner.Tests.TestSupport;

/// <summary>
/// An in-memory symbol server. Answers with the configured file for a path, 404 otherwise, and records every request.
/// A file served with <see cref="ServeRanges"/> also answers range requests with the part asked for, as a server that
/// keeps its files in cloud storage does.
/// </summary>
internal sealed class FakeSymbolServer : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> _responses = new(StringComparer.Ordinal);

    // What CutAnswer cuts, so that cutting another answer replaces the last cut.
    private readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> _uncut = new(StringComparer.Ordinal);

    public List<Uri> Requests { get; } = [];

    public List<RangeHeaderValue?> Ranges { get; } = [];

    public void Serve(Uri uri, byte[] content) => _responses[uri.AbsoluteUri] = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };

    public void ServeRanges(Uri uri, byte[] content) => _responses[uri.AbsoluteUri] = request =>
    {
        if (request.Headers.Range?.Ranges.Single() is not { From: { } from, To: { } to })
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
        }

        int end = (int)Math.Min(to, content.Length - 1);
        var part = new ByteArrayContent(content[(int)from..(end + 1)]);
        part.Headers.ContentRange = new ContentRangeHeaderValue(from, end, content.Length);
        return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = part };
    };

    public void Answer(Uri uri, HttpStatusCode status) => _responses[uri.AbsoluteUri] = _ => new HttpResponseMessage(status);

    public void Respond(Uri uri, Func<HttpResponseMessage> respond) => _responses[uri.AbsoluteUri] = _ => respond();

    public void Fail(Uri uri, Exception exception) => _responses[uri.AbsoluteUri] = _ => throw exception;

    /// <summary>Cuts the connection halfway the answer to request <paramref name="number"/> for <paramref name="uri"/>, which counts from 1; 0 cuts none.</summary>
    public void CutAnswer(Uri uri, int number)
    {
        int asked = 0;
        var respond = _uncut.TryGetValue(uri.AbsoluteUri, out var kept) ? kept : _uncut[uri.AbsoluteUri] = _responses[uri.AbsoluteUri];
        _responses[uri.AbsoluteUri] = request =>
        {
            HttpResponseMessage response = respond(request);
            if (++asked != number)
            {
                return response;
            }

            byte[] body = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            var cut = new StreamContent(new CutStream(body[..(body.Length / 2)]));
            cut.Headers.ContentRange = response.Content.Headers.ContentRange;
            response.Content = cut;
            return response;
        };
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Uri uri = request.RequestUri!;
        Requests.Add(uri);
        Ranges.Add(request.Headers.Range);
        return _responses.TryGetValue(uri.AbsoluteUri, out var respond) ? respond(request) : new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(Send(request, cancellationToken));
}
