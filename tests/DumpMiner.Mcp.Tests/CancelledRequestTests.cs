// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using DumpMiner.Mcp;

namespace DumpMiner.Tests.Mcp;

/// <summary>What the server writes when a client cancels a request that it is answering.</summary>
public sealed class CancelledRequestTests
{
    private const string Discover =
        """{"jsonrpc":"2.0","id":1,"method":"server/discover","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientInfo":{"name":"test","version":"1"},"io.modelcontextprotocol/clientCapabilities":{}}}}""";

    private const string Cancel = """{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":1}}""";

    private const string Initialize =
        """{"jsonrpc":"2.0","id":2,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""";

    // A client asks a server for its versions first, and gives up when a slow start leaves that without an answer: it cancels the
    // request and sends the older one. The server then reads all three at once.
    [Fact]
    public async Task An_answer_whose_request_is_cancelled_as_it_is_written_ends_its_line()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var input = new Pipe();
        var output = new Pipe();
        await using var cancelling = new CancelledWhileWriting(output.Writer.AsStream(), () => SendAsync(Cancel));
        Task server = DumpMinerMcpServer.RunAsync(input.Reader.AsStream(), cancelling, new McpServerSettings { Engine = DumpMinerProcess.Engine(), Log = static _ => { } }, cancellationToken);
        using var answers = new StreamReader(output.Reader.AsStream(), Encoding.UTF8);

        await SendAsync(Discover);
        await cancelling.Cancelled.WaitAsync(cancellationToken);
        await SendAsync(Initialize);
        List<int> answered = [];
        while (!answered.Contains(2))
        {
            string line = Assert.IsType<string>(await answers.ReadLineAsync(cancellationToken));
            answered.Add(JsonElement.Parse(line).GetProperty("id").GetInt32());
        }

        Assert.Equal([1, 2], answered);
        await input.Writer.CompleteAsync();
        await server;

        async Task SendAsync(string message) => await input.Writer.WriteAsync(Encoding.UTF8.GetBytes(message + "\n"), cancellationToken);
    }

    // Cancels the request as the first write is under way, and goes on once the server heard of it, or has had the time to.
    private sealed class CancelledWhileWriting(Stream output, Func<Task> cancel) : MemoryStream
    {
        private readonly TaskCompletionSource _cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Cancelled => _cancelled.Task;

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await output.WriteAsync(buffer, CancellationToken.None);
            if (!_cancelled.Task.IsCompleted)
            {
                await cancel();
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                _cancelled.SetResult();
            }

            cancellationToken.ThrowIfCancellationRequested();
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => output.FlushAsync(cancellationToken);
    }
}
