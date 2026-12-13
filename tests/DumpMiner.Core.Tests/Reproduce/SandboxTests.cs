// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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

    [Fact]
    public void A_sandboxed_process_reaches_only_its_files_and_cannot_undo_the_sandbox()
    {
        Sandbox sandbox = Sandbox.Instance;
        if (sandbox.Unavailable is not null)
        {
            Assert.False(SandboxRequired, $"This machine must make the sandbox: {sandbox.Unavailable}");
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

    private static string Touch(string path)
    {
        File.WriteAllText(path, "x");
        return path;
    }
}
