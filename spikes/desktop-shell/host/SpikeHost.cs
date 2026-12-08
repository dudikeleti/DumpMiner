using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DumpMiner.ShellSpike;

/// <summary>
/// The page's commands, the same in every .NET shell: each shell only carries the request text
/// from its web view to <see cref="Reply"/> and the reply text back.
/// </summary>
internal sealed class SpikeHost(string shell)
{
    private readonly SpikeMetrics _metrics = new(shell);

    /// <summary>Serves one request <c>{id, command, args}</c> and returns the reply <c>{id, result}</c> or <c>{id, error}</c>.</summary>
    public string Reply(string requestText)
    {
        var request = JsonNode.Parse(requestText)!.AsObject();
        var id = request["id"]!.GetValue<int>();
        JsonObject reply;
        try
        {
            reply = new JsonObject { ["id"] = id, ["result"] = Handle(request["command"]!.GetValue<string>(), request["args"]?.AsObject()) };
        }
        catch (Exception exception)
        {
            reply = new JsonObject { ["id"] = id, ["error"] = exception.Message };
        }
        return reply.ToJsonString();
    }

    private JsonNode? Handle(string command, JsonObject? args)
    {
        switch (command)
        {
            case "ready":
                _metrics.Mark("readyEpochMs", SpikeMetrics.Now());
                _metrics.Mark("userAgent", args?["userAgent"]?.GetValue<string>());
                return null;
            case "run_engine":
                var result = Engine.Run();
                _metrics.Mark("engineMs", result["durationMs"]!.DeepClone());
                return result;
            case "rendered":
                _metrics.Mark("renderedEpochMs", SpikeMetrics.Now());
                _metrics.Write("rendered");
                return SpikeMetrics.SettleMilliseconds;
            case "payload":
                return new string('x', args!["bytes"]!.GetValue<int>());
            case "mark":
                _metrics.Mark(args!["name"]!.GetValue<string>(), args["value"]?.DeepClone());
                return null;
            case "fail":
                _metrics.Mark("error", args?["message"]?.GetValue<string>());
                _metrics.Write("failed");
                return null;
            case "done":
                _metrics.Write("done");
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

    /// <summary>Writes an unhandled exception beside $DM_SPIKE_METRICS, since a windowed app has no console to show it.</summary>
    public static void ReportCrashes() => AppDomain.CurrentDomain.UnhandledException += (_, crash) =>
    {
        var path = Environment.GetEnvironmentVariable("DM_SPIKE_METRICS");
        if (!string.IsNullOrEmpty(path))
        {
            File.WriteAllText(path + ".crash", crash.ExceptionObject.ToString());
        }
    };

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
