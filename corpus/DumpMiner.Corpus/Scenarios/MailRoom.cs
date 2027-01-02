// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Mail;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DumpMiner.Corpus.Scenarios.MailRoom;

/// <summary>The letters that requests leave for <see cref="LetterWorker"/>.</summary>
internal sealed class LetterQueue
{
    private readonly Channel<string> _letters = Channel.CreateBounded<string>(new BoundedChannelOptions(10) { SingleReader = true });

    public ValueTask PostAsync(string address, CancellationToken cancellationToken) => _letters.Writer.WriteAsync(address, cancellationToken);

    public IAsyncEnumerable<string> ReadAllAsync(CancellationToken cancellationToken) => _letters.Reader.ReadAllAsync(cancellationToken);
}

/// <summary>
/// The defect: it sends the letters in the background, and an address that is none ends it. The host's log has a line on it,
/// and the host goes on, as its options say.
/// </summary>
internal sealed class LetterWorker(LetterQueue queue) : BackgroundService
{
    private int _sent;

    public int Sent => Volatile.Read(ref _sent);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (string address in queue.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            await SendAsync(new MailAddress(address), stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task SendAsync(MailAddress address, CancellationToken stoppingToken)
    {
        await Task.Delay(1, stoppingToken).ConfigureAwait(false);
        Interlocked.Add(ref _sent, address.Host.Length > 0 ? 1 : 0);
    }
}

/// <summary>The labels that requests leave for <see cref="LabelWorker"/>.</summary>
internal sealed class LabelQueue
{
    private readonly Channel<int> _labels = Channel.CreateBounded<int>(5);

    public ValueTask PrintAsync(int label, CancellationToken cancellationToken) => _labels.Writer.WriteAsync(label, cancellationToken);

    public ValueTask<int> NextAsync(CancellationToken cancellationToken) => _labels.Reader.ReadAsync(cancellationToken);
}

/// <summary>It prints labels in the background, each for an hour, and does read the next one then.</summary>
internal sealed class LabelWorker(LabelQueue queue) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            int label = await queue.NextAsync(stoppingToken).ConfigureAwait(false);
            await PrintAsync(label, stoppingToken).ConfigureAwait(false);
        }
    }

    private static async Task PrintAsync(int label, CancellationToken stoppingToken) =>
        await Task.Delay(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(label), stoppingToken).ConfigureAwait(false);
}

/// <summary>A mail room, a minimal API on Kestrel with two background services.</summary>
internal static class MailRoomApp
{
    private static int s_asked;

    /// <summary>How many requests it got.</summary>
    public static int Asked => Volatile.Read(ref s_asked);

    /// <summary>Starts it, on a thread of its own, and says where it takes requests.</summary>
    public static (Uri Address, LetterWorker Letters) Start()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });

        // The scenario's standard output is the generator's channel.
        builder.Logging.Services.RemoveAll<ILoggerProvider>();
        builder.WebHost.UseKestrel(static kestrel => kestrel.Listen(IPAddress.Loopback, 0, static listen => listen.Protocols = HttpProtocols.Http1));
        builder.Services.Configure<HostOptions>(static options => options.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore);
        builder.Services.AddSingleton<LetterQueue>().AddHostedService<LetterWorker>();
        builder.Services.AddSingleton<LabelQueue>().AddHostedService<LabelWorker>();

        WebApplication app = builder.Build();
        app.MapPost("/letters", PostLetterAsync);
        app.MapPost("/labels/{id:int}", PrintLabelAsync);

        var started = new ManualResetEventSlim();
        app.Lifetime.ApplicationStarted.Register(started.Set);
        ScenarioContext.StartThread("MailRoom", app.Run);
        if (!started.Wait(TimeSpan.FromSeconds(100)))
        {
            throw new TimeoutException("The mail room did not start within 100 s.");
        }

        string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return (new Uri(address + "/"), app.Services.GetServices<IHostedService>().OfType<LetterWorker>().Single());
    }

    private static async Task<IResult> PostLetterAsync(string to, LetterQueue queue, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref s_asked);
        await queue.PostAsync(to, cancellationToken).ConfigureAwait(false);
        return Results.Accepted();
    }

    private static async Task<IResult> PrintLabelAsync(int id, LabelQueue queue, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref s_asked);
        await queue.PrintAsync(id, cancellationToken).ConfigureAwait(false);
        return Results.Accepted();
    }
}
