// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>usages</c> on real dumps from the generated corpus; skipped when there is none.</summary>
public sealed class UsagesCommandTests
{
    private const string Case = "imported-order-crash.net11.0";
    private const string Contact = "DumpMiner.CrashPrograms.dll!DumpMiner.CrashPrograms.OrderContacts.Order.Contact";

    [Fact]
    public void The_code_that_sets_and_uses_a_field_is_listed()
    {
        var (exitCode, json, error) = Run("usages", CorpusDump(Case), Contact, "--json");

        Assert.True(exitCode == CliApp.Success, error);
        MemberUsageReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.MemberUsageReport)!;
        MemberUsage usage = Assert.Single(report.Members!);
        Assert.Equal((AnalysisStatus.Complete, null, Contact), (report.Status, report.ReasonCode, report.Target));
        Assert.Equal((5, 1, 2, 5), (usage.Sets!.Total, usage.Sets.CountClearing, usage.Creations!.Total, usage.Uses!.Total));

        (exitCode, string markdown, error) = Run("usages", CorpusDump(Case), Contact, "--skip", "1", "--top", "2");
        Assert.True(exitCode == CliApp.Success, error);
        Assert.Contains("Code that uses it without a check for null in the same method, 2 of 5 places:", markdown, StringComparison.Ordinal);
        Assert.Contains("OrderContacts.Mailer.Remind |", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("OrderContacts.Mailer.Confirm |", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--top", "-1")]
    [InlineData("--skip", "-1")]
    public void A_negative_limit_is_a_usage_error(string option, string value)
    {
        var (exitCode, json, _) = Run("usages", "missing.dmp", Contact, option, value, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    [Theory]
    [InlineData("DumpMiner.CrashPrograms.OrderContacts.Ordr.Contact", ErrorCode.UnknownType)]
    [InlineData("NoSuchModule.dll!DumpMiner.CrashPrograms.OrderContacts.Order.Contact", ErrorCode.UnknownType)]
    [InlineData("0x10", ErrorCode.UnknownMethod)]
    [InlineData("DumpMiner.CrashPrograms.OrderContacts.Order.Contact", ErrorCode.InvalidArguments)]
    [InlineData("DumpMiner.CrashPrograms.dll!DumpMiner.CrashPrograms.OrderContacts.Order.Contacts", ErrorCode.InvalidArguments)]
    public void A_target_that_is_no_member_is_an_error(string target, ErrorCode code)
    {
        var (exitCode, json, _) = Run("usages", CorpusDump(Case), target, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        ErrorDetail error = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error;
        Assert.Equal(code, error.Code);
        if (code == ErrorCode.UnknownType)
        {
            Assert.Equal(MemberUsageReport.TargetHint, error.Hint);
        }
    }
}
