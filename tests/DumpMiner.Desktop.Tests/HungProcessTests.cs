// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Tests.Desktop;

/// <summary>How a test explains a <c>dumpminer</c> process that stopped answering.</summary>
public sealed class HungProcessTests
{
    [Fact]
    public async Task A_process_that_waits_is_described_by_the_stacks_of_its_threads()
    {
        // A host with nothing to do waits for its next request, as a stuck command waits for whatever it waits for.
        await using HostProcess host = HostProcess.Start();
        await host.ResultAsync("rules");

        string text = await HungProcess.DescribeAsync(host.Process);

        Assert.Contains($"Threads of process {host.Process.Id}:", text, StringComparison.Ordinal);
        Assert.Contains("Live managed threads:", text, StringComparison.Ordinal);
        Assert.Contains("   at ", text, StringComparison.Ordinal);
    }
}
