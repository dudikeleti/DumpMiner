// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Engine;

namespace DumpMiner.Reproduce;

/// <summary>
/// Runs a process apart from the machine: on Linux in an unprivileged user namespace with its own network (none),
/// mounts, process IDs, IPC and host name, with only the environment the .NET runtime needs and no capabilities. Its
/// file system is a new root that holds only the system's programs, libraries and settings, the .NET runtime, the
/// launched program's files and the folders given to read, all read-only, and a work folder, the only one it may
/// write. Code from a dump runs only in a sandbox; where none can be made, it does not run.
/// </summary>
internal sealed partial class Sandbox
{
    /// <summary>The managed heap a sandboxed process may use.</summary>
    internal const long HeapLimitBytes = 2L << 30;

    // The system folders the new root holds; anything given to read below them is there already.
    private static readonly string[] SystemFolders = ["/usr", "/bin", "/sbin", "/lib", "/lib32", "/lib64", "/libx32", "/etc", "/sys", "/proc", "/dev"];

    // Arguments: the work folder, the count of paths to read, those paths, then the command.
    // Mounts the work folder on itself so that it stays writable, then makes every other mount read-only, keeping the
    // flags a user namespace may not drop; copies of these mounts are read-only too. A mount that another one hides,
    // such as the host's /proc/sys/fs/binfmt_misc under the new /proc, cannot be remounted and is reached by no path:
    // its path opens on another mount (the mnt_id of the open file), so it is passed over. Any other mount that stays
    // writable stops the script.
    // Then makes a new root on a small file system in memory, with copies of the system folders, five devices, the
    // namespace's /proc, the paths to read and the work folder, switches to it and drops the old root, so that no other
    // file, such as the user's own or a socket of a service (D-Bus, Docker, X), can be reached. The command runs with no
    // capabilities and cannot gain any, so it cannot change its mounts.
    private const string Script = """
        set -eu
        work=$1
        count=$2
        shift 2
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
        root=$work/.sandbox-root
        mkdir "$root"
        mount -t tmpfs -o mode=755,size=1m tmpfs "$root"
        for name in usr bin sbin lib lib32 lib64 libx32 etc sys; do
          if [ -L "/$name" ]; then
            ln -s "$(readlink "/$name")" "$root/$name"
          elif [ -d "/$name" ]; then
            mkdir "$root/$name"
            mount --rbind "/$name" "$root/$name"
          fi
        done
        mkdir "$root/dev" "$root/proc" "$root/old-root"
        for name in null zero full random urandom; do
          : > "$root/dev/$name"
          mount --bind "/dev/$name" "$root/dev/$name"
        done
        for fd in 0:stdin 1:stdout 2:stderr; do
          ln -s "/proc/self/fd/${fd%%:*}" "$root/dev/${fd#*:}"
        done
        ln -s /proc/self/fd "$root/dev/fd"
        mount --rbind /proc "$root/proc"
        while [ "$count" -gt 0 ]; do
          path=$1
          shift
          count=$((count - 1))
          if [ -d "$path" ]; then
            mkdir -p "$root$path"
          else
            mkdir -p "$root${path%/*}"
            : > "$root$path"
          fi
          mount --rbind "$path" "$root$path"
        done
        mkdir -p "$root$work"
        mount --bind "$work" "$root$work"
        mount -o remount,bind,ro "$root"
        cd "$root"
        pivot_root . old-root
        umount -l /old-root
        cd "$work"
        rmdir .sandbox-root 2>/dev/null || true
        exec setpriv --no-new-privs --inh-caps=-all --ambient-caps=-all --bounding-set=-all -- "$@"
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
        Kind = Unavailable is not null ? null : OperatingSystem.IsWindows() ? SandboxKind.WindowsAppContainer : SandboxKind.LinuxNamespaces,
        Unavailable = Unavailable,
        Network = false,
        FileReads = false,
        FileWrites = false,
        OtherProcesses = false,
        RealClock = true,
        TimeLimitSeconds = (int)timeLimit.TotalSeconds,
        HeapLimitBytes = HeapLimitBytes,
    };

    private static Sandbox Make()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
        {
            return new Sandbox("This version makes a sandbox on Linux and Windows only, so code from the dump is not run on this operating system.");
        }

        string work = Directory.CreateTempSubdirectory("dumpminer-sandbox-").FullName;
        try
        {
            EngineLaunch probe = OperatingSystem.IsWindows()
                ? new EngineLaunch(Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/d", "/c", "exit 0"])
                : new EngineLaunch("/bin/sh", ["-c", "exit 0"]);
            (int exitCode, string output) = Start(probe, [], work, [], TimeSpan.FromSeconds(30), CancellationToken.None);
            return exitCode == 0
                ? new Sandbox(null)
                : new Sandbox(OperatingSystem.IsWindows()
                    ? $"A process could not run in an app container (exit code {exitCode}{(output.Trim() is { Length: > 0 } text ? $": {text}" : string.Empty)})."
                    : $"A Linux user namespace could not be made ({output.Trim()}). Some systems, such as Ubuntu from 23.10, restrict unprivileged user namespaces; allow them for this program, or run it where they are allowed.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            return new Sandbox(OperatingSystem.IsWindows()
                ? $"An app container could not be made: {ex.Message}"
                : $"The unshare command, which makes the sandbox, could not be run: {ex.Message}");
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    /// <summary>
    /// Runs <paramref name="launch"/> with <paramref name="arguments"/> in the sandbox, in <paramref name="workFolder"/>,
    /// the only folder it may write; ends it after <paramref name="timeLimit"/>. Besides the system's files, the .NET
    /// runtime and the launched program's folders, it may read <paramref name="readPaths"/>: each folder, and the
    /// folder of each file, or the file alone where its folder holds more than one program's files, such as a home or
    /// temporary folder.
    /// </summary>
    /// <returns>The exit code, or -1 when the process was ended; and the end of what it wrote to its error output.</returns>
    public (int ExitCode, string Output) Run(EngineLaunch launch, IReadOnlyList<string> arguments, string workFolder, IEnumerable<string> readPaths, TimeSpan timeLimit, CancellationToken cancellationToken)
    {
        if (Unavailable is not null)
        {
            throw new InvalidOperationException(Unavailable);
        }

        return Start(launch, arguments, workFolder, readPaths, timeLimit, cancellationToken);
    }

    /// <summary>
    /// The paths a sandboxed process gets to read: those of <paramref name="paths"/> that exist, a file's folder in its
    /// place unless that folder is one of <paramref name="shared"/>, which are never shown; none below the system
    /// folders, the work folder or another path of the list.
    /// </summary>
    internal static List<string> ReadPaths(IEnumerable<string> paths, string workFolder, IReadOnlyCollection<string> shared)
    {
        List<string> found = [];
        foreach (string given in paths)
        {
            if (!Path.IsPathFullyQualified(given))
            {
                continue;
            }

            string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(given));
            if (File.Exists(path) && Path.GetDirectoryName(path) is { } folder && !shared.Contains(folder))
            {
                path = folder;
            }
            else if (!File.Exists(path) && !Directory.Exists(path))
            {
                continue;
            }

            if (!shared.Contains(path))
            {
                found.Add(path);
            }
        }

        string[] under = [.. OperatingSystem.IsLinux() ? SystemFolders : [], Path.TrimEndingDirectorySeparator(Path.GetFullPath(workFolder))];
        List<string> kept = [];
        foreach (string path in found.Distinct(PathComparer).Order(PathComparer))
        {
            if (!under.Concat(kept).Any(folder => Within(path, folder)))
            {
                kept.Add(path);
            }
        }

        return kept;

        static bool Within(string path, string folder) =>
            PathComparer.Equals(path, folder) || path.StartsWith(Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar, PathComparison);
    }

    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// On Linux, gives this process a new, empty session keyring of the kernel in place of the one it inherited, which
    /// may hold the user's keys, such as Kerberos tickets; called by a sandboxed process before it runs code from a dump,
    /// which then cannot reach the old one. Where the kernel has no keyrings, or the system forbids them, nothing can
    /// reach them, and nothing is done.
    /// </summary>
    /// <exception cref="InvalidOperationException">The kernel refused a new keyring for another reason.</exception>
    internal static void LeaveSessionKeyring()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        long call = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => 250,
            Architecture.Arm64 => 219,
            Architecture.Arm => 311,
            Architecture.X86 => 288,
            _ => throw new PlatformNotSupportedException($"The keyctl system call of {RuntimeInformation.ProcessArchitecture} is not known, so code from a dump is not run."),
        };

        const int JoinSessionKeyring = 1;
        if (KeyCtl(call, JoinSessionKeyring, 0) < 0 && Marshal.GetLastPInvokeError() is not (Errno.NoSystemCall or Errno.NotPermitted or Errno.AccessDenied) and var error)
        {
            throw new InvalidOperationException($"A new session keyring could not be made (error {error}), so code from the dump is not run.");
        }
    }

    [LibraryImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static partial long KeyCtl(long call, int operation, nint name);

    private static class Errno
    {
        public const int NotPermitted = 1;
        public const int AccessDenied = 13;
        public const int NoSystemCall = 38;
    }

    /// <summary>Whether <paramref name="folder"/> holds more than one program's files, so that a sandbox does not show it.</summary>
    internal static bool IsShared(string folder) => SharedFolders().Contains(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));

    // Folders that hold more than one program's files: the root, the home folder and those above it, and temporary and
    // run-time folders, where sockets of other services may be; on Windows, each drive's root, the Windows folder and
    // the folders of programs and their data.
    private static HashSet<string> SharedFolders()
    {
        HashSet<string> shared = new(PathComparer);
        if (OperatingSystem.IsWindows())
        {
            shared.UnionWith(DriveInfo.GetDrives().Select(d => d.Name));
            foreach (Environment.SpecialFolder special in (Environment.SpecialFolder[])[Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData])
            {
                if (Environment.GetFolderPath(special) is { Length: > 0 } folder)
                {
                    shared.Add(Path.TrimEndingDirectorySeparator(folder));
                }
            }
        }
        else
        {
            shared.UnionWith(["/", "/tmp", "/var/tmp", "/run", "/var/run", "/dev/shm", "/opt", "/home", "/root"]);
        }

        shared.Add(Path.TrimEndingDirectorySeparator(Path.GetTempPath()));
        for (string? folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            shared.Add(Path.TrimEndingDirectorySeparator(folder));
        }

        return shared;
    }

    private static (int ExitCode, string Output) Start(EngineLaunch launch, IReadOnlyList<string> arguments, string workFolder, IEnumerable<string> readPaths, TimeSpan timeLimit, CancellationToken cancellationToken)
    {
        // The runtime this process runs on, where the launched program finds one, and the program's own files.
        string work = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workFolder));
        string dotnetRoot = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
        string[] rootVariables = ["DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_ROOT_ARM64", "DOTNET_ROOT(x86)"];
        string[] roots = [.. rootVariables.Select(Environment.GetEnvironmentVariable).OfType<string>()];
        List<string> read = ReadPaths([dotnetRoot, .. roots, launch.FileName, .. launch.Arguments, .. readPaths], work, SharedFolders());

        Dictionary<string, string> environment = new(PathComparer)
        {
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            // No debugger, profiler or diagnostics port: nothing outside may attach to the code.
            ["DOTNET_EnableDiagnostics"] = "0",
            ["DOTNET_GCHeapHardLimit"] = HeapLimitBytes.ToString("x", CultureInfo.InvariantCulture),
        };
        if (OperatingSystem.IsWindows())
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            environment["SystemRoot"] = windows;
            environment["windir"] = windows;
            environment["SystemDrive"] = Path.TrimEndingDirectorySeparator(Path.GetPathRoot(windows) ?? "C:");
            environment["PATH"] = $"{Environment.SystemDirectory};{windows}";
            foreach (string name in (string[])["USERPROFILE", "TEMP", "TMP", "LOCALAPPDATA", "APPDATA"])
            {
                environment[name] = work;
            }
        }
        else
        {
            environment["PATH"] = SearchPath;
            environment["HOME"] = work;
            environment["TMPDIR"] = work;
        }

        foreach (string name in rootVariables)
        {
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value)
            {
                environment[name] = value;
            }
        }

        if (roots.Length == 0)
        {
            environment["DOTNET_ROOT"] = dotnetRoot;
        }

        foreach ((string name, string? value) in launch.Environment)
        {
            if (value is null)
            {
                environment.Remove(name);
            }
            else
            {
                environment[name] = value;
            }
        }

        return OperatingSystem.IsWindows()
            ? StartInAppContainer(launch, arguments, work, read, environment, timeLimit, cancellationToken)
            : StartInNamespaces(launch, arguments, work, read, environment, timeLimit, cancellationToken);
    }

    private static (int ExitCode, string Output) StartInNamespaces(EngineLaunch launch, IReadOnlyList<string> arguments, string work, List<string> read, Dictionary<string, string> environment, TimeSpan timeLimit, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("unshare")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            WorkingDirectory = work,
        };
        foreach (string option in Namespaces)
        {
            start.ArgumentList.Add(option);
        }

        foreach (string part in (string[])["/bin/sh", "-c", Script, "sandbox", work, read.Count.ToString(CultureInfo.InvariantCulture), .. read, launch.FileName, .. launch.Arguments, .. arguments])
        {
            start.ArgumentList.Add(part);
        }

        start.Environment.Clear();
        foreach ((string name, string value) in environment)
        {
            start.Environment[name] = value;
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
