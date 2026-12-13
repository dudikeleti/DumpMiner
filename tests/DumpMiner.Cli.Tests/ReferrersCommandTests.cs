// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>referrers</c> on real dumps from the generated corpus; skipped when there is none.</summary>
public sealed class ReferrersCommandTests
{
    // Each step of a finding's path references the next: the next step's referrers name it and the field.
    [Theory]
    [InlineData("event-handler-leak.net11.0", "DM0100")]
    [InlineData("dictionary-cache.net11.0", "DM0101")]
    public void Each_step_of_a_findings_path_is_a_referrer_of_the_next_by_the_paths_field(string corpusCase, string rule)
    {
        string dump = CorpusDump(corpusCase);
        ObjectPathEvidence path = CitedPaths(dump, rule).First();

        for (int i = 1; i < path.Steps.Count; i++)
        {
            ReferrerReport report = Read(dump, path.Steps[i].Address, "--type", path.Steps[i - 1].Type, "--top", "0");

            Assert.Equal((AnalysisStatus.Complete, true), (report.Status, report.Live));
            Referrer referrer = Assert.Single(report.Referrers!.Items, r => r.Address == path.Steps[i - 1].Address);
            Assert.Equal(path.Steps[i - 1].Type, referrer.Type);
            if (path.Steps[i].Field is { } field)
            {
                Assert.Equal(field, referrer.Field);
            }
        }
    }

    [Fact]
    public void A_subscriber_is_referenced_by_its_handler_alone_and_the_markdown_says_how()
    {
        string dump = CorpusDump("event-handler-leak.net11.0");
        ObjectPathEvidence path = CitedPaths(dump, "DM0100").First();

        ReferrerReport report = Read(dump, path.Steps[^1].Address);
        var (exitCode, markdown, error) = Run("referrers", dump, path.Steps[^1].Address);

        Assert.Empty(report.Roots!);
        Referrer handler = Assert.Single(report.Referrers!.Items);
        Assert.Equal((path.Steps[^2].Address, ReferenceKind.Field, "_target", 1), (handler.Address, handler.Kind, handler.Field, handler.Slots));
        Assert.True(exitCode == CliApp.Success, error);
        Assert.Contains("None: only other objects reference it.", markdown, StringComparison.Ordinal);
        Assert.Contains($"- System.EventHandler\\<System.Decimal\\> at {handler.Address}, in field \\_target.", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void An_address_inside_an_object_is_an_unknown_object_and_a_dump_without_the_heap_fails()
    {
        string dump = CorpusDump("dictionary-cache.net11.0");
        string address = CitedPaths(dump, "DM0101").Single().Steps[0].Address;
        ulong inside = ulong.Parse(address.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) + 8;

        var (unknownExit, unknown, _) = Run("referrers", dump, $"0x{inside:x}", "--json");
        var (miniExit, mini, _) = Run("referrers", CorpusDump("dictionary-cache.net11.0", "dump.mini.dmp"), address, "--json");
        var (negativeExit, _, _) = Run("referrers", dump, address, "--top", "-1");

        Assert.Equal(CliApp.UsageError, unknownExit);
        Assert.Equal(ErrorCode.UnknownObject, JsonSerializer.Deserialize(unknown, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
        Assert.Equal(CliApp.Incomplete, miniExit);
        ReferrerReport failed = JsonSerializer.Deserialize(mini, AnalysisJsonContext.Default.ReferrerReport)!;
        Assert.Equal((AnalysisStatus.Failed, OutcomeReason.HeapNotInDump), (failed.Status, failed.ReasonCode));
        Assert.Equal((null, null, null, null, null), (failed.Target, failed.Live, failed.UnscannedThreadStacks, failed.Roots, failed.Referrers));
        Assert.Equal(CliApp.UsageError, negativeExit);
    }

    private static ReferrerReport Read(string dump, string address, params string[] options)
    {
        var (exitCode, json, error) = Run(["referrers", dump, address, "--json", .. options]);
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ReferrerReport)!;
    }
}
