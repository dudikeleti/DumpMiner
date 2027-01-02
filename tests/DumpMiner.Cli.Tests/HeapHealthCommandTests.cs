// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>
/// Runs <c>types</c> and <c>objects</c> with liveness, generation and method tables, and <c>strings</c>, <c>sync-blocks</c>,
/// <c>verify-heap</c> and <c>out-of-memory</c>, on real dumps from the generated corpus; skipped when there is none.
/// </summary>
public sealed class HeapHealthCommandTests
{
    private const string Case = "deadlock.net11.0";

    // Where the sync block table comes from: the data access library, as SOS reads it. On macOS the CI runs read it
    // through the runtime's data descriptor, so either is taken there.
    private static readonly SyncBlockSource[] ReadSources = OperatingSystem.IsMacOS()
        ? [SyncBlockSource.DataAccessLibrary, SyncBlockSource.DataDescriptor]
        : [SyncBlockSource.DataAccessLibrary];

    [Fact]
    public void Live_and_dead_types_add_up_to_all_and_to_the_tally_of_the_heap()
    {
        string dump = CorpusDump(Case);

        TypeReport all = Types(dump, "--liveness", "all");
        TypeReport live = Types(dump);
        TypeReport dead = Types(dump, "--liveness", "dead");

        HeapTally tally = all.AllObjects!;
        Assert.Null(live.AllObjects);
        Assert.Equal(tally, dead.AllObjects);
        Assert.Equal((Liveness.All, Liveness.Live, Liveness.Dead), (all.Thresholds.Liveness, live.Thresholds.Liveness, dead.Thresholds.Liveness));
        Assert.Equal(new ObjectTally(live.Types!.Items.Sum(t => t.Count), live.Types.Items.Sum(t => t.Bytes)), tally.Live);
        Assert.Equal(new ObjectTally(dead.Types!.Items.Sum(t => t.Count), dead.Types.Items.Sum(t => t.Bytes)), tally.Dead);
        Assert.Equal(tally.Live.Count + tally.Dead.Count, all.Types!.Items.Sum(t => t.Count));
        Assert.All(all.Types.Items, t => Assert.Equal((t.Count, t.Bytes), (t.Live!.Count + t.Dead!.Count, t.Live.Bytes + t.Dead.Bytes)));
        Assert.All(live.Types.Items, t => Assert.Null(t.Live));
        Assert.True(tally.Free.Count > 0);
    }

    [Fact]
    public void The_generations_split_the_heap_and_each_counts_only_its_objects()
    {
        string dump = CorpusDump(Case);
        TypeReport all = Types(dump, "--liveness", "all");

        TypeReport[] parts = [.. ((string[])["gen0", "gen1", "gen2", "large", "pinned", "frozen"]).Select(g => Types(dump, "--liveness", "all", "--generation", g))];

        Assert.Equal(all.Types!.Items.Sum(t => t.Count), parts.Sum(p => p.Types!.Items.Sum(t => t.Count)));
        Assert.Equal(all.AllObjects!.Free.Count, parts.Sum(p => p.AllObjects!.Free.Count));
        Assert.Equal(ObjectGeneration.Pinned, parts[4].Thresholds.Generation);
        foreach (TypeReport part in parts)
        {
            Assert.Equal(part.AllObjects!.Live.Count + part.AllObjects.Dead.Count, part.Types!.Items.Sum(t => t.Count));
        }
    }

    [Fact]
    public void By_method_table_each_row_is_one_method_table_and_lists_the_objects_of_it()
    {
        string dump = CorpusDump(Case);
        TypeReport byName = Types(dump, "--liveness", "all");

        TypeReport byMethodTable = Types(dump, "--liveness", "all", "--by-method-table");

        LiveType[] rows = [.. byMethodTable.Types!.Items];
        Assert.True(byMethodTable.Thresholds.ByMethodTable);
        Assert.All(rows, t => Assert.StartsWith("0x", t.MethodTable, StringComparison.Ordinal));
        Assert.All(rows, t => Assert.False(string.IsNullOrEmpty(t.Module)));
        Assert.Equal(rows.Length, rows.Select(t => t.MethodTable).Distinct().Count());
        Assert.Equal(byName.Types!.Items.Sum(t => t.Count), rows.Sum(t => t.Count));
        Assert.All(byName.Types.Items, t => Assert.Null(t.MethodTable));

        LiveType strings = Assert.Single(rows, t => t.Type == "System.String");
        ObjectListReport objects = Objects(dump, "--method-table", strings.MethodTable!, "--liveness", "all", "--top", "0");
        Assert.Equal((strings.MethodTable, Liveness.All), (objects.MethodTable, objects.Liveness));
        Assert.Equal((strings.Count, strings.Bytes), (objects.Objects!.Total, objects.Objects.Bytes));
        Assert.Equal(strings.Live!.Count, objects.Objects.Items.Count(o => o.Live == true));
        Assert.All(objects.Objects.Items, o => Assert.Equal("System.String", o.Type));
    }

    [Fact]
    public void A_size_range_and_a_generation_select_the_objects()
    {
        string dump = CorpusDump(Case);
        HeapObject[] strings = [.. Objects(dump, "--type", "System.String", "--liveness", "dead", "--top", "0").Objects!.Items];

        ObjectListReport range = Objects(dump, "--type", "System.String", "--liveness", "dead", "--min-bytes", "40", "--max-bytes", "100", "--top", "0");
        ObjectListReport frozen = Objects(dump, "--type", "System.String", "--liveness", "dead", "--generation", "frozen", "--top", "0");

        Assert.Equal((40L, 100L), (range.MinBytes, range.MaxBytes));
        Assert.Equal(strings.Where(o => o.Size is >= 40 and <= 100), range.Objects!.Items);
        Assert.Equal(strings.Where(o => o.Generation == ObjectGeneration.Frozen), frozen.Objects!.Items);
        Assert.All(strings, o => Assert.False(o.Live));
        Assert.NotEmpty(range.Objects.Items);
        Assert.NotEmpty(frozen.Objects.Items);
    }

    [Fact]
    public void Duplicate_strings_waste_the_bytes_of_every_copy_but_one_and_hide_the_text_on_request()
    {
        string dump = CorpusDump(Case);

        StringReport report = Read(dump, "strings", AnalysisJsonContext.Default.StringReport, "--liveness", "all", "--top", "0");
        StringReport hidden = Read(dump, "strings", AnalysisJsonContext.Default.StringReport, "--liveness", "all", "--top", "0", "--max-length", "0");

        StringValue[] values = [.. report.Values!.Items];
        Assert.Equal((Liveness.All, 2, 100), (report.Thresholds.Liveness, report.Thresholds.MinCount, report.Thresholds.MaxLength));
        Assert.NotEmpty(values);
        Assert.All(values, v => Assert.True(v.Count >= 2));
        Assert.All(values, v => Assert.Equal(v.Bytes - (v.Bytes / v.Count), v.WastedBytes));
        Assert.Equal(values.OrderByDescending(v => v.WastedBytes), values);
        Assert.Equal(values.Length, values.Select(v => v.Hash).Distinct().Count());
        Assert.Equal(report.Strings!.WastedBytes, Read(dump, "strings", AnalysisJsonContext.Default.StringReport, "--liveness", "all", "--top", "0", "--min-count", "1").Values!.Items.Sum(v => v.WastedBytes));
        Assert.Equal(values.Skip(1).Take(2), Read(dump, "strings", AnalysisJsonContext.Default.StringReport, "--liveness", "all", "--skip", "1", "--top", "2").Values!.Items);
        Assert.All(hidden.Values!.Items, v => Assert.Null(v.Value));
        Assert.Equal(values.Select(v => (v.Hash, v.Length, v.Count)), hidden.Values.Items.Select(v => (v.Hash, v.Length, v.Count)));
    }

    [Fact]
    public void The_sync_block_table_holds_the_monitors_of_the_deadlock()
    {
        string dump = CorpusDump(Case);

        SyncBlockReport all = Read(dump, "sync-blocks", AnalysisJsonContext.Default.SyncBlockReport);
        SyncBlockReport held = Read(dump, "sync-blocks", AnalysisJsonContext.Default.SyncBlockReport, "--held-only");
        LockReport locks = Read(dump, "locks", AnalysisJsonContext.Default.LockReport);

        Assert.Equal(AnalysisStatus.Complete, all.Status);
        Assert.Contains(all.Source!.Value, ReadSources);
        Assert.Equal(all.Total, all.Entries!.Total);
        Assert.Equal(all.Entries.Items.Count(e => e.Held), all.Held);
        Assert.Equal(all.Entries.Items.Where(e => e.Held), held.Entries!.Items);
        Assert.Equal(all.Entries.Items.Skip(1), Read(dump, "sync-blocks", AnalysisJsonContext.Default.SyncBlockReport, "--skip", "1").Entries!.Items);
        Assert.Equal(
            locks.Locks.Items.Select(l => (l.LockObject.Address, l.Owner!.ManagedThreadId)).Order(),
            held.Entries.Items.Select(e => (e.Target!.Address, e.Owner!.Thread!.ManagedThreadId)).Order());
        // The data descriptor does not describe the count SOS prints as MonitorHeld.
        Assert.All(held.Entries.Items, e => Assert.Equal((all.Source == SyncBlockSource.DataAccessLibrary ? 1 : null, 1), (e.MonitorHeld, e.Waiting)));
        Assert.All(locks.Locks.Items, l => Assert.Equal(LockStorage.SyncBlock, l.State!.Storage));
    }

    [Fact]
    public void A_heap_without_corruption_says_how_much_was_checked()
    {
        string dump = CorpusDump(Case);

        HeapVerificationReport report = Read(dump, "verify-heap", AnalysisJsonContext.Default.HeapVerificationReport);
        var (exitCode, markdown, _) = Run("verify-heap", dump);

        Assert.Equal((AnalysisStatus.Complete, 0), (report.Status, report.Corruptions!.Total));
        Assert.Contains(report.SyncBlockSource!.Value, ReadSources);
        Assert.True(report.Objects > 0 && report.Segments > 0 && report.SyncBlocks > 0);
        Assert.Equal(CliApp.Success, exitCode);
        Assert.StartsWith("# Heap check of dump.dmp", markdown, StringComparison.Ordinal);
        Assert.Contains("No heap corruption found.", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void An_allocation_the_heap_could_not_commit_is_recorded()
    {
        string dump = CorpusDump("loh-fragmentation-oom.net11.0");
        OutOfMemoryReport failed = Read(dump, "out-of-memory", AnalysisJsonContext.Default.OutOfMemoryReport);
        var (_, markdown, _) = Run("out-of-memory", dump);

        OutOfMemoryRecord record = Assert.Single(failed.Records);
        // The runtime records no failure to get memory here, so it leaves the heap unrecorded; the 24 MiB array's size
        // says it was for the large object heap.
        Assert.Equal((OomReason.CantCommit, OomFailure.None, null), (record.Reason, record.Failure, record.LargeObjectHeap));
        Assert.True(record.AllocationBytes >= OutOfMemoryRecord.LargeObjectHeapThreshold);
        Assert.Contains("- Reason (cant commit): Didn't have enough memory to commit", markdown, StringComparison.Ordinal);
        Assert.Contains("on a heap the runtime did not record (by its size, the large object heap,", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("small object heap", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_healthy_heap_records_no_failed_allocation()
    {
        OutOfMemoryReport healthy = Read(CorpusDump(Case), "out-of-memory", AnalysisJsonContext.Default.OutOfMemoryReport);

        Assert.Equal((AnalysisStatus.Complete, 1), (healthy.Status, healthy.Heaps));
        Assert.Empty(healthy.Records);
    }

    [Theory]
    [InlineData("strings")]
    [InlineData("sync-blocks")]
    [InlineData("verify-heap")]
    public void A_dump_without_the_heap_gives_a_failed_report(string command)
    {
        var (exitCode, json, _) = Run(command, CorpusDump(Case, "dump.mini.dmp"), "--json");

        Assert.Equal(CliApp.Incomplete, exitCode);
        using JsonDocument report = JsonDocument.Parse(json);
        Assert.Equal("heap-not-in-dump", report.RootElement.GetProperty("reasonCode").GetString());
    }

    [Theory]
    [InlineData("types", "--generation", "gen3")]
    [InlineData("types", "--liveness", "reachable")]
    [InlineData("objects", "--max-bytes", "-1")]
    [InlineData("objects", "--method-table", "System.String")]
    [InlineData("strings", "--min-count", "0")]
    [InlineData("strings", "--max-length", "4097")]
    [InlineData("sync-blocks", "--top", "-1")]
    [InlineData("verify-heap", "--top", "-1")]
    [InlineData("verify-heap", "--skip", "-1")]
    public void A_bad_option_is_a_usage_error(string command, string option, string value)
    {
        string[] select = command == "objects" && option != "--method-table" ? ["--type", "System.String"] : [];
        var (exitCode, json, _) = Run([command, "missing.dmp", .. select, option, value, "--json"]);

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    [Theory]
    [InlineData("--type", "System.String", "--method-table", "0x1000")]
    [InlineData("--type", "System.String", "--min-bytes", "100", "--max-bytes", "99")]
    public void Objects_with_options_that_contradict_are_a_usage_error(params string[] options)
    {
        var (exitCode, _, _) = Run(["objects", "missing.dmp", .. options, "--json"]);

        Assert.Equal(CliApp.UsageError, exitCode);
    }

    private static TypeReport Types(string dump, params string[] options) =>
        Read(dump, "types", AnalysisJsonContext.Default.TypeReport, ["--top", "0", .. options]);

    private static ObjectListReport Objects(string dump, params string[] options) =>
        Read(dump, "objects", AnalysisJsonContext.Default.ObjectListReport, options);

    private static T Read<T>(string dump, string command, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, params string[] options)
    {
        var (exitCode, json, error) = Run([command, dump, "--json", .. options]);
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, type)!;
    }
}
