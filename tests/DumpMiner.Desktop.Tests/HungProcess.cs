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
/// many runs is then explained by the test's own output.
/// </summary>
internal static class HungProcess
{
    public static async Task<string> DescribeAsync(Process process)
    {
        var text = new StringBuilder();
        foreach (int id in (int[])[process.Id, .. await ChildrenAsync(process.Id)])
        {
            string dump = Path.Combine(Path.GetTempPath(), $"dumpminer-hung-{id.ToString(CultureInfo.InvariantCulture)}.dmp");
            try
            {
                await new DiagnosticsClient(id).WriteDumpAsync(DumpType.Normal, dump, logDumpGeneration: false, CancellationToken.None);
                text.AppendLine(CultureInfo.InvariantCulture, $"Threads of process {id}:").AppendLine(await ThreadsAsync(dump));
            }
            catch (Exception ex) when (ex is DiagnosticsClientException or IOException or UnauthorizedAccessException or TimeoutException)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"Process {id} could not be dumped: {ex.Message}");
            }
            finally
            {
                File.Delete(dump);
            }
        }

        return text.ToString();
    }

    // Windows has no command that lists a process's children without WMI; there only the process itself is described.
    private static async Task<IEnumerable<int>> ChildrenAsync(int parent)
    {
        if (OperatingSystem.IsWindows())
        {
            return [];
        }

        string output;
        try
        {
            output = await RunAsync("pgrep", ["-P", parent.ToString(CultureInfo.InvariantCulture)]);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return [];
        }

        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => int.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out int id) ? id : 0)
            .Where(id => id != 0);
    }

    private static Task<string> ThreadsAsync(string dump) => RunAsync(HostProcess.Executable, ["threads", dump, "--offline"]);

    private static async Task<string> RunAsync(string fileName, string[] arguments)
    {
        var start = new ProcessStartInfo(fileName) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        string output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return output + await error;
    }
}
