using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Photino.NET;
using Velopack;

namespace DumpMiner.ShellSpike;

/// <summary>
/// Photino host for the shell spike: shows web/index.html, runs the engine as a child process
/// when the page asks, and writes the timings the page reports to $DM_SPIKE_METRICS.
/// </summary>
internal static class Program
{
    private static readonly SpikeMetrics Metrics = new("photino");

    [STAThread]
    private static void Main()
    {
        // Handles Velopack's install, update and uninstall hooks, then returns for a normal start.
        VelopackApp.Build().Run();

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
        var request = JsonNode.Parse(text)!.AsObject();
        var id = request["id"]!.GetValue<int>();
        var command = request["command"]!.GetValue<string>();
        var args = request["args"]?.AsObject();

        // Off the UI thread, so the engine and large replies do not block the window.
        _ = Task.Run(() =>
        {
            JsonObject reply;
            try
            {
                reply = new JsonObject { ["id"] = id, ["result"] = Handle(command, args) };
            }
            catch (Exception exception)
            {
                reply = new JsonObject { ["id"] = id, ["error"] = exception.Message };
            }
            window.SendWebMessage(reply.ToJsonString());
        });
    }

    private static JsonNode? Handle(string command, JsonObject? args)
    {
        switch (command)
        {
            case "ready":
                Metrics.Mark("readyEpochMs", SpikeMetrics.Now());
                Metrics.Mark("userAgent", args?["userAgent"]?.GetValue<string>());
                return null;
            case "run_engine":
                var result = Engine.Run();
                Metrics.Mark("engineMs", result["durationMs"]!.DeepClone());
                return result;
            case "rendered":
                Metrics.Mark("renderedEpochMs", SpikeMetrics.Now());
                Metrics.Write("rendered");
                return SpikeMetrics.SettleMilliseconds;
            case "payload":
                return new string('x', args!["bytes"]!.GetValue<int>());
            case "mark":
                Metrics.Mark(args!["name"]!.GetValue<string>(), args["value"]?.DeepClone());
                return null;
            case "fail":
                Metrics.Mark("error", args?["message"]?.GetValue<string>());
                Metrics.Write("failed");
                return null;
            case "done":
                Metrics.Write("done");
                return null;
            default:
                throw new InvalidOperationException($"Unknown command '{command}'.");
        }
    }
}

/// <summary>Runs the engine that ships next to the shell, once, and returns its output.</summary>
internal static class Engine
{
    public static JsonObject Run()
    {
        var name = OperatingSystem.IsWindows() ? "dumpminer.exe" : "dumpminer";
        var dump = Environment.GetEnvironmentVariable("DM_SPIKE_DUMP");
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, name))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in string.IsNullOrEmpty(dump) ? ["rules", "--json"] : (string[])["analyze", dump, "--json", "--offline"])
        {
            start.ArgumentList.Add(argument);
        }

        var stopwatch = Stopwatch.StartNew();
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        _ = error.Result;
        return new JsonObject
        {
            ["exitCode"] = process.ExitCode,
            ["durationMs"] = stopwatch.Elapsed.TotalMilliseconds,
            ["stdout"] = output,
        };
    }
}

/// <summary>Timings and facts collected during one run, written as JSON after the first render and when the page is done.</summary>
internal sealed class SpikeMetrics(string shell)
{
    private readonly Lock _gate = new();
    private readonly JsonObject _values = new() { ["shell"] = shell };

    public static double Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>How long the page stays idle after rendering, from $DM_SPIKE_SETTLE_MS.</summary>
    public static int SettleMilliseconds =>
        int.TryParse(Environment.GetEnvironmentVariable("DM_SPIKE_SETTLE_MS"), out var value) ? value : 0;

    public void Mark(string name, JsonNode? value)
    {
        lock (_gate)
        {
            _values[name] = value;
        }
    }

    public void Write(string phase)
    {
        var path = Environment.GetEnvironmentVariable("DM_SPIKE_METRICS");
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        lock (_gate)
        {
            _values["phase"] = phase;
            // Written beside the target and moved over it, so a reader never sees half a file.
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, _values.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, overwrite: true);
        }
    }
}
