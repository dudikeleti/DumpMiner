using Photino.NET;
using Velopack;

namespace DumpMiner.ShellSpike;

/// <summary>
/// Photino host for the shell spike: shows web/index.html and passes the page's requests to
/// <see cref="SpikeHost"/> over Photino's string message channel.
/// </summary>
internal static class Program
{
    private static readonly SpikeHost Host = new("photino");

    [STAThread]
    private static void Main()
    {
        // Handles Velopack's install, update and uninstall hooks, then returns for a normal start.
        VelopackApp.Build().Run();
        SpikeMetrics.ReportCrashes();

        var page = Path.Combine(AppContext.BaseDirectory, "web", "index.html");
        var window = new PhotinoWindow()
            // Photino logs every call and message by default, which would distort the transfer timings.
            .SetLogVerbosity(0)
            .SetTitle("DumpMiner shell spike (Photino)")
            .SetUseOsDefaultSize(false)
            .SetSize(1280, 800)
            .Center()
            .RegisterWebMessageReceivedHandler(OnMessage)
            .Load(page);
        window.WaitForClose();
    }

    private static void OnMessage(object? sender, string text)
    {
        var window = (PhotinoWindow)sender!;
        // Off the UI thread, so the engine and large replies do not block the window.
        _ = Task.Run(() => window.SendWebMessage(Host.Reply(text)));
    }
}
