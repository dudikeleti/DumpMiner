// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.BoxOffice;
using static DumpMiner.Corpus.HeapQuestions;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Control case for the queries over a web server's requests: requests that the app has not answered, next to
/// connections whose requests it answered or did not get in full.
/// </summary>
internal sealed class RequestsInFlightScenario : Scenario
{
    private const int Http2Answered = 12;
    private const int Gone = 3;
    private const int Idle = 6;
    private const int Unsent = 3;

    // The clients of the process: their connections stay open until it ends.
    private static readonly List<object> s_clients = [];
    private static readonly List<Action> s_leaving = [];

    /// <summary>Kestrel's own names of a request's method, by the numbers it gives them.</summary>
    private enum KestrelMethod
    {
        Get = 0,
        Post = 3,
        Custom = 9,
    }

    public override string Name => "requests-in-flight";

    public override string Title => "Web requests at every stage (control)";

    public override string Description =>
        "The box office, a minimal API on Kestrel, has not answered 26 requests: for seats, over HTTP/1.1 and HTTP/2, to " +
        "purge a cache, to a path no route has, two orders whose clients sent half of them, and three streams of prices " +
        "that sent their first one. The clients of three of them are gone. Six connections had a request answered and " +
        "wait for another, three sent half of a request's headers, and the HTTP/2 connection keeps the streams of " +
        "answered requests to use again. The facts list queries with the answers the app worked out itself. Nothing is wrong.";

    public override bool HasAsyncMethods => true;

    public override string Problem => "none";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        BoxOfficeApp office = BoxOfficeApp.Start();
        for (int i = 0; i < Idle; i++)
        {
            Answered(Connect(office.Address, "GET /health HTTP/1.1\r\nHost: box\r\n\r\n"));
        }

        for (int i = 0; i < Unsent; i++)
        {
            Connect(office.Address, $"GET /events/{900 + i}/seats HTTP/1.1\r\nHost: box\r\nX-Half: ");
        }

        // A connection that is used again: Kestrel serves its second request with the object of the first.
        Socket reused = Connect(office.Address, "GET /health?first HTTP/1.1\r\nHost: box\r\n\r\n");
        Answered(reused);
        Send(reused, "GET /events/7/seats?row=3&seat=12 HTTP/1.1\r\nHost: box\r\n\r\n");
        for (int i = 0; i < 6; i++)
        {
            Connect(office.Address, $"GET /events/{i % 4}/seats HTTP/1.1\r\nHost: box\r\n\r\n");
        }

        for (int i = 0; i < 2; i++)
        {
            Connect(office.Address, "POST /orders HTTP/1.1\r\nHost: box\r\nContent-Length: 64\r\n\r\n{\"seat\":");
        }

        for (int i = 0; i < 3; i++)
        {
            Connect(office.Address, $"GET /events/{i}/prices HTTP/1.1\r\nHost: box\r\n\r\n");
        }

        for (int i = 0; i < 4; i++)
        {
            Connect(office.Address, $"GET /archive/{1990 + i} HTTP/1.1\r\nHost: box\r\n\r\n");
        }

        Connect(office.Address, "PURGE /cache HTTP/1.1\r\nHost: box\r\n\r\n");
        for (int i = 0; i < 2; i++)
        {
            Socket impatient = Connect(office.Address, $"GET /events/{60 + i}/seats HTTP/1.1\r\nHost: box\r\n\r\n");
            s_leaving.Add(() => impatient.Close(timeout: 0));
        }

        ServeOverHttp2(office);

        const int Answers = Idle + 1 + Http2Answered;
        const int InFlight = 26;
        ScenarioContext.WaitUntil(
            () => office.Answered == Answers && office.Serving.Length == InFlight && office.Serving.Count(static r => r.Streams) == 3,
            $"the box office answers {Answers} requests and serves {InFlight}");

        // Two clients drop their connection and one its HTTP/2 stream; the app goes on with what they asked.
        s_leaving.ForEach(static leave => leave());
        ScenarioContext.WaitUntil(() => office.Serving.Count(static r => r.ClientGone.IsCancellationRequested) == Gone, $"the box office learns that {Gone} clients are gone");
        ScenarioContext.WaitUntil(IsPoolIdle, "every request waits, and no thread still runs one");
        return new JsonObject
        {
            ["answered"] = Answers,
            ["idleConnections"] = Idle,
            ["halfSentRequests"] = Unsent,
            ["queries"] = Questions(office.Serving),
        };
    }

    private static bool IsPoolIdle()
    {
        ThreadPool.GetAvailableThreads(out int available, out _);
        ThreadPool.GetMaxThreads(out int most, out _);
        return ThreadPool.PendingWorkItemCount == 0 && available == most;
    }

    private static JsonArray Questions(ServedRequest[] serving)
    {
        var questions = new HeapQuestions();
        questions.List("ready-web-requests", Ready("web-requests"), serving,
            static r => [Method(r), r.Path, r.Query, r.Endpoint, r.ClientGone.IsCancellationRequested]);
        questions.Groups("ready-web-requests-by-endpoint", Ready("web-requests-by-endpoint"), serving, static r => [r.Endpoint]);
        questions.Groups("ready-web-requests-by-path", Ready("web-requests-by-endpoint", ("by", "_features.Collection.Path"), ("minCount", 2)), serving, static r => [r.Path], minCount: 2);
        questions.Groups("ready-web-requests-by-method", Ready("web-requests-by-endpoint", ("by", "_features.Collection.Method")), serving, static r => [Method(r)]);
        return questions.ToJson();

        static KestrelMethod Method(ServedRequest request) => request.Method switch
        {
            "GET" => KestrelMethod.Get,
            "POST" => KestrelMethod.Post,
            _ => KestrelMethod.Custom,
        };
    }

    // One connection: requests that are answered, then seven at once that are not, one of which its client gives up.
    private static void ServeOverHttp2(BoxOfficeApp office)
    {
        var client = new HttpClient { DefaultRequestVersion = HttpVersion.Version20, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact, Timeout = Timeout.InfiniteTimeSpan };
        Task.WaitAll([.. Enumerable.Range(0, Http2Answered).Select(_ => client.GetStringAsync(new Uri(office.Http2Address, "health")))]);
        s_clients.Add(client);
        s_clients.AddRange(Enumerable.Range(0, 6).Select(i => client.GetAsync(new Uri(office.Http2Address, string.Create(CultureInfo.InvariantCulture, $"events/{40 + (i % 2)}/seats")))));
        var givesUp = new CancellationTokenSource();
        s_clients.Add(client.GetAsync(new Uri(office.Http2Address, "events/62/seats"), givesUp.Token));
        s_leaving.Add(givesUp.Cancel);
    }

    private static Socket Connect(Uri address, string request)
    {
        var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        client.Connect(IPAddress.Loopback, address.Port);
        s_clients.Add(client);
        Send(client, request);
        return client;
    }

    private static void Send(Socket client, string request) => client.Send(Encoding.ASCII.GetBytes(request));

    // Reads one answer, which Kestrel sends in chunks: the last one is empty.
    private static void Answered(Socket client)
    {
        byte[] answer = new byte[4096];
        var text = new StringBuilder();
        while (!text.ToString().EndsWith("\r\n0\r\n\r\n", StringComparison.Ordinal))
        {
            int read = client.Receive(answer);
            if (read == 0)
            {
                throw new InvalidOperationException($"The box office closed the connection after: {text}");
            }

            text.Append(Encoding.ASCII.GetString(answer, 0, read));
        }
    }
}
