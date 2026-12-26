// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DumpMiner.Corpus.Scenarios.TicketOffice;

/// <summary>Waits until an application has started.</summary>
internal static class ApplicationStart
{
    public static async Task WhenStartedAsync(IHostApplicationLifetime lifetime, CancellationToken cancellationToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using CancellationTokenRegistration onStarted = lifetime.ApplicationStarted.Register(static state => ((TaskCompletionSource)state!).TrySetResult(), started);
        await using CancellationTokenRegistration onStopped = cancellationToken.Register(() => started.TrySetCanceled(cancellationToken));
        await started.Task.ConfigureAwait(false);
    }
}

/// <summary>Asks the site for its seat map once it serves requests, but in the start that has to end first.</summary>
internal sealed class SeatMapWarmUp(IHostApplicationLifetime lifetime) : IHostedService
{
    public int Warmed { get; private set; }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await ApplicationStart.WhenStartedAsync(lifetime, cancellationToken);
        Warmed++;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Waits for the start as long as a delay without an end does, which the token of the start ends.</summary>
internal sealed class PosterCache(IHostApplicationLifetime lifetime) : IHostedService
{
    public int Posters { get; private set; }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, lifetime.ApplicationStarted);
        }
        catch (OperationCanceledException)
        {
            Posters = 12;
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Keeps the signal of the start in a field, which a method of its own sets.</summary>
internal sealed class DoorScanner : IHostedService
{
    private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public DoorScanner(IHostApplicationLifetime lifetime) => lifetime.ApplicationStarted.Register(OnStarted);

    public int Scanned { get; private set; }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _open.Task;
        Scanned = 0;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private void OnStarted() => Open();

    private void Open() => _open.TrySetResult();
}

/// <summary>Waits for the start or for the end of the start, whichever comes first.</summary>
internal sealed class PriceBoard(IHostApplicationLifetime lifetime) : IHostedService
{
    public bool Shown { get; private set; }

    public async Task StartAsync(CancellationToken cancellationToken) => Shown = await HasStartedAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task<bool> HasStartedAsync(CancellationToken cancellationToken)
    {
        var started = new TaskCompletionSource();
        var stopped = new TaskCompletionSource();
        using CancellationTokenRegistration onStarted = lifetime.ApplicationStarted.Register(() => started.SetResult());
        using CancellationTokenRegistration onStopped = cancellationToken.Register(() => stopped.SetResult());
        return await Task.WhenAny(started.Task, stopped.Task) == started.Task;
    }
}

/// <summary>
/// Waits for its tills, which take an hour to open, and says so once the application has started: the callback of the start
/// holds what the service waits for, and does not complete it.
/// </summary>
internal sealed class BoxOffice(IHostApplicationLifetime lifetime, TimeSpan tillsOpenIn) : IHostedService
{
    public string Status { get; private set; } = "closed";

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var tills = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        lifetime.ApplicationStarted.Register(() => Status = $"{(tills.Task.IsCompletedSuccessfully ? tills.Task.Result : 0)} tills are open");
        ScenarioContext.StartThread("Tills", () =>
        {
            Thread.Sleep(tillsOpenIn);
            tills.SetResult(4);
        });
        await tills.Task;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Waits for the start in its background work, which the host does not wait for.</summary>
internal sealed class NewsTicker(IHostApplicationLifetime lifetime) : BackgroundService
{
    public int Shown { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await ApplicationStart.WhenStartedAsync(lifetime, stoppingToken);
        Shown++;
    }
}

/// <summary>Starts once another application, whose tickets it sells, has started.</summary>
internal sealed class MobileShop(IHostApplicationLifetime ofBoxOffice) : IHostedService
{
    public bool Open { get; private set; }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await ApplicationStart.WhenStartedAsync(ofBoxOffice, cancellationToken);
        Open = true;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>The applications of a ticket office, each in a host of its own.</summary>
internal static class Applications
{
    /// <summary>The site: both of its services start at once, and each waits for the start.</summary>
    public static IHost Site() => Build(static services =>
    {
        services.Configure<HostOptions>(static o => o.ServicesStartConcurrently = true);
        services.AddHostedService<SeatMapWarmUp>();
        services.AddHostedService<PosterCache>();
    });

    public static IHost Doors() => Build(static services => services.AddHostedService<DoorScanner>());

    public static IHost Prices() => Build(static services => services.AddHostedService<PriceBoard>());

    /// <summary>The box office, which starts slowly.</summary>
    public static IHost BoxOffice(TimeSpan tillsOpenIn) => Build(services =>
    {
        services.AddHostedService<NewsTicker>();
        services.AddHostedService(p => new BoxOffice(p.GetRequiredService<IHostApplicationLifetime>(), tillsOpenIn));
    });

    public static IHost Mobile(IHost boxOffice) => Build(services =>
        services.AddHostedService(_ => new MobileShop(boxOffice.Services.GetRequiredService<IHostApplicationLifetime>())));

    private static IHost Build(Action<IServiceCollection> add)
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        add(builder.Services);
        return builder.Build();
    }
}
