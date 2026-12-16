// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;

namespace DumpMiner.Tests.Desktop;

/// <summary>How a test explains a <c>dumpminer</c> process that stopped answering.</summary>
public sealed class HungProcessTests
{
    [Fact]
    public async Task A_process_that_waits_is_described_by_the_stacks_of_its_threads()
    {
        // A host with nothing to do waits for its next request, as a stuck command waits for whatever it waits for. On
        // macOS it is started through the dotnet launcher, a process createdump can read there.
        await using HostProcess host = OperatingSystem.IsMacOS() ? HostProcess.StartWithLauncher() : HostProcess.Start();
        await host.ResultAsync("rules");

        string text = await HungProcess.DescribeAsync(host.Process);

        Assert.True(text.Contains($"Threads of process {host.Process.Id}:", StringComparison.Ordinal), text);
        Assert.Contains("Live managed threads:", text, StringComparison.Ordinal);
        Assert.Contains("   at ", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task On_macos_a_process_whose_executable_allows_no_debugger_is_said_to_be_so_at_once()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS asks an executable to allow a debugger before createdump reads its process.");
        await using HostProcess host = HostProcess.Start();
        await host.ResultAsync("rules");

        var time = Stopwatch.StartNew();
        string text = await HungProcess.DescribeAsync(host.Process);

        Assert.Contains($"Process {host.Process.Id} could not be dumped: macOS lets createdump read a process only if its executable allows a debugger", text, StringComparison.Ordinal);
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(30), $"Describing the process took {time.Elapsed}.");
    }
}
