// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Principal;
using DumpMiner.Engine;
using DumpMiner.Reproduce;

namespace DumpMiner.Tests.Reproduce;

public sealed class SandboxTests : IDisposable
{
    private static readonly HashSet<string> Shared = new(StringComparer.Ordinal) { "/", "/tmp", "/home", "/home/someone" };

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("dumpminer-sandbox-tests-");

    // Set where the machine is known to make the sandbox, as CI's Linux runners do.
    private static bool SandboxRequired => Environment.GetEnvironmentVariable("DUMPMINER_REQUIRE_SANDBOX") == "1";

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void A_files_folder_is_read_in_its_place_and_paths_within_another_are_dropped()
    {
        string build = Directory.CreateDirectory(Path.Combine(_root.FullName, "build")).FullName;
        string library = Touch(Path.Combine(build, "Shop.dll"));
        string nested = Directory.CreateDirectory(Path.Combine(build, "runtimes")).FullName;
        string work = Directory.CreateDirectory(Path.Combine(_root.FullName, "work")).FullName;

        // The Linux sandbox shows the system's folders whole, so a path below them is not read again.
        string[] system = OperatingSystem.IsLinux() ? ["/usr/lib"] : [];

        List<string> read = Sandbox.ReadPaths([library, nested, build + "/", Path.Combine(work, "state.json"), work, .. system, "relative/path", Path.Combine(_root.FullName, "gone")], work, Shared);

        Assert.Equal([build], read);
    }

    [Fact]
    public void A_file_in_a_shared_folder_is_read_alone_and_a_shared_folder_never()
    {
        string work = Directory.CreateDirectory(Path.Combine(_root.FullName, "work")).FullName;
        string library = Touch(Path.Combine(_root.FullName, "Loose.dll"));
        HashSet<string> shared = [.. Shared, _root.FullName];

        List<string> read = Sandbox.ReadPaths([library, _root.FullName, "/"], work, shared);

        Assert.Equal([library], read);
    }

    [Theory]
    [InlineData(new[] { "dumpminer.exe", "rerun" }, "dumpminer.exe rerun")]
    [InlineData(new[] { @"C:\Program Files\dotnet\dotnet.exe", "a b", "" }, @"""C:\Program Files\dotnet\dotnet.exe"" ""a b"" """"")]
    [InlineData(new[] { "say \"hi\"", @"C:\dir with space\", @"a\\b" }, @"""say \""hi\"""" ""C:\dir with space\\"" a\\b")]
    public void A_windows_command_line_gives_the_program_its_arguments_back(string[] command, string expected) =>
        Assert.Equal(expected, Sandbox.CommandLine(command));

    [Fact]
    public void A_sandboxed_process_reaches_only_its_files_and_cannot_undo_the_sandbox()
    {
        if (!OperatingSystem.IsLinux() || Unavailable() is not { } sandbox)
        {
            return;
        }

        string work = Directory.CreateDirectory(Path.Combine(_root.FullName, "work")).FullName;
        string build = Directory.CreateDirectory(Path.Combine(_root.FullName, "build")).FullName;
        string library = Touch(Path.Combine(build, "Shop.dll"));
        string secret = Touch(Path.Combine(_root.FullName, "secret.txt"));
        const string Script = """
            check() { if eval "$2" >/dev/null 2>&1; then echo "$1 yes"; else echo "$1 no"; fi; }
            check build-read "test -f '$1'"
            check build-write "touch '$1'"
            check secret "test -e '$2'"
            check work-write "touch '$3/written'"
            check system-write "touch /usr/written"
            check run "test -e /run"
            check remount "mount -o remount,bind,rw /"
            check capabilities "! grep -q 'CapEff:[[:space:]]*0*$' /proc/self/status"
            check network "grep -v -e '^ *lo:' -e '|' /proc/net/dev | grep -q :"
            """;

        (int exitCode, string output) = sandbox.Run(
            new EngineLaunch("/bin/sh", ["-c", Script, "check"]),
            [library, secret, work],
            work,
            [library],
            TimeSpan.FromSeconds(30),
            CancellationToken.None);

        Assert.True(exitCode == 0, output);
        Assert.Equal(
            ["build-read yes", "build-write no", "secret no", "work-write yes", "system-write no", "run no", "remount no", "capabilities no", "network no"],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        Assert.True(File.Exists(Path.Combine(work, "written")));
    }

    [Fact]
    public void A_process_in_the_app_container_reaches_only_its_files_and_no_network_nor_other_process()
    {
        if (!OperatingSystem.IsWindows() || Unavailable() is not { } sandbox)
        {
            return;
        }

        string work = Directory.CreateDirectory(Path.Combine(_root.FullName, "work")).FullName;
        string build = Directory.CreateDirectory(Path.Combine(_root.FullName, "build")).FullName;
        string library = Touch(Path.Combine(build, "Shop.dll"));
        string secret = Touch(Path.Combine(_root.FullName, "secret.txt"));
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        // cmd.exe runs no batch file in an app container, so each check is one command of its own.
        Assert.Equal(
            ["build-read yes", "build-write no", "secret no", "work-write yes", "profile no", "child no"],
            [
                Check(sandbox, work, library, "build-read", "type", library),
                Check(sandbox, work, library, "build-write", "echo", $"x>{Path.Combine(build, "written")}"),
                Check(sandbox, work, library, "secret", "type", secret),
                Check(sandbox, work, library, "work-write", "echo", $"x>{Path.Combine(work, "written")}"),
                Check(sandbox, work, library, "profile", "dir", profile),
                Check(sandbox, work, library, "child", "cmd", "/d", "/c", "exit", "0"),
            ]);
        Assert.True(File.Exists(Path.Combine(work, "written")));
        Assert.False(File.Exists(Path.Combine(build, "written")));

        // Not even this machine's own loopback: the listener never sees a connection.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        (int curlExit, string curlOutput) = sandbox.Run(
            new EngineLaunch(Path.Combine(Environment.SystemDirectory, "curl.exe"), ["-s", "-S", "-m", "5", "-o", "NUL", $"http://127.0.0.1:{port}/"]),
            [],
            work,
            [],
            TimeSpan.FromSeconds(30),
            CancellationToken.None);
        Assert.True(curlExit != 0, curlOutput);
        Assert.False(listener.Pending());
    }

    [Fact]
    public void Runs_at_the_same_time_each_read_the_folder_they_share_and_leave_no_entry_in_its_access_list()
    {
        if (!OperatingSystem.IsWindows() || Unavailable() is not { } sandbox)
        {
            return;
        }

        const int Runs = 32;
        DirectoryInfo build = Directory.CreateDirectory(Path.Combine(_root.FullName, "build"));
        string library = Touch(Path.Combine(build.FullName, "Shop.dll"));
        string[] read = new string[Runs];

        Parallel.For(0, Runs, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            string work = Directory.CreateDirectory(Path.Combine(_root.FullName, $"work{i}")).FullName;
            read[i] = Check(sandbox, work, library, "read", "type", library);
        });

        Assert.All(read, static r => Assert.Equal("read yes", r));
        Assert.Empty(build.GetAccessControl().GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)));
    }

    // Runs one command of cmd.exe in the sandbox, which may read the folder of the library: whether it succeeded. The
    // command goes in the arguments of the run, not of the launch, whose files the sandbox lets the process read.
    private static string Check(Sandbox sandbox, string work, string library, string name, params string[] command)
    {
        (int exitCode, _) = sandbox.Run(new EngineLaunch(Path.Combine(Environment.SystemDirectory, "cmd.exe"), []), ["/d", "/c", .. command], work, [library], TimeSpan.FromSeconds(30), CancellationToken.None);
        return $"{name} {(exitCode == 0 ? "yes" : "no")}";
    }

    private static Sandbox? Unavailable()
    {
        Sandbox sandbox = Sandbox.Instance;
        if (sandbox.Unavailable is null)
        {
            return sandbox;
        }

        Assert.False(SandboxRequired, $"This machine must make the sandbox: {sandbox.Unavailable}");
        return null;
    }

    private static string Touch(string path)
    {
        File.WriteAllText(path, "x");
        return path;
    }
}
