// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>objects</c> on real dumps from the generated corpus; skipped when there is none.</summary>
public sealed class ObjectsCommandTests
{
    private const string Case = "large-object-cache.net11.0";

    [Fact]
    public void The_objects_of_a_type_add_up_to_its_count_and_bytes_in_the_type_report_largest_first()
    {
        string dump = CorpusDump(Case);
        var (exitCode, json, error) = Run("types", dump, "--json", "--top", "0");
        Assert.True(exitCode == CliApp.Success, error);
        TypeReport types = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.TypeReport)!;

        // The cache holds 64 arrays of 1 MiB, and strings are many small objects.
        foreach (string name in (string[])["System.Byte[]", "System.String"])
        {
            LiveType type = Assert.Single(types.Types!.Items, t => t.Type == name);
            ObjectListReport report = Objects(dump, "--type", name, "--top", "0");

            Assert.Equal((AnalysisReport.CurrentSchemaVersion, AnalysisStatus.Complete, null, name), (report.SchemaVersion, report.Status, report.ReasonCode, report.Type));
            Assert.Equal(types.Heap, report.Heap);
            LiveObjectList objects = report.Objects!;
            Assert.Equal((type.Count, type.Bytes, 0, false), (objects.Total, objects.Bytes, objects.Skip, objects.Truncated));
            Assert.Equal((type.Count, type.Bytes), ((long)objects.Items.Count, objects.Items.Sum(o => o.Size)));
            Assert.All(objects.Items, o => Assert.Equal(name, o.Type));
            Assert.Equal(objects.Items.Count, objects.Items.Select(o => o.Address).Distinct().Count());
            Assert.Equal(objects.Items.OrderByDescending(o => o.Size).ThenBy(o => Convert.ToUInt64(o.Address, 16)), objects.Items);
        }

        ObjectListReport arrays = Objects(dump, "--type", "System.Byte[]", "--top", "64");
        Assert.All(arrays.Objects!.Items, o => Assert.Equal((1L << 20) + 24, o.Size));
        Assert.All(arrays.Objects.Items, o => Assert.Equal(ObjectGeneration.Large, o.Generation));
    }

    [Fact]
    public void An_object_listed_is_the_object_that_the_object_command_reads_with_the_type_s_method_table()
    {
        string dump = CorpusDump(Case);
        LiveObjectList arrays = Objects(dump, "--type", "System.Byte[]", "--top", "1").Objects!;
        HeapObject largest = arrays.Items[0];

        var (exitCode, json, error) = Run("object", dump, largest.Address, "--json", "--max-elements", "1");

        Assert.True(exitCode == CliApp.Success, error);
        Assert.True(largest.Live);
        ObjectReport read = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ObjectReport)!;
        Assert.Equal(largest with { Live = null }, read.Target);
        // One module defines System.Byte[]; a list of every type from a size on names no method table.
        Assert.Equal([read.MethodTable!], arrays.MethodTables);
        Assert.Empty(Objects(dump, "--min-bytes", "85000").Objects!.MethodTables);
    }

    [Fact]
    public void Top_and_skip_select_a_page_and_an_unknown_type_lists_nothing()
    {
        string dump = CorpusDump(Case);
        HeapObject[] all = [.. Objects(dump, "--type", "System.String", "--top", "0").Objects!.Items];

        LiveObjectList page = Objects(dump, "--type", "System.String", "--top", "3", "--skip", "2").Objects!;
        LiveObjectList none = Objects(dump, "--type", "No.Such.Type").Objects!;

        Assert.Equal((all.Length, 2, true), (checked((int)page.Total), page.Skip, page.Truncated));
        Assert.Equal(all.Skip(2).Take(3), page.Items);
        Assert.Equal((0L, 0L, false), (none.Total, none.Bytes, none.Truncated));
        Assert.Empty(none.Items);
    }

    [Fact]
    public void A_skip_past_the_last_object_lists_none_and_says_how_many_there_are()
    {
        string dump = CorpusDump(Case);
        LiveObjectList arrays = Objects(dump, "--type", "System.Byte[]", "--top", "0").Objects!;

        LiveObjectList past = Objects(dump, "--type", "System.Byte[]", "--skip", "100000").Objects!;
        var (exitCode, markdown, _) = Run("objects", dump, "--type", "System.Byte[]", "--skip", "100000");

        Assert.Equal((arrays.Total, arrays.Bytes, arrays.Total, false), (past.Total, past.Bytes, (long)past.Skip, past.Truncated));
        Assert.Empty(past.Items);
        Assert.Equal(CliApp.Success, exitCode);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"none after the first {arrays.Total:N0}."), markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("| Address | Size |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void The_markdown_report_is_a_table_of_the_largest_objects()
    {
        var (exitCode, markdown, _) = Run("objects", CorpusDump(Case), "--type", "System.Byte[]", "--top", "3");

        Assert.Equal(CliApp.Success, exitCode);
        Assert.StartsWith(@"# Live System.Byte\[\] objects of dump.dmp", markdown, StringComparison.Ordinal);
        Assert.Contains("The largest 3 of the ", markdown, StringComparison.Ordinal);
        Assert.Contains("| Address | Size |", markdown, StringComparison.Ordinal);
        Assert.Contains("1.0 MiB (1,048,600 bytes), in the large object heap |", markdown, StringComparison.Ordinal);
        Assert.Matches(@"(?m)^Method table: 0x[0-9a-f]+\.\r?$", markdown);
    }

    [Fact]
    public void A_dump_without_the_heap_gives_a_failed_report_without_objects()
    {
        var (exitCode, json, _) = Run("objects", CorpusDump(Case, "dump.mini.dmp"), "--type", "System.String", "--json");

        Assert.Equal(CliApp.Incomplete, exitCode);
        ObjectListReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ObjectListReport)!;
        Assert.Equal((AnalysisStatus.Failed, OutcomeReason.HeapNotInDump), (report.Status, report.ReasonCode));
        Assert.Null(report.Heap);
        Assert.Null(report.Objects);
    }

    [Theory]
    [InlineData("--top", "-1")]
    [InlineData("--skip", "-1")]
    [InlineData("--type", "")]
    public void A_bad_type_or_limit_is_a_usage_error(string option, string value)
    {
        string[] type = option == "--type" ? [] : ["--type", "System.String"];
        var (exitCode, json, _) = Run(["objects", "missing.dmp", .. type, option, value, "--json"]);

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    [Fact]
    public void A_type_or_a_minimum_size_is_required()
    {
        var (exitCode, json, _) = Run("objects", "missing.dmp", "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    private static ObjectListReport Objects(string dump, params string[] options)
    {
        var (exitCode, json, error) = Run(["objects", dump, "--json", .. options]);
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ObjectListReport)!;
    }
}
