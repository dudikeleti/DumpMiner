// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Diff;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

public sealed class DiffCommandTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dumpminer-cli-diff-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void One_dump_is_not_enough()
    {
        var (exitCode, output, _) = Run("diff", NotADump("a.dmp"), "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, ErrorIn(output));
    }

    [Theory]
    [InlineData("--top")]
    [InlineData("--skip")]
    [InlineData("--min-bytes")]
    [InlineData("--min-count")]
    public void Negative_limits_are_rejected(string option)
    {
        var (exitCode, output, _) = Run("diff", NotADump("a.dmp"), NotADump("b.dmp"), option, "-1", "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, ErrorIn(output));
    }

    [Fact]
    public void A_missing_dump_is_reported()
    {
        var (exitCode, output, _) = Run("diff", NotADump("a.dmp"), Path.Combine(_folder, "missing.dmp"), "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.DumpNotFound, ErrorIn(output));
    }

    [Fact]
    public void A_file_that_is_not_a_dump_is_named_in_the_error()
    {
        string second = NotADump("b.dmp");
        var (exitCode, output, _) = Run("diff", NotADump("a.dmp"), second, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        ErrorReport error = JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!;
        Assert.Equal(ErrorCode.DumpUnreadable, error.Error.Code);
        Assert.Contains(Path.Combine(_folder, "a.dmp"), error.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_output_cannot_be_one_of_the_dumps()
    {
        string dump = NotADump("a.dmp");
        var (exitCode, output, _) = Run("diff", dump, NotADump("b.dmp"), "--json", "-o", dump);

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.OutputNotWritable, ErrorIn(output));
        Assert.Equal("not a dump", File.ReadAllText(dump));
    }

    [Fact]
    public void A_growth_series_of_the_corpus_shows_its_labelled_type_growing()
    {
        string[] steps = SeriesSteps("static-collection-growth.net11.0");

        var (exitCode, output, error) = Run(["diff", .. steps, "--json"]);

        Assert.Equal(CliApp.Success, exitCode);
        Assert.Contains("[3/3]", error, StringComparison.Ordinal);
        DiffReport report = JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.DiffReport)!;
        Assert.Equal((DiffVerdictKind.Growth, DiffStatus.Complete), (report.Verdict.Kind, report.Status));
        Assert.NotEqual(false, report.SameProcess);
        TypeChange entries = Assert.Single(report.Types.Items, t => t.Type == "DumpMiner.Corpus.Scenarios.Auditing.AuditEntry");
        Assert.True(entries.Growing);
        Assert.Equal(6000, entries.CountDelta);
        OwnerChange owner = report.Owners!.Items[0];
        Assert.True(owner.Growing);
        Assert.Equal(new OwnerRoot(RootKind.StaticField, "DumpMiner.Corpus.Scenarios.Auditing.AuditTrail.Entries"), owner.Root);
    }

    [Fact]
    public void The_changed_types_and_owners_come_a_page_at_a_time_and_an_owner_names_its_parent_on_any_page()
    {
        string[] steps = SeriesSteps("static-collection-growth.net11.0");
        DiffReport all = Diff(steps, "--top", "0");
        int end = Math.Max(all.Types.Total, all.Owners!.Total);

        DiffReport first = Diff(steps, "--top", "2");
        DiffReport rest = Diff(steps, "--skip", "2", "--top", "0");
        DiffReport past = Diff(steps, "--skip", end.ToString(CultureInfo.InvariantCulture), "--top", "2");

        Assert.True(all.Types.Total > 2 && all.Owners.Total > 2, $"{all.Types.Total} types and {all.Owners.Total} owners changed.");
        Assert.All([first, rest, past], page => Assert.Equal((all.Verdict, all.Types.Total, all.Owners.Total), (page.Verdict, page.Types.Total, page.Owners!.Total)));
        Assert.Equal((0, 2, all.Types.Total), (first.Types.Skip, rest.Types.Skip, past.Types.Skip));
        Assert.Equal((0, 2, all.Owners.Total), (first.Owners!.Skip, rest.Owners!.Skip, past.Owners!.Skip));
        Assert.Equal((true, false, false), (first.Types.Truncated, rest.Types.Truncated, past.Types.Truncated));
        Assert.Equal((true, false, false), (first.Owners.Truncated, rest.Owners.Truncated, past.Owners.Truncated));
        Assert.Equal(Json(all.Types.Items), Json([.. first.Types.Items, .. rest.Types.Items]));
        Assert.Equal(Json(all.Owners.Items), Json([.. first.Owners.Items, .. rest.Owners.Items]));
        Assert.Empty(past.Types.Items);
        Assert.Empty(past.Owners.Items);

        // The chain's owners come top-most first, so owners on the later page name their parents on the first by signature.
        Assert.Contains(rest.Owners.Items, o => first.Owners.Items.Any(p => p.Signature == o.Parent));

        var (exitCode, markdown, error) = Run(["diff", .. steps, "--skip", "2", "--top", "1"]);
        Assert.True(exitCode == CliApp.Success, error);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"## Types that changed (3 to 3 of {all.Types.Total})"), markdown, StringComparison.Ordinal);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"## Owners that changed (3 to 3 of {all.Owners.Total})"), markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_owners_the_diff_compares_types_only()
    {
        string[] steps = SeriesSteps("static-collection-growth.net11.0");

        var (exitCode, output, _) = Run(["diff", .. steps, "--json", "--no-owners"]);

        Assert.Equal(CliApp.Success, exitCode);
        DiffReport report = JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.DiffReport)!;
        Assert.Null(report.Owners);
        Assert.Contains(report.Types.Items, t => t.Growing);
        Assert.DoesNotContain("owner", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_trap_series_of_the_corpus_shows_no_growth_in_markdown()
    {
        string[] steps = SeriesSteps("bounded-cache-warmup.net11.0");

        var (exitCode, output, _) = Run(["diff", .. steps]);

        Assert.Equal(CliApp.Success, exitCode);
        Assert.StartsWith("# DumpMiner diff of 3 dumps", output, StringComparison.Ordinal);
        Assert.Contains("No type or owner grew", output, StringComparison.Ordinal);
        Assert.Contains("## Owners that changed", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dump_without_the_heap_is_not_compared_and_the_report_says_so()
    {
        string? root = Environment.GetEnvironmentVariable("DUMPMINER_CORPUS");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "Set DUMPMINER_CORPUS to a folder created by 'DumpMiner.Corpus generate'.");
        string full = Path.Combine(root, "idle.net11.0", "dump.dmp");
        string mini = Path.Combine(root, "idle.net11.0", "dump.mini.dmp");
        Assert.SkipUnless(File.Exists(mini), "The corpus has no minidump of idle.net11.0.");
        string output = Path.Combine(_folder, "diff.json");

        var (exitCode, _, _) = Run("diff", full, mini, full, "--json", "--output", output);

        Assert.Equal(CliApp.Incomplete, exitCode);
        DiffReport report = JsonSerializer.Deserialize(File.ReadAllText(output), AnalysisJsonContext.Default.DiffReport)!;
        Assert.Equal((DiffStatus.Partial, DiffVerdictKind.Inconclusive), (report.Status, report.Verdict.Kind));
        Assert.Equal([true, false, true], report.Dumps.Select(d => d.Compared));
        Assert.Equal(NotComparedReason.HeapNotInDump, report.Dumps[1].ReasonCode);
        Assert.StartsWith("It was not compared because the dump does not hold the whole managed heap", report.Dumps[1].Note, StringComparison.Ordinal);
        Assert.Contains("To compare it, take a full dump: ", report.Dumps[1].Note, StringComparison.Ordinal);
        Assert.Empty(report.Types.Items);
        Assert.Empty(report.Owners!.Items);
    }

    private string NotADump(string name)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, "not a dump");
        return path;
    }

    private static string[] SeriesSteps(string caseId)
    {
        string? root = Environment.GetEnvironmentVariable("DUMPMINER_CORPUS");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "Set DUMPMINER_CORPUS to a folder created by 'DumpMiner.Corpus generate'.");
        return [.. Enumerable.Range(1, 3).Select(step => Path.Combine(root, caseId, $"step{step}.dmp"))];
    }

    private static DiffReport Diff(string[] steps, params string[] options)
    {
        var (exitCode, output, error) = Run(["diff", .. steps, "--json", .. options]);
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.DiffReport)!;
    }

    // Records compare their lists by reference; the changes are compared by their JSON.
    private static string Json<T>(IEnumerable<T> items) =>
        string.Join('\n', items.Select(item => JsonSerializer.Serialize(item, typeof(T), AnalysisJsonContext.Default)));

    private static ErrorCode ErrorIn(string output) => JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error.Code;
}
