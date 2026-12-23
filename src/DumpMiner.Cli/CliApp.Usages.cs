// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>usages</c> command, which lists the code of a dump that sets a field and uses it without a check.</summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateUsages(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var member = new Argument<string>("member") { Description = MemberUsageReport.TargetHint };
        var (format, json, output) = ReportOptions("member-usage-report");
        var top = NonNegative("--top", "List at most this many places of each kind; 0 lists all.", MemberUsageOptions.DefaultTop);
        var skip = NonNegative("--skip", "Leave out this many places of each kind first.", 0);
        var command = new Command(
            "usages",
            "Find the code of a dump's modules that sets a field, that creates an object and leaves the field without a value, and that uses it, or what a method returns, without a check for null or zero in the same method. It reads the code only, so it needs no heap and says nothing of what the program did.")
        {
            dump, member, format, json, output, top, skip,
        };
        AddAll(command, dumpOptions);
        command.SetAction(parse =>
        {
            var options = new MemberUsageOptions { Top = parse.GetValue(top), Skip = parse.GetValue(skip) };
            return ReadDump(
                parse.GetRequiredValue(dump), IsJson(parse, json, format), parse.GetValue(output), openOptions(parse),
                session => MemberUsageReport.Read(session, parse.GetRequiredValue(member), options, _cancellationToken),
                Json.MemberUsageReport, MarkdownMemberUsageWriter.Write, report => report.Status, "the code was being searched");
        });
        return new FormattedCommand(command, json, format);
    }
}
