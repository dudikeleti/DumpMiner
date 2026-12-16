// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Diagnostics.NETCore.Client;

namespace DumpMiner.Tests.Desktop;

/// <summary>
/// Says where a <c>dumpminer</c> process that stopped answering is stuck: dumps it and the processes it started, such
/// as its analysis engines, and lists their threads with <c>dumpminer threads</c>. A hang that a test meets once in
/// many runs is then explained by the test's own output. Each process gets <see cref="TimeLimit"/> to be dumped and
/// read, since the dump can hang too, and a description that never ends would turn a failing test into a job that runs
/// out of time with no output.
/// </summary>
internal static class HungProcess
{
    internal static readonly TimeSpan TimeLimit = TimeSpan.FromMinutes(2);

    public static async Task<string> DescribeAsync(Process process)
    {
        var text = new StringBuilder();
        foreach (int id in (int[])[process.Id, .. await ChildrenAsync(process.Id)])
        {
            string dump = Path.Combine(Path.GetTempPath(), $"dumpminer-hung-{id.ToString(CultureInfo.InvariantCulture)}.dmp");
            using var timeout = new CancellationTokenSource(TimeLimit);
            try
            {
                if (await UndebuggableAsync(id, timeout.Token) is { } executable)
                {
                    text.AppendLine(CultureInfo.InvariantCulture, $"Process {id} could not be dumped: macOS lets createdump read a process only if its executable allows a debugger, with the com.apple.security.get-task-allow entitlement, and {executable} does not.");
                    continue;
                }

                // WaitAsync too: a dump the runtime's createdump never finishes must not hold the test past its limit,
                // whether or not the client stops waiting for the runtime's answer when asked.
                await new DiagnosticsClient(id).WriteDumpAsync(DumpType.Normal, dump, logDumpGeneration: false, timeout.Token).WaitAsync(timeout.Token);
                text.AppendLine(CultureInfo.InvariantCulture, $"Threads of process {id}:").AppendLine(await ThreadsAsync(dump, timeout.Token));
            }
            catch (Exception ex) when (ex is DiagnosticsClientException or IOException or UnauthorizedAccessException or TimeoutException)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"Process {id} could not be dumped: {ex.Message}");
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                // The runtime starts createdump as the process's own child, with the process's standard output: one that
                // never finishes would keep that output open, and whoever reads it waiting, after the process ended.
                foreach (int dumper in await ChildrenAsync(id, "createdump"))
                {
                    Stop(dumper);
                }

                text.AppendLine(CultureInfo.InvariantCulture, $"Process {id} could not be dumped and its threads listed within {TimeLimit.TotalMinutes} minutes.");
            }
            finally
            {
                File.Delete(dump);
            }
        }

        return text.ToString();
    }

    // Windows has no command that lists a process's children without WMI; there only the process itself is described.
    private static async Task<IEnumerable<int>> ChildrenAsync(int parent, string? name = null)
    {
        if (OperatingSystem.IsWindows())
        {
            return [];
        }

        string output;
        try
        {
            using var timeout = new CancellationTokenSource(TimeLimit);
            output = await RunAsync("pgrep", ["-P", parent.ToString(CultureInfo.InvariantCulture), .. name is null ? (string[])[] : ["-x", name]], timeout.Token);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            return [];
        }

        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => int.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out int id) ? id : 0)
            .Where(id => id != 0);
    }

    // On the macOS runners createdump and sample both waited without end for a process whose executable lacks the
    // entitlement, such as an apphost the SDK signs for a build, while a process the dotnet launcher started was dumped
    // in seconds. The executable of a process that cannot be dumped there, or null.
    private static async Task<string?> UndebuggableAsync(int id, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return null;
        }

        // The path of the executable itself: ps names only its first 16 characters, and a process started by name
        // from the PATH, as dotnet often is, has no path in its arguments.
        string? executable;
        try
        {
            using Process process = Process.GetProcessById(id);
            executable = process.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }

        if (executable is null)
        {
            return null;
        }

        string signature = await RunAsync("codesign", ["-d", "--entitlements", "-", executable], cancellationToken);
        return signature.Contains("com.apple.security.get-task-allow", StringComparison.Ordinal) ? null : executable;
    }

    private static void Stop(int id)
    {
        try
        {
            using Process process = Process.GetProcessById(id);
            process.Kill();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It ended on its own.
        }
    }

    private static Task<string> ThreadsAsync(string dump, CancellationToken cancellationToken) =>
        RunAsync(HostProcess.Executable, ["threads", dump, "--offline"], cancellationToken);

    private static async Task<string> RunAsync(string fileName, string[] arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(fileName) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        try
        {
            Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
            string output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return output + await error;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }
}
