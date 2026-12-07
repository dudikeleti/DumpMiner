// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>roots</c> on real dumps from the generated corpus; skipped when there is none.</summary>
public sealed class RootsCommandTests
{
    // A finding's path runs from a root to the object it cites; roots must find that root, by a chain no longer.
    [Theory]
    [InlineData("event-handler-leak.net11.0")]
    [InlineData("event-handler-leak.net10.0")]
    [InlineData("singleton-event-leak.net11.0")]
    [InlineData("dictionary-cache.net11.0")]
    [InlineData("bounded-cache.net11.0")]
    [InlineData("thread-static-cache.net11.0")]
    public void The_root_of_each_cited_path_reaches_its_object_by_a_chain_no_longer(string corpusCase)
    {
        string dump = CorpusDump(corpusCase);
        var (exitCode, json, error) = Run("analyze", dump, "--json");
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error);
        ObjectPathEvidence[] paths = [.. JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.AnalysisReport)!.Evidence.Values.OfType<ObjectPathEvidence>()];
        Assert.NotEmpty(paths);

        foreach (ObjectPathEvidence path in paths)
        {
            RootPathReport report = Read(dump, path.Steps[^1].Address, "--max-paths", "0", "--max-steps", "0");

            Assert.Equal((AnalysisStatus.Complete, true), (report.Status, report.Live));
            // Several roots can have the root's kind and name, such as a [ThreadStatic] field set on several threads.
            int[] lengths = [.. report.Roots!.Items.Where(p => p.Root == path.Root).Select(p => p.Length)];
            Assert.NotEmpty(lengths);
            Assert.True(lengths.Min() <= path.Steps.Count, $"{path.Root.Name} reaches {path.Steps[^1].Type} in {lengths.Min()} steps; the finding's path has {path.Steps.Count}.");
        }
    }

    // There is one way from the event to each subscriber, so the chain is the finding's and so is its signature.
    [Fact]
    public void A_subscriber_is_held_by_the_event_by_the_findings_chain()
    {
        string dump = CorpusDump("event-handler-leak.net11.0");
        ObjectPathEvidence path = CitedPaths(dump, "DM0100").First();

        RootPath found = Assert.Single(Read(dump, path.Steps[^1].Address).Roots!.Items, p => p.Root == path.Root);

        Assert.Equal(path.Signature, found.Signature);
        Assert.Equal(path.Steps, found.Steps);
    }

    [Fact]
    public void An_address_inside_an_object_is_an_unknown_object_and_a_dump_without_the_heap_fails()
    {
        string dump = CorpusDump("dictionary-cache.net11.0");
        string address = CitedPaths(dump, "DM0101").Single().Steps[0].Address;
        ulong inside = ulong.Parse(address.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) + 8;

        var (unknownExit, unknown, _) = Run("roots", dump, $"0x{inside:x}", "--json");
        var (miniExit, mini, _) = Run("roots", CorpusDump("dictionary-cache.net11.0", "dump.mini.dmp"), address, "--json");

        Assert.Equal(CliApp.UsageError, unknownExit);
        Assert.Equal(ErrorCode.UnknownObject, JsonSerializer.Deserialize(unknown, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
        Assert.Equal(CliApp.Incomplete, miniExit);
        RootPathReport failed = JsonSerializer.Deserialize(mini, AnalysisJsonContext.Default.RootPathReport)!;
        Assert.Equal((AnalysisStatus.Failed, OutcomeReason.HeapNotInDump), (failed.Status, failed.ReasonCode));
        Assert.Equal((null, null, null, null), (failed.Target, failed.Live, failed.UnscannedThreadStacks, failed.Roots));
    }

    [Fact]
    public void The_markdown_report_lists_each_root_with_its_numbered_chain()
    {
        string dump = CorpusDump("event-handler-leak.net11.0");
        ObjectPathEvidence path = CitedPaths(dump, "DM0100").First();

        var (exitCode, markdown, error) = Run("roots", dump, path.Steps[^1].Address, "--max-steps", "2");

        Assert.True(exitCode == CliApp.Success, error);
        Assert.Contains("- Live: yes, ", markdown, StringComparison.Ordinal);
        // A stale stack slot at the same distance would sort before the static field, so its number is not fixed.
        Assert.Matches($@"\n## \d+\. static field {Regex.Escape(path.Root.Name)}, {path.Steps.Count} steps\n", markdown.ReplaceLineEndings("\n"));
        Assert.Contains($"- ({path.Steps.Count - 2} steps left out)", markdown, StringComparison.Ordinal);
        Assert.Contains($"{path.Steps.Count}. DumpMiner.Corpus.Scenarios.Pricing.PriceWidget at {path.Steps[^1].Address}, referenced by field \\_target", markdown, StringComparison.Ordinal);
        Assert.Contains($"Signature `{path.Signature}`.", markdown, StringComparison.Ordinal);
    }

    private static RootPathReport Read(string dump, string address, params string[] options)
    {
        var (exitCode, json, error) = Run(["roots", dump, address, "--json", .. options]);
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.RootPathReport)!;
    }
}
