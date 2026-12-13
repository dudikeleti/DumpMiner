// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Engine;

namespace DumpMiner.Reproduce;

/// <summary>
/// Runs a process apart from the machine: on Linux in an unprivileged user namespace with its own network (none),
/// mounts (every one read-only but a work folder), process IDs, IPC and host name, with only the environment the .NET
/// runtime needs. Code from a dump runs only in a sandbox; where none can be made, it does not run.
/// </summary>
internal sealed class Sandbox
{
    /// <summary>The managed heap a sandboxed process may use.</summary>
    internal const long HeapLimitBytes = 2L << 30;

    // Mounts the work folder on itself so that it stays writable, makes every other mount read-only, keeping the flags
    // a user namespace may not drop, and runs the command in the work folder. A mount that another one hides, such as
    // the host's /proc/sys/fs/binfmt_misc under the new /proc, cannot be remounted and is reached by no path: its path
    // opens on another mount (the mnt_id of the open file), so it is passed over. Any other mount that stays writable
    // stops the script.
    private const string Script = """
        set -eu
        work=$1
        shift
        mount --bind "$work" "$work"
        while read -r id _ _ _ point options _; do
          point=$(printf '%b' "$point")
          [ "$point" = "$work" ] && continue
          keep=ro
          for o in $(echo "$options" | tr ',' ' '); do
            case $o in nosuid|nodev|noexec|noatime|nodiratime|relatime|strictatime) keep="$keep,$o";; esac
          done
          if ! mount -o "remount,bind,$keep" "$point" 2>/dev/null; then
            at=$( (exec 3<"$point" && sed -n 's/^mnt_id:[[:space:]]*//p' /proc/self/fdinfo/3) 2>/dev/null || true)
            [ -n "$at" ] && [ "$at" != "$id" ] && continue
            echo "DumpMiner sandbox: $point could not be made read-only." >&2
            exit 97
          fi
        done < /proc/self/mountinfo
        cd "$work"
        exec "$@"
        """;

    private static readonly string[] Namespaces =
        ["--user", "--map-root-user", "--net", "--mount", "--pid", "--fork", "--kill-child", "--mount-proc", "--ipc", "--uts", "--propagation", "private"];

    private const string SearchPath = "/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin";
    private const int MaxOutputChars = 4096;

    private static readonly Lazy<Sandbox> Current = new(Make, LazyThreadSafetyMode.ExecutionAndPublication);

    private Sandbox(string? unavailable) => Unavailable = unavailable;

    /// <summary>Why no sandbox can be made on this machine; null when one can.</summary>
    public string? Unavailable { get; }

    /// <summary>The sandbox of this machine, tried once.</summary>
    public static Sandbox Instance => Current.Value;

    /// <summary>Describes the sandbox for a report.</summary>
    public SandboxInfo Describe(TimeSpan timeLimit) => new()
    {
        Kind = Unavailable is null ? SandboxKind.LinuxNamespaces : null,
        Unavailable = Unavailable,
        Network = false,
        FileWrites = false,
        OtherProcesses = false,
        RealClock = true,
        TimeLimitSeconds = (int)timeLimit.TotalSeconds,
        HeapLimitBytes = HeapLimitBytes,
    };

    private static Sandbox Make()
    {
        if (!OperatingSystem.IsLinux())
        {
            return new Sandbox("This version makes a sandbox on Linux only, so code from the dump is not run on this operating system.");
        }

        string work = Directory.CreateTempSubdirectory("dumpminer-sandbox-").FullName;
        try
        {
            (int exitCode, string output) = Start(new EngineLaunch("/bin/sh", ["-c", "exit 0"]), [], work, TimeSpan.FromSeconds(30), CancellationToken.None);
            return exitCode == 0
                ? new Sandbox(null)
                : new Sandbox($"A Linux user namespace could not be made ({output.Trim()}). Some systems, such as Ubuntu from 23.10, restrict unprivileged user namespaces; allow them for this program, or run it where they are allowed.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            return new Sandbox($"The unshare command, which makes the sandbox, could not be run: {ex.Message}");
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    /// <summary>
    /// Runs <paramref name="launch"/> with <paramref name="arguments"/> in the sandbox, in <paramref name="workFolder"/>,
    /// the only folder it may write; ends it after <paramref name="timeLimit"/>.
    /// </summary>
    /// <returns>The exit code, or -1 when the process was ended; and the end of what it wrote to its error output.</returns>
    public (int ExitCode, string Output) Run(EngineLaunch launch, IReadOnlyList<string> arguments, string workFolder, TimeSpan timeLimit, CancellationToken cancellationToken)
    {
        if (Unavailable is not null)
        {
            throw new InvalidOperationException(Unavailable);
        }

        return Start(launch, arguments, workFolder, timeLimit, cancellationToken);
    }

    private static (int ExitCode, string Output) Start(EngineLaunch launch, IReadOnlyList<string> arguments, string workFolder, TimeSpan timeLimit, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("unshare")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            WorkingDirectory = workFolder,
        };
        foreach (string option in Namespaces)
        {
            start.ArgumentList.Add(option);
        }

        foreach (string part in (string[])["/bin/sh", "-c", Script, "sandbox", Path.GetFullPath(workFolder), launch.FileName, .. launch.Arguments, .. arguments])
        {
            start.ArgumentList.Add(part);
        }

        start.Environment.Clear();
        start.Environment["PATH"] = SearchPath;
        start.Environment["HOME"] = workFolder;
        start.Environment["TMPDIR"] = workFolder;
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        // No debugger, profiler or diagnostics port: nothing outside may attach to the code.
        start.Environment["DOTNET_EnableDiagnostics"] = "0";
        start.Environment["DOTNET_GCHeapHardLimit"] = HeapLimitBytes.ToString("x", System.Globalization.CultureInfo.InvariantCulture);
        foreach (string name in (string[])["DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_ROOT_ARM64"])
        {
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value)
            {
                start.Environment[name] = value;
            }
        }

        foreach ((string name, string? value) in launch.Environment)
        {
            if (value is null)
            {
                start.Environment.Remove(name);
            }
            else
            {
                start.Environment[name] = value;
            }
        }

        using var process = Process.Start(start) ?? throw new IOException("The sandbox process did not start.");
        process.StandardInput.Close();
        var output = new BoundedText(MaxOutputChars);
        process.OutputDataReceived += (_, e) => output.Add(e.Data);
        process.ErrorDataReceived += (_, e) => output.Add(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeLimit);
        try
        {
            process.WaitForExitAsync(limit.Token).GetAwaiter().GetResult();
            process.WaitForExit();
            return (process.ExitCode, output.ToString());
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            cancellationToken.ThrowIfCancellationRequested();
            return (-1, output.ToString());
        }
    }

    // The last lines a process wrote, up to a size.
    private sealed class BoundedText(int maxChars)
    {
        private readonly Lock _lock = new();
        private readonly StringBuilder _text = new();

        public void Add(string? line)
        {
            if (line is null)
            {
                return;
            }

            lock (_lock)
            {
                _text.AppendLine(line);
                if (_text.Length > maxChars)
                {
                    _text.Remove(0, _text.Length - maxChars);
                }
            }
        }

        public override string ToString()
        {
            lock (_lock)
            {
                return _text.ToString();
            }
        }
    }
}
