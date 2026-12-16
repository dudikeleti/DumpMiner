// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>object</c> on real dumps from the generated corpus; skipped when there is none.</summary>
public sealed class ObjectCommandTests
{
    // HeapGraph names each step's field from ClrMD's reference enumeration; the object reader reads fields one by one.
    // The two must agree on every step of every path the analysis cites.
    [Theory]
    [InlineData("event-handler-leak.net11.0")]
    [InlineData("event-handler-leak.net10.0")]
    [InlineData("singleton-event-leak.net11.0")]
    [InlineData("singleton-event-leak.net10.0")]
    [InlineData("loh-fragmentation.net11.0")]
    [InlineData("bounded-cache.net11.0")]
    public void Each_object_on_a_cited_path_references_the_next_by_the_named_field_or_an_element(string corpusCase)
    {
        string dump = CorpusDump(corpusCase);
        var (exitCode, json, error) = Run("analyze", dump, "--json");
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error);
        ObjectPathEvidence[] paths = [.. JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.AnalysisReport)!.Evidence.Values.OfType<ObjectPathEvidence>()];
        Assert.NotEmpty(paths);

        foreach (ObjectPathEvidence path in paths)
        {
            for (int i = 0; i < path.Steps.Count; i++)
            {
                PathStep step = path.Steps[i];
                ObjectReport report = Read(dump, step.Address, "--max-elements", "0");
                Assert.Equal((step.Address, step.Type), (report.Target!.Address, report.Target.Type));
                if (i + 1 == path.Steps.Count)
                {
                    continue;
                }

                PathStep next = path.Steps[i + 1];
                if (report.Elements is { } elements)
                {
                    Assert.Contains(elements.Items, e => e.Address == next.Address || (e.Fields ?? []).Any(f => f.Address == next.Address));
                }
                else if (next.Field is { } field)
                {
                    Assert.Contains(report.Fields!, f => f.Name == field && f.Address == next.Address && f.ObjectType == next.Type);
                }
                else
                {
                    // A path names no field for a reference held in a struct, which the report lists as field.inner.
                    Assert.Contains(report.Fields!, f => f.Address == next.Address);
                }
            }
        }
    }

    [Fact]
    public void A_dictionary_shows_its_count_and_entries_their_keys_and_values()
    {
        string dump = CorpusDump("dictionary-cache.net11.0");
        int sessions = Facts("dictionary-cache.net11.0")["entryCount"]!.GetValue<int>();
        string dictionary = CitedPaths(dump, "DM0101").Single().Steps[0].Address;

        ObjectReport report = Read(dump, dictionary);

        Assert.Null(report.Elements);
        Assert.Null(report.Text);
        Assert.Contains(report.Fields!, f => f is { Name: "_count", Kind: ObjectValueKind.Value } && f.Value == sessions.ToString(CultureInfo.InvariantCulture));
        ObjectField entries = Assert.Single(report.Fields!, f => f.Name == "_entries");
        Assert.Equal(ObjectValueKind.Reference, entries.Kind);

        // Nothing was removed, so the entries are in insertion order: session i has the ID i in hex.
        ObjectReport page = Read(dump, entries.Address!, "--element-offset", "1", "--max-elements", "2");
        Assert.True(page.Elements!.Total >= sessions);
        Assert.Equal(1, page.Elements.Skip);
        Assert.Equal([1, 2], page.Elements.Items.Select(e => e.Index));
        Assert.True(page.Elements.Truncated);
        ArrayElement second = page.Elements.Items[0];
        Assert.Equal(ObjectValueKind.Struct, second.Kind);
        ObjectField key = Assert.Single(second.Fields!, f => f.Name == "key");
        ObjectField value = Assert.Single(second.Fields!, f => f.Name == "value");
        Assert.Equal(("System.String", "DumpMiner.Corpus.Scenarios.Sessions.SessionState"), (key.ObjectType, value.ObjectType));

        ObjectReport text = Read(dump, key.Address!);
        Assert.Equal(new StringText(8, "00000001", Truncated: false), text.Text);
        Assert.Null(text.Fields);

        // SessionState.Id is a property, named after it rather than its backing field, and is the same string.
        ObjectReport session = Read(dump, value.Address!);
        Assert.Contains(session.Fields!, f => f.Name == "Id" && f.Address == key.Address);
        ObjectField payload = Assert.Single(session.Fields!, f => f.Name == "Payload");
        ObjectReport bytes = Read(dump, payload.Address!, "--max-elements", "3");
        Assert.Equal(("System.Byte", 2048, 3), (bytes.Elements!.ElementType, bytes.Elements.Total, bytes.Elements.Items.Count));
        Assert.All(bytes.Elements.Items, e => Assert.Equal((ObjectValueKind.Value, "0"), (e.Kind, e.Value)));

        // An offset past the end reads nothing, skips no more than the array holds, and nothing follows.
        ObjectReport past = Read(dump, payload.Address!, "--element-offset", "5000");
        Assert.Equal((2048, 2048, 0, false), (past.Elements!.Total, past.Elements.Skip, past.Elements.Items.Count, past.Elements.Truncated));
    }

    [Fact]
    public void A_long_string_is_cut_to_the_requested_length()
    {
        string dump = CorpusDump("dictionary-cache.net11.0");
        string dictionary = CitedPaths(dump, "DM0101").Single().Steps[0].Address;
        ObjectField entries = Read(dump, dictionary).Fields!.Single(f => f.Name == "_entries");
        string key = Read(dump, entries.Address!, "--max-elements", "1").Elements!.Items[0].Fields!.Single(f => f.Name == "key").Address!;

        Assert.Equal(new StringText(8, "000", Truncated: true), Read(dump, key, "--max-text", "3").Text);
        Assert.Equal(new StringText(8, "00000000", Truncated: false), Read(dump, key, "--max-text", "0").Text);
    }

    [Fact]
    public void An_address_inside_an_object_or_outside_the_heap_is_an_unknown_object()
    {
        string dump = CorpusDump("dictionary-cache.net11.0");
        ulong dictionary = ulong.Parse(CitedPaths(dump, "DM0101").Single().Steps[0].Address.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

        foreach (ulong address in (ulong[])[dictionary + 8, dictionary + 16, 0x1000])
        {
            var (exitCode, json, _) = Run("object", dump, $"0x{address:x}", "--json");

            Assert.Equal(CliApp.UsageError, exitCode);
            ErrorDetail error = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error;
            Assert.Equal(ErrorCode.UnknownObject, error.Code);
            Assert.Contains($"0x{address:x}", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_dump_without_the_heap_gives_a_failed_report_without_the_object()
    {
        var (exitCode, json, _) = Run("object", CorpusDump("dictionary-cache.net11.0", "dump.mini.dmp"), "0x1000", "--json");

        Assert.Equal(CliApp.Incomplete, exitCode);
        ObjectReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ObjectReport)!;
        Assert.Equal((AnalysisStatus.Failed, OutcomeReason.HeapNotInDump), (report.Status, report.ReasonCode));
        Assert.Equal((null, null, null, null), (report.Target, report.Fields, report.Elements, report.Text));
    }

    [Fact]
    public void The_markdown_report_shows_the_fields_as_a_table()
    {
        string dump = CorpusDump("dictionary-cache.net11.0");
        PathStep dictionary = CitedPaths(dump, "DM0101").Single().Steps[0];

        var (exitCode, markdown, _) = Run("object", dump, dictionary.Address);

        Assert.Equal(CliApp.Success, exitCode);
        Assert.Contains($" at {dictionary.Address}\n", markdown.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("| Offset | Field | Type | Value |", markdown, StringComparison.Ordinal);
        Assert.Contains(@"| \_count | System.Int32 |", markdown, StringComparison.Ordinal);
    }

    // The first object of each cited path is live. What dominates an object retains at least what it does, and what
    // the markdown says is what the JSON holds.
    [Theory]
    [InlineData("event-handler-leak.net11.0")]
    [InlineData("event-handler-leak.net10.0")]
    public void Retained_says_what_an_object_keeps_alive_and_what_keeps_it_alive(string corpusCase)
    {
        string dump = CorpusDump(corpusCase);
        var (exitCode, json, error) = Run("analyze", dump, "--json");
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error);
        PathStep last = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.AnalysisReport)!.Evidence.Values.OfType<ObjectPathEvidence>().First().Steps[^1];

        ObjectReport report = Read(dump, last.Address, "--retained");

        ObjectRetained retained = report.Retained!;
        Assert.True(retained.Live);
        Assert.InRange(retained.Bytes, report.Target!.Size, long.MaxValue);
        Assert.InRange(retained.Objects, 1, long.MaxValue);
        Assert.True(retained.Dominator is null != retained.Root is null, "Exactly one of dominator and root says what keeps it alive.");
        if (retained.Dominator is { } dominator)
        {
            Assert.InRange(Read(dump, dominator.Address, "--retained").Retained!.Bytes, retained.Bytes + 1, long.MaxValue);
        }

        Assert.Null(Read(dump, last.Address).Retained);
        var (_, markdown, _) = Run("object", dump, last.Address, "--retained");
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $" in {retained.Objects:N0} objects, kept alive "), markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Save_writes_the_object_to_a_new_file_and_never_replaces_one()
    {
        string dump = CorpusDump("event-handler-leak.net11.0");
        var (_, analysis, _) = Run("analyze", dump, "--json");
        string address = JsonSerializer.Deserialize(analysis, AnalysisJsonContext.Default.AnalysisReport)!.Evidence.Values.OfType<ObjectPathEvidence>().First().Steps[^1].Address;
        DirectoryInfo folder = Directory.CreateTempSubdirectory("dumpminer-cli-save-");
        try
        {
            string file = Path.Combine(folder.FullName, "object.bin");

            ObjectReport report = Read(dump, address, "--save", file);
            var (markdownExit, markdown, _) = Run("object", dump, address, "--save", Path.Combine(folder.FullName, "again.bin"));
            var (replaceExit, replace, _) = Run("object", dump, address, "--save", file, "--json");
            var (rawExit, raw, _) = Run("object", dump, address, "--raw", "--json");
            var (sameExit, same, _) = Run("object", dump, address, "--save", Path.Combine(folder.FullName, "same.bin"), "--output", Path.Combine(folder.FullName, "same.bin"), "--json");

            Assert.Equal((file, SavedContent.Memory, report.Target!.Size), (report.Saved!.Path, report.Saved.Content, report.Saved.Bytes));
            Assert.Equal(report.Target.Size, new FileInfo(file).Length);
            Assert.Null(Read(dump, address).Saved);
            Assert.Equal(CliApp.Success, markdownExit);
            Assert.Contains($"- Saved: {report.Target.Size:N0} bytes of its memory as the heap stores it, header word first to ", markdown, StringComparison.Ordinal);
            Assert.Equal((CliApp.UsageError, ErrorCode.OutputNotWritable), (replaceExit, ErrorIn(replace)));
            Assert.Equal(report.Target.Size, new FileInfo(file).Length);
            Assert.Equal((CliApp.UsageError, ErrorCode.InvalidArguments), (rawExit, ErrorIn(raw)));
            Assert.Equal((CliApp.UsageError, ErrorCode.InvalidArguments), (sameExit, ErrorIn(same)));
            Assert.False(File.Exists(Path.Combine(folder.FullName, "same.bin")));
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        static ErrorCode ErrorIn(string json) => JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code;
    }

    [Fact]
    public void Compare_objects_compares_two_objects_and_names_an_address_where_none_starts()
    {
        string dump = CorpusDump("event-handler-leak.net11.0");
        var (_, analysis, _) = Run("analyze", dump, "--json");
        string address = JsonSerializer.Deserialize(analysis, AnalysisJsonContext.Default.AnalysisReport)!.Evidence.Values.OfType<ObjectPathEvidence>().First().Steps[^1].Address;

        var (jsonExit, json, _) = Run("compare-objects", dump, address, address, "--json");
        var (markdownExit, markdown, _) = Run("compare-objects", dump, address, address);
        var (unknownExit, unknown, _) = Run("compare-objects", dump, address, "0x1000", "--json");
        var (malformedExit, malformed, _) = Run("compare-objects", dump, "1000", address, "--json");

        ObjectComparison comparison = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ObjectComparison)!;
        Assert.Equal(CliApp.Success, jsonExit);
        Assert.Equal((true, true, 0L), (comparison.SameType, comparison.Equal, comparison.Differences));
        Assert.Equal(CliApp.Success, markdownExit);
        Assert.Contains("- Result: equal (same type)", markdown, StringComparison.Ordinal);
        Assert.Equal((CliApp.UsageError, ErrorCode.UnknownObject), (unknownExit, JsonSerializer.Deserialize(unknown, AnalysisJsonContext.Default.ErrorReport)!.Error.Code));
        Assert.Equal((CliApp.UsageError, ErrorCode.InvalidArguments), (malformedExit, JsonSerializer.Deserialize(malformed, AnalysisJsonContext.Default.ErrorReport)!.Error.Code));
    }

    [Theory]
    [InlineData("1000")]
    [InlineData("0x")]
    [InlineData("0x12345678901234567")]
    [InlineData("0xzz")]
    public void An_address_that_is_not_0x_and_hex_digits_is_a_usage_error(string address)
    {
        var (exitCode, json, _) = Run("object", "missing.dmp", address, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    private static ObjectReport Read(string dump, string address, params string[] options)
    {
        var (exitCode, json, error) = Run(["object", dump, address, "--json", .. options]);
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ObjectReport)!;
    }

    private static JsonNode Facts(string corpusCase) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(CorpusDump(corpusCase))!, "labels.json")))!["facts"]!;
}
