using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Simple;
using Avalonia.Threading;
using Velopack;

namespace DumpMiner.ShellSpike;

/// <summary>
/// Avalonia host for the shell spike: shows web/index.html in Avalonia's NativeWebView and passes
/// the page's requests to <see cref="SpikeHost"/>.
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Handles Velopack's install, update and uninstall hooks, then returns for a normal start.
        VelopackApp.Build().Run();
        SpikeMetrics.ReportCrashes();
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}

internal sealed class App : Application
{
    public override void Initialize() => Styles.Add(new SimpleTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new ShellWindow();
        }
        base.OnFrameworkInitializationCompleted();
    }
}

internal sealed class ShellWindow : Window
{
    private readonly SpikeHost _host = new("avalonia");
    private readonly NativeWebView _view = new();

    public ShellWindow()
    {
        Title = "DumpMiner shell spike (Avalonia)";
        Width = 1280;
        Height = 800;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _view.WebMessageReceived += OnMessage;
        _view.Source = new Uri(Path.Combine(AppContext.BaseDirectory, "web", "index.html"));
        Content = _view;
    }

    private void OnMessage(object? sender, WebMessageReceivedEventArgs message)
    {
        var request = message.Body;
        // Off the UI thread, so the engine does not block the window; the reply is a JSON object,
        // which is also a JavaScript expression.
        _ = Task.Run(async () =>
        {
            var reply = _host.Reply(request!);
            await Dispatcher.UIThread.InvokeAsync(() => _view.InvokeScript($"window.__shellReceive({reply})"));
        });
    }
}
