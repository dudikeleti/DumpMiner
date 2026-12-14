// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Sockets;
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

        List<string> read = Sandbox.ReadPaths([library, nested, build + "/", Path.Combine(work, "state.json"), work, "/usr/lib", "relative/path", Path.Combine(_root.FullName, "gone")], work, Shared);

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
        string script = Path.Combine(work, "check.cmd");
        File.WriteAllText(script, """
            @echo off
            type "%~1" >nul 2>&1 && (echo build-read yes) || (echo build-read no)
            (echo x>"%~dp1written") 2>nul && (echo build-write yes) || (echo build-write no)
            type "%~2" >nul 2>&1 && (echo secret yes) || (echo secret no)
            (echo x>"%~3\written") 2>nul && (echo work-write yes) || (echo work-write no)
            dir "%~4" >nul 2>&1 && (echo profile yes) || (echo profile no)
            cmd /d /c exit 0 >nul 2>&1 && (echo child yes) || (echo child no)
            """.Replace("\n", "\r\n", StringComparison.Ordinal));
        string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

        (int exitCode, string output) = sandbox.Run(
            new EngineLaunch(cmd, ["/d", "/c", script]),
            [library, secret, work, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)],
            work,
            [library],
            TimeSpan.FromSeconds(30),
            CancellationToken.None);

        string[] lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.True(exitCode == 0, $"{output}{Inside(sandbox, work, "icacls.exe", work, script)}{Inside(sandbox, work, "whoami.exe", "/all")}");
        Assert.All(["build-read yes", "build-write no", "secret no", "work-write yes", "profile no", "child no"], expected => Assert.Contains(expected, lines));
        Assert.True(File.Exists(Path.Combine(work, "written")));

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

    // What a program run in the sandbox wrote, to say why a check failed.
    private static string Inside(Sandbox sandbox, string work, string program, params string[] arguments)
    {
        (int exitCode, string output) = sandbox.Run(new EngineLaunch(Path.Combine(Environment.SystemDirectory, program), arguments), [], work, [], TimeSpan.FromSeconds(30), CancellationToken.None);
        return $"\n{program} (exit code {exitCode}):\n{output}";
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
