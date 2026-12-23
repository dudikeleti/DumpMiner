// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Diff;
using DumpMiner.Dumps;
using DumpMiner.Engine;
using DumpMiner.Memory;
using DumpMiner.Modules;
using DumpMiner.Symbols;

namespace DumpMiner.Tests.Mcp;

/// <summary>The engine host protocol through a real <c>dumpminer engine</c> process.</summary>
public sealed class EngineTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_engine_says_what_it_is()
    {
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);

        EngineInfo info = await engine.RequestAsync(EngineProtocol.Initialize, new Empty(), EngineJsonContext.Default.Empty, EngineJsonContext.Default.EngineInfo, null, Cancellation);

        Assert.Equal(EngineInfo.Current, info with { Methods = EngineInfo.Current.Methods });
        Assert.Equal(EngineProtocol.Methods, info.Methods);
    }

    [Fact]
    public async Task An_engine_lists_every_method_it_serves()
    {
        string[] defined =
        [
            .. typeof(EngineProtocol).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(static f => f.IsLiteral && f.Name != nameof(EngineProtocol.Version)).Select(static f => f.GetRawConstantValue()).OfType<string>()
                .Where(static name => name.All(static c => char.IsAsciiLetterLower(c) || c == '-')),
        ];
        Assert.Equal(defined.Order(StringComparer.Ordinal), EngineProtocol.Methods.Order(StringComparer.Ordinal));

        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
        foreach (string method in EngineProtocol.Methods)
        {
            Exception? refused = await Record.ExceptionAsync(() => engine.RequestAsync(method, new Empty(), EngineJsonContext.Default.Empty, EngineJsonContext.Default.Empty, null, Cancellation));

            // Without a dump or parameters most fail, but not as a method that does not exist.
            Assert.DoesNotContain("There is no method", refused?.Message ?? string.Empty, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Opening_a_missing_dump_fails_with_dump_not_found()
    {
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);

        var error = await Assert.ThrowsAsync<EngineException>(() => Open(engine, Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.dmp")));

        Assert.Equal(ErrorCode.DumpNotFound, error.Error.Code);
        Assert.False(engine.HasEnded);
    }

    [Fact]
    public async Task A_request_before_open_fails_and_the_engine_keeps_serving()
    {
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);

        var error = await Assert.ThrowsAsync<EngineException>(() => engine.RequestAsync(EngineProtocol.Analyze, new AnalyzeRequest(), EngineJsonContext.Default.AnalyzeRequest, AnalysisJsonContext.Default.AnalysisReport, null, Cancellation));
        Assert.Equal(ErrorCode.InvalidArguments, error.Error.Code);

        await engine.RequestAsync(EngineProtocol.Initialize, new Empty(), EngineJsonContext.Default.Empty, EngineJsonContext.Default.EngineInfo, null, Cancellation);
    }

    [Fact]
    public async Task Closing_its_dump_lets_an_engine_open_another()
    {
        string[] dumps = [.. CorpusToolTests.CorpusDumps().Take(2)];
        Assert.SkipWhen(dumps.Length < 2, $"Set {CorpusToolTests.CorpusVariable} to a folder created by 'DumpMiner.Corpus generate'.");
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
        await Open(engine, dumps[0]);
        ThreadReport firstThreads = await Threads(engine);
        LockReport firstLocks = await Locks(engine);
        TypeReport firstTypes = await Types(engine, new TypeOptions());
        RetainedReport firstRetained = await Retained(engine, new RetainedOptions { Top = 1 });
        HeapCensus firstCensus = await Census(engine, owners: false);
        ObjectListReport firstObjects = await Objects(engine, new ObjectListOptions { Type = "System.String", Top = 1 });

        var refused = await Assert.ThrowsAsync<EngineException>(() => Open(engine, dumps[1]));
        await Close(engine);
        DumpInfo second = await Open(engine, dumps[1]);
        AnalysisReport report = await engine.RequestAsync(EngineProtocol.Analyze, new AnalyzeRequest { Rules = ["DM0001"] }, EngineJsonContext.Default.AnalyzeRequest, AnalysisJsonContext.Default.AnalysisReport, null, Cancellation);
        ThreadReport secondThreads = await Threads(engine);
        LockReport secondLocks = await Locks(engine);
        TypeReport secondTypes = await Types(engine, new TypeOptions());
        RetainedReport secondRetained = await Retained(engine, new RetainedOptions { Top = 1 });
        HeapCensus secondCensus = await Census(engine, owners: false);
        ObjectListReport secondObjects = await Objects(engine, new ObjectListOptions { Type = "System.String", Top = 1 });

        Assert.Equal(ErrorCode.InvalidArguments, refused.Error.Code);
        Assert.Equal(Path.GetFullPath(dumps[1]), second.Dump.Path);
        Assert.Equal(Path.GetFullPath(dumps[1]), report.Dump.Path);
        Assert.Equal((Path.GetFullPath(dumps[0]), Path.GetFullPath(dumps[1])), (firstThreads.Dump.Path, secondThreads.Dump.Path));
        Assert.Equal((Path.GetFullPath(dumps[0]), Path.GetFullPath(dumps[1])), (firstLocks.Dump.Path, secondLocks.Dump.Path));
        Assert.Equal((Path.GetFullPath(dumps[0]), Path.GetFullPath(dumps[1])), (firstTypes.Dump.Path, secondTypes.Dump.Path));
        Assert.Equal((Path.GetFullPath(dumps[0]), Path.GetFullPath(dumps[1])), (firstRetained.Dump.Path, secondRetained.Dump.Path));
        Assert.Equal((Path.GetFullPath(dumps[0]), Path.GetFullPath(dumps[1])), (firstCensus.Dump.Path, secondCensus.Dump.Path));
        Assert.Equal((Path.GetFullPath(dumps[0]), Path.GetFullPath(dumps[1])), (firstObjects.Dump.Path, secondObjects.Dump.Path));
    }

    [Fact]
    public async Task Threads_before_open_fail_and_the_engine_keeps_serving()
    {
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);

        var error = await Assert.ThrowsAsync<EngineException>(() => Threads(engine));

        Assert.Equal(ErrorCode.InvalidArguments, error.Error.Code);
        await Close(engine);
    }

    [Fact]
    public async Task Types_list_one_census_with_each_request_s_options()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
        var beforeOpen = await Assert.ThrowsAsync<EngineException>(() => Types(engine, new TypeOptions()));
        await Open(engine, dump);

        TypeReport all = await Types(engine, new TypeOptions { Top = 0 });
        TypeReport strings = await Types(engine, new TypeOptions { Top = 1, NameContains = "STRING" });
        TypeReport page = await Types(engine, new TypeOptions { Skip = 2, Top = 3 });
        var negative = await Assert.ThrowsAsync<EngineException>(() => Types(engine, new TypeOptions { MinBytes = -1 }));
        var negativeSkip = await Assert.ThrowsAsync<EngineException>(() => Types(engine, new TypeOptions { Skip = -1 }));

        Assert.Equal(ErrorCode.InvalidArguments, beforeOpen.Error.Code);
        Assert.Equal((ErrorCode.InvalidArguments, ErrorCode.InvalidArguments), (negative.Error.Code, negativeSkip.Error.Code));
        Assert.Equal(all.Types!.Items.Skip(2).Take(3), page.Types!.Items);
        Assert.Equal((all.Types.Total, 2, all.Types.Total > 5), (page.Types.Total, page.Types.Skip, page.Types.Truncated));
        Assert.Equal(all.Heap, strings.Heap);
        Assert.Equal(all.Timing, strings.Timing);
        Assert.Equal(all.Types!.Items.Where(t => t.Type.Contains("string", StringComparison.OrdinalIgnoreCase)).Take(1), strings.Types!.Items);
        Assert.Equal(all.Heap!.TypeCount, all.Types.Total);
    }

    [Fact]
    public async Task Objects_of_a_type_are_listed_from_one_walk_per_type_as_the_library_lists_them()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
        var beforeOpen = await Assert.ThrowsAsync<EngineException>(() => Objects(engine, new ObjectListOptions { Type = "System.String" }));
        await Open(engine, dump);

        LiveType[] types = [.. (await Types(engine, new TypeOptions { Top = 2 })).Types!.Items];
        ObjectListReport all = await Objects(engine, new ObjectListOptions { Type = types[0].Type, Top = 0 });
        ObjectListReport page = await Objects(engine, new ObjectListOptions { Type = types[0].Type, Skip = 1, Top = 2 });
        ObjectListReport other = await Objects(engine, new ObjectListOptions { Type = types[1].Type, Top = 1 });
        ObjectListReport none = await Objects(engine, new ObjectListOptions { Type = "No.Such.Type" });
        ObjectListReport again = await Objects(engine, new ObjectListOptions { Type = types[0].Type, Top = 0 });
        var empty = await Assert.ThrowsAsync<EngineException>(() => Objects(engine, new ObjectListOptions { Type = "" }));
        var negative = await Assert.ThrowsAsync<EngineException>(() => Objects(engine, new ObjectListOptions { Type = types[0].Type, Skip = -1 }));
        ObjectListReport expected;
        using (var session = DumpSession.Open(dump, cancellationToken: Cancellation))
        {
            expected = ObjectListReport.Read(session, new ObjectListOptions { Type = types[0].Type, Top = 0 }, Cancellation);
        }

        Assert.All([beforeOpen, empty, negative], error => Assert.Equal(ErrorCode.InvalidArguments, error.Error.Code));
        Assert.Equal(
            JsonSerializer.Serialize(expected with { Tool = all.Tool, Dump = all.Dump, Timing = all.Timing }, AnalysisJsonContext.Default.ObjectListReport),
            JsonSerializer.Serialize(all, AnalysisJsonContext.Default.ObjectListReport));
        Assert.Equal((types[0].Count, types[0].Bytes, false), (all.Objects!.Total, all.Objects.Bytes, all.Objects.Truncated));
        Assert.Equal(all.Objects.Items.OrderByDescending(o => o.Size).ThenBy(o => Convert.ToUInt64(o.Address, 16)), all.Objects.Items);

        // A page of the same type reuses the walk; another type walks again.
        Assert.Equal(all.Timing, page.Timing);
        Assert.Equal((1, all.Objects.Total > 3), (page.Objects!.Skip, page.Objects.Truncated));
        Assert.Equal(all.Objects.Items.Skip(1).Take(2), page.Objects.Items);
        Assert.Equal((types[1].Type, types[1].Count), (other.Type, other.Objects!.Total));
        Assert.Equal((0L, 0L), (none.Objects!.Total, none.Objects.Bytes));
        Assert.Empty(none.Objects.Items);

        // Only the last type's list is kept, so the first type walks again, and lists the same objects.
        Assert.NotEqual(all.Timing, again.Timing);
        Assert.Equal(
            JsonSerializer.Serialize(all with { Timing = again.Timing }, AnalysisJsonContext.Default.ObjectListReport),
            JsonSerializer.Serialize(again, AnalysisJsonContext.Default.ObjectListReport));
    }

    [Fact]
    public async Task A_query_is_answered_as_the_library_answers_it_and_its_pages_need_one_walk()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        var lengths = new HeapQuery { From = new HeapQuerySource { Type = "System.String" }, GroupBy = ["length()"] };
        var texts = new HeapQuery { From = new HeapQuerySource { Type = "System.String" }, Show = ["value()"], OrderBy = "length()" };
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
        var beforeOpen = await Assert.ThrowsAsync<EngineException>(() => Query(engine, new QueryRequest { Query = lengths }));
        await Open(engine, dump);

        HeapQueryReport all = await Query(engine, new QueryRequest { Query = lengths, Top = 0 });
        HeapQueryReport page = await Query(engine, new QueryRequest { Query = lengths, Skip = 1, Top = 2 });
        HeapQueryReport longest = await Query(engine, new QueryRequest { Query = texts, Top = 1, MaxTextLength = 5 });
        HeapQueryReport withheld = await Query(engine, new QueryRequest { Query = texts, Top = 1, WithholdText = true });
        FieldListReport fields = await Fields(engine, new FieldListOptions { Type = "System.Exception", Derived = true });
        var negative = await Assert.ThrowsAsync<EngineException>(() => Query(engine, new QueryRequest { Query = lengths, Skip = -1 }));
        var negativeLength = await Assert.ThrowsAsync<EngineException>(() => Query(engine, new QueryRequest { Query = texts, MaxTextLength = -1 }));
        var noField = await Assert.ThrowsAsync<EngineException>(() => Query(engine, new QueryRequest { Query = lengths with { GroupBy = ["Missing"] } }));
        var noPath = await Assert.ThrowsAsync<EngineException>(() => Fields(engine, new FieldListOptions { Type = "System.Exception", Derived = true, Path = "Missing" }));
        var compared = await Assert.ThrowsAsync<EngineException>(() => Query(engine, new QueryRequest { Query = lengths with { Where = [HeapQueryCondition.Read("value() contains a")] }, WithholdText = true }));
        HeapQueryReport expected;
        FieldListReport expectedFields;
        using (var session = DumpSession.Open(dump, cancellationToken: Cancellation))
        {
            expected = HeapQueryReport.Read(session, lengths, new HeapQueryOptions { Top = 0 }, Cancellation);
            expectedFields = FieldListReport.Read(session, new FieldListOptions { Type = "System.Exception", Derived = true }, Cancellation);
        }

        Assert.All([beforeOpen, negative, negativeLength, noField, noPath, compared], error => Assert.Equal(ErrorCode.InvalidArguments, error.Error.Code));
        Assert.Equal((null, HeapQueryOptions.WithheldHint), (noField.Error.Hint, compared.Error.Hint));
        Assert.Equal(
            JsonSerializer.Serialize(expected with { Tool = all.Tool, Dump = all.Dump, Timing = all.Timing }, AnalysisJsonContext.Default.HeapQueryReport),
            JsonSerializer.Serialize(all, AnalysisJsonContext.Default.HeapQueryReport));
        Assert.Equal(
            JsonSerializer.Serialize(expectedFields with { Tool = fields.Tool, Dump = fields.Dump, Timing = fields.Timing }, AnalysisJsonContext.Default.FieldListReport),
            JsonSerializer.Serialize(fields, AnalysisJsonContext.Default.FieldListReport));

        Assert.Equal(all.Timing, page.Timing);
        Assert.Equal(all.Result!.Groups!.Items.Skip(1).Take(2).Select(static g => g.Example), page.Result!.Groups!.Items.Select(static g => g.Example));
        HeapQueryValue text = longest.Result!.Objects!.Items[0].Values[0];
        Assert.Equal(5, text.Text!.Length);
        Assert.Equal(text with { Text = null }, withheld.Result!.Objects!.Items[0].Values[0]);
        Assert.Equal(longest.Result.Objects.Items[0].Address, withheld.Result.Objects.Items[0].Address);
    }

    [Fact]
    public async Task An_object_request_reads_what_the_library_reads_and_rejects_what_is_not_an_object()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
        var beforeOpen = await Assert.ThrowsAsync<EngineException>(() => ReadObject(engine, new ObjectRequest { Address = "0x1000" }));
        await Open(engine, dump);
        ulong address;
        ObjectReport expected;
        using (var session = DumpSession.Open(dump, cancellationToken: Cancellation))
        {
            address = session.Runtime!.Heap.EnumerateObjects().First(o => o.Type?.IsArray == true && o.AsArray().Length > 3).Address;
            expected = ObjectReport.Read(session, address, new ObjectOptions { ElementOffset = 1, MaxElements = 2 }, Cancellation);
        }

        ObjectReport actual = await ReadObject(engine, new ObjectRequest { Address = $"0x{address:X}", ElementOffset = 1, MaxElements = 2 });
        var inside = await Assert.ThrowsAsync<EngineException>(() => ReadObject(engine, new ObjectRequest { Address = $"0x{address + 8:x}" }));
        var malformed = await Assert.ThrowsAsync<EngineException>(() => ReadObject(engine, new ObjectRequest { Address = "1000" }));
        var negative = await Assert.ThrowsAsync<EngineException>(() => ReadObject(engine, new ObjectRequest { Address = "0x1000", MaxElements = -1 }));

        Assert.Equal(ErrorCode.InvalidArguments, beforeOpen.Error.Code);
        Assert.Equal(
            JsonSerializer.Serialize(expected with { Tool = actual.Tool, Dump = actual.Dump }, AnalysisJsonContext.Default.ObjectReport),
            JsonSerializer.Serialize(actual, AnalysisJsonContext.Default.ObjectReport));
        Assert.Equal([1, 2], actual.Elements!.Items.Select(e => e.Index));
        Assert.Equal((ErrorCode.UnknownObject, ObjectReport.AddressHint), (inside.Error.Code, inside.Error.Hint));
        Assert.Equal((ErrorCode.InvalidArguments, ErrorCode.InvalidArguments), (malformed.Error.Code, negative.Error.Code));
    }

    [Fact]
    public async Task A_decompile_request_writes_what_the_library_writes_and_refuses_a_module()
    {
        string dump = CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == "deadlock.net11.0") ?? throw CorpusToolTests.SkipNoCorpus();
        const string Type = "DumpMiner.Corpus.Scenarios.DeadlockScenario";
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
        var beforeOpen = await Assert.ThrowsAsync<EngineException>(() => Decompile(engine, new DecompileRequest { Target = Type }));
        await Open(engine, dump);
        DecompileReport expected;
        using (var session = DumpSession.Open(dump, cancellationToken: Cancellation))
        {
            expected = DecompileReport.Read(session, Type, new DecompileOptions { WithholdStrings = true }, Cancellation);
        }

        DecompileReport actual = await Decompile(engine, new DecompileRequest { Target = Type, WithholdStrings = true });
        var module = await Assert.ThrowsAsync<EngineException>(() => Decompile(engine, new DecompileRequest { Target = "DumpMiner.Corpus.dll" }));
        var noType = await Assert.ThrowsAsync<EngineException>(() => Decompile(engine, new DecompileRequest { Target = "DumpMiner.Corpus.Scenarios.NoSuchType" }));
        var noMethod = await Assert.ThrowsAsync<EngineException>(() => Decompile(engine, new DecompileRequest { Target = "0x10" }));

        Assert.Equal(ErrorCode.InvalidArguments, beforeOpen.Error.Code);
        Assert.Equal(
            JsonSerializer.Serialize(expected with { Tool = actual.Tool, Dump = actual.Dump }, AnalysisJsonContext.Default.DecompileReport),
            JsonSerializer.Serialize(actual, AnalysisJsonContext.Default.DecompileReport));
        Assert.True(actual.WithheldStrings > 0);
        Assert.Equal(ErrorCode.InvalidArguments, module.Error.Code);
        Assert.Equal((ErrorCode.UnknownType, DecompileReport.TargetHint), (noType.Error.Code, noType.Error.Hint));
        Assert.Equal((ErrorCode.UnknownMethod, MethodReport.AddressHint), (noMethod.Error.Code, noMethod.Error.Hint));
    }

    [Fact]
    public async Task A_metadata_request_reads_what_the_library_reads_and_refuses_a_method()
    {
        string dump = CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == "deadlock.net11.0") ?? throw CorpusToolTests.SkipNoCorpus();
        const string Module = "DumpMiner.Corpus.dll";
        const string Account = "DumpMiner.Corpus.Scenarios.Banking.Account";
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
        var beforeOpen = await Assert.ThrowsAsync<EngineException>(() => Metadata(engine, new MetadataRequest { Target = Module }));
        await Open(engine, dump);
        MetadataReport expected;
        using (var session = DumpSession.Open(dump, cancellationToken: Cancellation))
        {
            expected = MetadataReport.Read(session, Module, new MetadataOptions { Name = "Banking", Skip = 1, Top = 1, WithholdStrings = true }, Cancellation);
        }

        MetadataReport actual = await Metadata(engine, new MetadataRequest { Target = Module, Name = "Banking", Skip = 1, Top = 1, WithholdStrings = true });
        MetadataReport whole = await Metadata(engine, new MetadataRequest { Target = $"{Module}!{Account}" });
        MetadataReport members = await Metadata(engine, new MetadataRequest { Target = $"{Module}!{Account}", MemberSkip = 2, MemberTop = 3 });
        var negativeMembers = await Assert.ThrowsAsync<EngineException>(() => Metadata(engine, new MetadataRequest { Target = $"{Module}!{Account}", MemberTop = -1 }));
        var method = await Assert.ThrowsAsync<EngineException>(() => Metadata(engine, new MetadataRequest { Target = "0x10" }));
        var noType = await Assert.ThrowsAsync<EngineException>(() => Metadata(engine, new MetadataRequest { Target = "DumpMiner.Corpus.Scenarios.NoSuchType" }));
        var negative = await Assert.ThrowsAsync<EngineException>(() => Metadata(engine, new MetadataRequest { Target = Module, Skip = -1 }));

        Assert.Equal(ErrorCode.InvalidArguments, beforeOpen.Error.Code);
        Assert.Equal(
            JsonSerializer.Serialize(expected with { Tool = actual.Tool, Dump = actual.Dump }, AnalysisJsonContext.Default.MetadataReport),
            JsonSerializer.Serialize(actual, AnalysisJsonContext.Default.MetadataReport));
        Assert.Single(actual.Types!.Items);
        Assert.True(actual.WithheldStrings > 0);
        Assert.Equal(ErrorCode.InvalidArguments, method.Error.Code);
        Assert.Equal((ErrorCode.UnknownType, DecompileReport.TargetHint), (noType.Error.Code, noType.Error.Hint));
        Assert.Equal((ErrorCode.InvalidArguments, ErrorCode.InvalidArguments), (negative.Error.Code, negativeMembers.Error.Code));

        // A type's members are paged as one list, fields first; the type itself is the same on every page.
        MetadataType all = whole.Type!;
        MetadataType page = members.Type!;
        string[] names = [.. all.Members.Fields.Select(f => f.Name), .. all.Members.Methods.Select(m => m.Name), .. all.Members.Properties.Select(p => p.Name), .. all.Members.Events.Select(e => e.Name), .. all.Members.NestedTypes.Select(n => n.Name)];
        Assert.Equal((names.Length, 0, false), (all.Members.Total, all.Members.Skip, all.Members.Truncated));
        Assert.Equal((names.Length, 2, names.Length > 5), (page.Members.Total, page.Members.Skip, page.Members.Truncated));
        Assert.Equal(names.Skip(2).Take(3), [.. page.Members.Fields.Select(f => f.Name), .. page.Members.Methods.Select(m => m.Name), .. page.Members.Properties.Select(p => p.Name), .. page.Members.Events.Select(e => e.Name), .. page.Members.NestedTypes.Select(n => n.Name)]);
        Assert.Equal((all.Token, all.MethodTable), (page.Token, page.MethodTable));
    }

    [Fact]
    public async Task Usages_match_the_library_and_a_page_leaves_places_out()
    {
        string dump = CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == "deadlock.net11.0") ?? throw CorpusToolTests.SkipNoCorpus();
        const string account = "DumpMiner.Corpus.dll!DumpMiner.Corpus.Scenarios.Banking.Account.";
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
        var beforeOpen = await Assert.ThrowsAsync<EngineException>(() => Usages(engine, new UsagesRequest { Target = account + "Guard" }));
        await Open(engine, dump);
        MemberUsageReport expected;
        using (var session = DumpSession.Open(dump, cancellationToken: Cancellation))
        {
            expected = MemberUsageReport.Read(session, account + "Balance", new MemberUsageOptions(), Cancellation);
        }

        MemberUsageReport actual = await Usages(engine, new UsagesRequest { Target = account + "Balance" });
        MemberUsageReport rest = await Usages(engine, new UsagesRequest { Target = account + "Balance", Skip = 1, Top = 1 });
        var noType = await Assert.ThrowsAsync<EngineException>(() => Usages(engine, new UsagesRequest { Target = "DumpMiner.Corpus.Scenarios.NoSuchType.Balance" }));
        var noMember = await Assert.ThrowsAsync<EngineException>(() => Usages(engine, new UsagesRequest { Target = account + "Color" }));
        var noMethod = await Assert.ThrowsAsync<EngineException>(() => Usages(engine, new UsagesRequest { Target = "0x10" }));
        var negative = await Assert.ThrowsAsync<EngineException>(() => Usages(engine, new UsagesRequest { Target = account + "Balance", Skip = -1 }));

        Assert.Equal(
            JsonSerializer.Serialize(expected with { Tool = actual.Tool, Dump = actual.Dump }, AnalysisJsonContext.Default.MemberUsageReport),
            JsonSerializer.Serialize(actual, AnalysisJsonContext.Default.MemberUsageReport));
        MemberSets sets = actual.Members![0].Sets!;
        Assert.True(sets.Total > 1, $"{sets.Total} places set it.");
        MemberSets page = rest.Members![0].Sets!;
        Assert.Equal((sets.Total, 1), (page.Total, page.Skip));
        Assert.Equal([sets.Items[1]], page.Items);
        Assert.Equal(
            [ErrorCode.InvalidArguments, ErrorCode.UnknownType, ErrorCode.InvalidArguments, ErrorCode.UnknownMethod, ErrorCode.InvalidArguments],
            ((EngineException[])[beforeOpen, noType, noMember, noMethod, negative]).Select(static e => e.Error.Code));
        Assert.Equal(MemberUsageReport.TargetHint, noType.Error.Hint);
    }

    [Fact]
    public async Task Locks_and_segments_are_read_once_and_listed_a_page_at_a_time_as_the_library_lists_them()
    {
        string dump = CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == "deadlock-three-way.net11.0") ?? throw CorpusToolTests.SkipNoCorpus();
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
        await Open(engine, dump);
        LockReport expectedLocks;
        SegmentReport expectedSegments;
        using (var session = DumpSession.Open(dump, cancellationToken: Cancellation))
        {
            expectedLocks = LockReport.Read(session, new LockOptions { Skip = 1, Top = 1 }, Cancellation);
            expectedSegments = SegmentReport.Read(session, new SegmentOptions { Skip = 2, Top = 2 });
        }

        LockReport allLocks = await Locks(engine);
        LockReport locks = await Locks(engine, new LockOptions { Skip = 1, Top = 1 });
        SegmentReport allSegments = await Segments(engine, new SegmentOptions());
        SegmentReport segments = await Segments(engine, new SegmentOptions { Skip = 2, Top = 2 });
        var negative = await Assert.ThrowsAsync<EngineException>(() => Locks(engine, new LockOptions { Top = -1 }));
        var negativeSegments = await Assert.ThrowsAsync<EngineException>(() => Segments(engine, new SegmentOptions { Skip = -1 }));

        Assert.Equal(
            JsonSerializer.Serialize(expectedLocks with { Tool = locks.Tool, Dump = locks.Dump }, AnalysisJsonContext.Default.LockReport),
            JsonSerializer.Serialize(locks, AnalysisJsonContext.Default.LockReport));
        Assert.Equal(
            JsonSerializer.Serialize(expectedSegments with { Tool = segments.Tool, Dump = segments.Dump }, AnalysisJsonContext.Default.SegmentReport),
            JsonSerializer.Serialize(segments, AnalysisJsonContext.Default.SegmentReport));
        Assert.Equal(((3, 0, false), (3, 1, true)), ((allLocks.Locks.Total, allLocks.Locks.Skip, allLocks.Locks.Truncated), (locks.Locks.Total, locks.Locks.Skip, locks.Locks.Truncated)));
        Assert.Equal(allLocks.Locks.Items[1].LockObject, Assert.Single(locks.Locks.Items).LockObject);
        Assert.Equal(allSegments.Segments.Items.Skip(2).Take(2), segments.Segments.Items);
        Assert.Equal((ErrorCode.InvalidArguments, ErrorCode.InvalidArguments), (negative.Error.Code, negativeSegments.Error.Code));
    }

    [Fact]
    public async Task A_roots_request_finds_what_the_library_finds()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
        await Open(engine, dump);
        ulong[] addresses;
        RootPathReport[] expected;
        using (var session = DumpSession.Open(dump, cancellationToken: Cancellation))
        {
            // Two objects that roots reach and, when the first objects hold one, one that none reaches.
            using RootIndex index = RootIndex.Build(session, Cancellation);
            var picked = new List<(ulong Address, RootPathReport Report)>();
            foreach (var obj in session.Runtime!.Heap.EnumerateObjects().Where(o => o.IsValid && !o.IsFree).Take(2000))
            {
                RootPathReport report = index.Find(obj.Address, new RootPathOptions { MaxPaths = 2, MaxSteps = 4 }, Cancellation);
                if (picked.Count(p => p.Report.Live == report.Live) < (report.Live == true ? 2 : 1))
                {
                    picked.Add((obj.Address, report));
                }

                if (picked.Count == 3)
                {
                    break;
                }
            }

            Assert.Equal(2, picked.Count(p => p.Report.Live == true));
            addresses = [.. picked.Select(p => p.Address)];
            expected = [.. picked.Select(p => p.Report)];
        }

        // One request after another, so the later ones reuse the walk of the first.
        var actual = new List<RootPathReport>();
        foreach (ulong address in addresses)
        {
            actual.Add(await FindRoots(engine, new RootsRequest { Address = $"0x{address:x}", MaxPaths = 2, MaxSteps = 4 }));
        }

        var inside = await Assert.ThrowsAsync<EngineException>(() => FindRoots(engine, new RootsRequest { Address = $"0x{addresses[0] + 8:x}" }));
        var negative = await Assert.ThrowsAsync<EngineException>(() => FindRoots(engine, new RootsRequest { Address = "0x1000", MaxSteps = -1 }));

        Assert.Equal(
            expected.Select(r => JsonSerializer.Serialize(r with { Tool = actual[0].Tool, Dump = actual[0].Dump }, AnalysisJsonContext.Default.RootPathReport)),
            actual.Select(r => JsonSerializer.Serialize(r, AnalysisJsonContext.Default.RootPathReport)));
        Assert.Equal((ErrorCode.UnknownObject, ObjectReport.AddressHint, ErrorCode.InvalidArguments), (inside.Error.Code, inside.Error.Hint, negative.Error.Code));
    }

    [Fact]
    public async Task A_referrers_request_after_a_roots_request_finds_what_the_library_finds()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
        await Open(engine, dump);
        ulong[] addresses;
        ReferrerReport[] expected;
        using (var session = DumpSession.Open(dump, cancellationToken: Cancellation))
        {
            // Objects with the most referrers among the first ones, so that pages and types are compared too.
            using RootIndex index = RootIndex.Build(session, Cancellation);
            (ulong Address, ReferrerReport Report)[] picked = [.. session.Runtime!.Heap.EnumerateObjects()
                .Where(o => o.IsValid && !o.IsFree)
                .Take(2000)
                .Select(o => (o.Address, Report: index.Referrers(o.Address, new ReferrerOptions { Skip = 1, Top = 2 }, Cancellation)))
                .OrderByDescending(p => p.Report.Referrers?.Total ?? -1)
                .Take(3)];
            Assert.True(picked[0].Report.Referrers!.Total > 3);
            addresses = [.. picked.Select(p => p.Address)];
            expected = [.. picked.Select(p => p.Report)];
        }

        // A roots request first: referrers reuse the walk it made.
        await FindRoots(engine, new RootsRequest { Address = $"0x{addresses[0]:x}" });
        var actual = new List<ReferrerReport>();
        foreach (ulong address in addresses)
        {
            actual.Add(await FindReferrers(engine, new ReferrersRequest { Address = $"0x{address:x}", Skip = 1, Top = 2 }));
        }

        var inside = await Assert.ThrowsAsync<EngineException>(() => FindReferrers(engine, new ReferrersRequest { Address = $"0x{addresses[0] + 8:x}" }));
        var negative = await Assert.ThrowsAsync<EngineException>(() => FindReferrers(engine, new ReferrersRequest { Address = "0x1000", Skip = -1 }));

        Assert.Equal(
            expected.Select(r => JsonSerializer.Serialize(r with { Tool = actual[0].Tool, Dump = actual[0].Dump }, AnalysisJsonContext.Default.ReferrerReport)),
            actual.Select(r => JsonSerializer.Serialize(r, AnalysisJsonContext.Default.ReferrerReport)));
        Assert.Equal((ErrorCode.UnknownObject, ErrorCode.InvalidArguments), (inside.Error.Code, negative.Error.Code));
    }

    [Fact]
    public async Task A_retained_measurement_with_no_minimum_serves_the_types_and_the_census_as_the_library_counts_them()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
        await Open(engine, dump);
        RetainedReport all = await Retained(engine, new RetainedOptions { Top = 0, MinBytes = 0 });
        TypeReport types = await Types(engine, new TypeOptions { Top = 0 });
        HeapCensus typesOnly = await Census(engine, owners: false);
        HeapCensus withOwners = await Census(engine, owners: true);
        TypeReport expectedTypes;
        HeapCensus expected;
        using (var session = DumpSession.Open(dump, cancellationToken: Cancellation))
        {
            expectedTypes = TypeCensus.Take(session, Cancellation).Report(new TypeOptions { Top = 0 });
            expected = HeapCensus.Take(session, owners: true, Cancellation);
        }

        Assert.Equal(
            JsonSerializer.Serialize(expectedTypes with { Tool = types.Tool, Dump = types.Dump, Timing = types.Timing }, AnalysisJsonContext.Default.TypeReport),
            JsonSerializer.Serialize(types, AnalysisJsonContext.Default.TypeReport));
        Assert.Equal(Wire(expected with { Dump = withOwners.Dump, ElapsedMs = withOwners.ElapsedMs }), Wire(withOwners));
        Assert.Equal(Wire(expected with { Dump = typesOnly.Dump, ElapsedMs = typesOnly.ElapsedMs, Heap = expected.Heap! with { Owners = null } }), Wire(typesOnly));

        // The types and the census without owners are the count of the retained measurement's walk, and the census's
        // owners come from the measurement itself: so do their times.
        Assert.Equal(((long)types.Timing.TotalMs, (long)all.Timing.TotalMs), (typesOnly.ElapsedMs, withOwners.ElapsedMs));
    }

    [Fact]
    public async Task A_census_counts_what_the_library_counts_and_serves_every_later_request()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
        var before = await Assert.ThrowsAsync<EngineException>(() => Census(engine, owners: true));
        await Open(engine, dump);
        HeapCensus expected;
        using (var session = DumpSession.Open(dump, cancellationToken: Cancellation))
        {
            expected = HeapCensus.Take(session, owners: true, Cancellation);
        }

        // A census without owners cannot serve a request with them, which counts again; each kind of request reuses its
        // first census.
        HeapCensus typesOnly = await Census(engine, owners: false);
        HeapCensus withOwners = await Census(engine, owners: true);
        HeapCensus typesAgain = await Census(engine, owners: false);
        HeapCensus ownersAgain = await Census(engine, owners: true);

        Assert.Equal(ErrorCode.InvalidArguments, before.Error.Code);
        Assert.NotNull(expected.Heap?.Owners);
        Assert.Equal(Wire(expected with { Dump = withOwners.Dump, ElapsedMs = withOwners.ElapsedMs }), Wire(withOwners));
        Assert.Equal(Wire(expected with { Dump = typesOnly.Dump, ElapsedMs = typesOnly.ElapsedMs, Heap = expected.Heap with { Owners = null } }), Wire(typesOnly));
        Assert.Equal(Wire(typesOnly), Wire(typesAgain));
        Assert.Equal(Wire(withOwners), Wire(ownersAgain));
    }

    [Fact]
    public async Task A_memory_request_measures_what_the_library_measures()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
        var before = await Assert.ThrowsAsync<EngineException>(() => Memory(engine, new MemoryOptions()));
        await Open(engine, dump);
        MemoryReport withFreeSpace = await Memory(engine, new MemoryOptions());
        MemoryReport withoutFreeSpace = await Memory(engine, new MemoryOptions { MeasureFreeSpace = false });
        MemoryReport expectedWith, expectedWithout;
        using (var session = DumpSession.Open(dump, cancellationToken: Cancellation))
        {
            expectedWith = MemoryComposition.Measure(session, new MemoryOptions(), Cancellation);
            expectedWithout = MemoryComposition.Measure(session, new MemoryOptions { MeasureFreeSpace = false }, Cancellation);
        }

        Assert.Equal(ErrorCode.InvalidArguments, before.Error.Code);
        Assert.Equal(Serialized(expectedWith, withFreeSpace), JsonSerializer.Serialize(withFreeSpace, AnalysisJsonContext.Default.MemoryReport));
        Assert.Equal(Serialized(expectedWithout, withoutFreeSpace), JsonSerializer.Serialize(withoutFreeSpace, AnalysisJsonContext.Default.MemoryReport));

        // Corpus dumps hold the heap, so the walk measures the free space that is unknown without it.
        Assert.NotNull(ManagedHeap(withFreeSpace).FreeBytes);
        Assert.Null(ManagedHeap(withoutFreeSpace).FreeBytes);

        static string Serialized(MemoryReport expected, MemoryReport actual) =>
            JsonSerializer.Serialize(expected with { Tool = actual.Tool, Dump = actual.Dump, Timing = actual.Timing }, AnalysisJsonContext.Default.MemoryReport);

        static MemoryCategoryNode ManagedHeap(MemoryReport report) => Assert.Single(report.Categories, static c => c.Category == MemoryCategory.ManagedHeap);
    }

    [Fact]
    public async Task Retained_and_what_if_requests_measure_what_the_library_measures()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
        await Open(engine, dump);
        var small = new RetainedOptions { Top = 0, MinBytes = 1 << 10 };
        var large = new RetainedOptions { Top = 2, MinBytes = 64 << 10 };
        RetainedReport expectedSmall;
        RetainedReport expectedLarge;
        WhatIfReport expectedWhatIf;
        string cut;
        using (var session = DumpSession.Open(dump, cancellationToken: Cancellation))
        {
            expectedSmall = RetainedAnalysis.Measure(session, small, Cancellation);
            expectedLarge = RetainedAnalysis.Measure(session, large, Cancellation);
            cut = $"owner:{expectedSmall.Owners!.Items[0].Signature}";
            Assert.True(HeapCut.TryParse(cut, out HeapCut? heapCut, out _));
            expectedWhatIf = WhatIfAnalysis.Measure(session, [heapCut], new RetainedOptions { Top = 5, MinBytes = 1 << 10 }, Cancellation);
        }

        // The engine measures with the minimum of the first request. A smaller one measures again, and every larger
        // one after it lists from that measurement, so it carries that measurement's timing.
        RetainedReport firstLarge = await Retained(engine, large);
        RetainedReport actualSmall = await Retained(engine, small);
        RetainedReport secondLarge = await Retained(engine, large);
        WhatIfReport actualWhatIf = await WhatIf(engine, new WhatIfRequest { Cuts = [cut], Top = 5, MinBytes = 1 << 10 });
        var unmatched = await Assert.ThrowsAsync<EngineException>(() => WhatIf(engine, new WhatIfRequest { Cuts = ["owner:0000000000000000"] }));
        var malformed = await Assert.ThrowsAsync<EngineException>(() => WhatIf(engine, new WhatIfRequest { Cuts = ["Shop.Cache.Entries"] }));
        var none = await Assert.ThrowsAsync<EngineException>(() => WhatIf(engine, new WhatIfRequest { Cuts = [] }));
        var blank = await Assert.ThrowsAsync<EngineException>(() => WhatIf(engine, new WhatIfRequest { Cuts = [cut, " "] }));
        var missing = await Assert.ThrowsAsync<EngineException>(() => WhatIf(engine, new WhatIfRequest { Cuts = [null!] }));
        var negative = await Assert.ThrowsAsync<EngineException>(() => Retained(engine, new RetainedOptions { Top = -1 }));

        Assert.Equal(Serialized(expectedLarge, firstLarge), JsonSerializer.Serialize(firstLarge, AnalysisJsonContext.Default.RetainedReport));
        Assert.Equal(Serialized(expectedSmall, actualSmall), JsonSerializer.Serialize(actualSmall, AnalysisJsonContext.Default.RetainedReport));
        Assert.Equal(Serialized(expectedLarge, secondLarge), JsonSerializer.Serialize(secondLarge, AnalysisJsonContext.Default.RetainedReport));
        Assert.Equal(actualSmall.Timing, secondLarge.Timing);
        Assert.Equal(
            JsonSerializer.Serialize(expectedWhatIf with { Tool = actualWhatIf.Tool, Dump = actualWhatIf.Dump, Timing = actualWhatIf.Timing }, AnalysisJsonContext.Default.WhatIfReport),
            JsonSerializer.Serialize(actualWhatIf, AnalysisJsonContext.Default.WhatIfReport));
        Assert.Equal(WhatIfAnalysis.CutHint, unmatched.Error.Hint);
        Assert.All([unmatched, malformed, none, blank, missing, negative], error => Assert.Equal(ErrorCode.InvalidArguments, error.Error.Code));

        static string Serialized(RetainedReport expected, RetainedReport actual) =>
            JsonSerializer.Serialize(expected with { Tool = actual.Tool, Dump = actual.Dump, Timing = actual.Timing }, AnalysisJsonContext.Default.RetainedReport);
    }

    [Fact]
    public async Task An_extract_request_writes_what_the_library_writes_and_only_into_a_missing_or_empty_folder()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        string[] names = ["DumpMiner.Corpus", "System.Private.CoreLib.dll"];
        DirectoryInfo root = Directory.CreateTempSubdirectory("dumpminer-engine-extract-");
        try
        {
            string engineFolder = Path.Combine(root.FullName, "engine");
            string libraryFolder = Path.Combine(root.FullName, "library");
            await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
            await Open(engine, dump);

            ModuleReport actual = await Extract(engine, new ExtractRequest { Names = names, Folder = engineFolder });
            string[] written = [.. Directory.EnumerateFiles(engineFolder).Order(StringComparer.Ordinal)];
            var notEmpty = await Assert.ThrowsAsync<EngineException>(() => Extract(engine, new ExtractRequest { Names = names, Folder = engineFolder }));
            var relative = await Assert.ThrowsAsync<EngineException>(() => Extract(engine, new ExtractRequest { Folder = "modules" }));

            ModuleReport expected;
            using (var session = DumpSession.Open(dump, new DumpOpenOptions { Symbols = new SymbolStoreOptions { Offline = true } }, Cancellation))
            {
                var extractor = new ModuleExtractor(session);
                IReadOnlyList<DumpModule> selected = extractor.Select(names);
                expected = extractor.Report(selected, [.. extractor.Extract(selected, libraryFolder, Cancellation)]);
            }

            Assert.Equal(2, actual.Extractions.Count);
            Assert.Equal(
                JsonSerializer.Serialize(expected with { Dump = actual.Dump }, AnalysisJsonContext.Default.ModuleReport).Replace(JsonEncodedText.Encode(libraryFolder).Value, JsonEncodedText.Encode(engineFolder).Value, StringComparison.Ordinal),
                JsonSerializer.Serialize(actual, AnalysisJsonContext.Default.ModuleReport));
            Assert.All(expected.Extractions, e => Assert.Equal(File.ReadAllBytes(e.OutputPath!), File.ReadAllBytes(Path.Combine(engineFolder, Path.GetFileName(e.OutputPath!)))));
            Assert.Equal(ErrorCode.OutputNotWritable, notEmpty.Error.Code);
            Assert.Equal(written, Directory.EnumerateFiles(engineFolder).Order(StringComparer.Ordinal));
            Assert.Equal(ErrorCode.InvalidArguments, relative.Error.Code);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task An_extract_request_by_image_base_writes_exactly_those_modules_even_where_a_name_is_part_of_another()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        DirectoryInfo root = Directory.CreateTempSubdirectory("dumpminer-engine-extract-at-");
        try
        {
            await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
            await Open(engine, dump);
            ModuleReport listed = await engine.RequestAsync(EngineProtocol.Modules, new ModulesRequest(), EngineJsonContext.Default.ModulesRequest, AnalysisJsonContext.Default.ModuleReport, null, Cancellation);
            // A file name that is part of other modules' names, such as System.Runtime in System.Runtime.InteropServices.
            DumpModule part = listed.Modules
                .Select(m => (Module: m, Stem: Path.GetFileNameWithoutExtension(m.Name)))
                .Where(m => listed.Modules.Count(o => o.Name.Contains(m.Stem, StringComparison.OrdinalIgnoreCase)) > 1)
                .Select(m => m.Module)
                .First();
            string stem = Path.GetFileNameWithoutExtension(part.Name);
            Assert.True(listed.Modules.Count(m => m.Name.Contains(stem, StringComparison.OrdinalIgnoreCase)) > 1);

            string folder = Path.Combine(root.FullName, "one");
            ModuleReport one = await Extract(engine, new ExtractRequest { ImageBases = [part.ImageBase.ToUpperInvariant().Replace("0X", "0x", StringComparison.Ordinal)], Folder = folder });
            ModuleExtraction extraction = Assert.Single(one.Extractions);
            Assert.Equal(part, extraction.Module);
            Assert.Equal([extraction.OutputPath], Directory.EnumerateFiles(folder));

            var both = await Assert.ThrowsAsync<EngineException>(() => Extract(engine, new ExtractRequest { Names = [stem], ImageBases = [part.ImageBase], Folder = Path.Combine(root.FullName, "both") }));
            var unknown = await Assert.ThrowsAsync<EngineException>(() => Extract(engine, new ExtractRequest { ImageBases = ["0x10"], Folder = Path.Combine(root.FullName, "unknown") }));
            var malformed = await Assert.ThrowsAsync<EngineException>(() => Extract(engine, new ExtractRequest { ImageBases = ["Shop.dll"], Folder = Path.Combine(root.FullName, "malformed") }));
            Assert.All([both, unknown, malformed], error => Assert.Equal(ErrorCode.InvalidArguments, error.Error.Code));
            Assert.Contains("0x10", unknown.Error.Message, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(root.FullName, "unknown")) && Directory.EnumerateFileSystemEntries(Path.Combine(root.FullName, "unknown")).Any());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task An_object_is_saved_only_to_a_new_file_named_by_its_full_path()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        DirectoryInfo folder = Directory.CreateTempSubdirectory("dumpminer-engine-save-");
        try
        {
            await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
            await Open(engine, dump);
            string address;
            using (var session = DumpSession.Open(dump, cancellationToken: Cancellation))
            {
                address = $"0x{session.Runtime!.Heap.EnumerateObjects().First(o => o.Type?.IsString == true && o.AsString(1) is not null).Address:x}";
            }

            string file = Path.Combine(folder.FullName, "text.txt");
            ObjectReport saved = await ReadObject(engine, new ObjectRequest { Address = address, Save = new ObjectSave { Path = file } });
            var replace = await Assert.ThrowsAsync<EngineException>(() => ReadObject(engine, new ObjectRequest { Address = address, Save = new ObjectSave { Path = file, Raw = true } }));
            var relative = await Assert.ThrowsAsync<EngineException>(() => ReadObject(engine, new ObjectRequest { Address = address, Save = new ObjectSave { Path = "text.txt" } }));

            Assert.Equal((file, SavedContent.Text), (saved.Saved!.Path, saved.Saved.Content));
            Assert.Equal(saved.Saved.Bytes, new FileInfo(file).Length);
            Assert.Equal(ErrorCode.OutputNotWritable, replace.Error.Code);
            Assert.Equal(saved.Saved.Bytes, new FileInfo(file).Length);
            Assert.Equal(ErrorCode.InvalidArguments, relative.Error.Code);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Two_objects_compare_as_the_library_compares_them()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
        await Open(engine, dump);
        ulong[] arrays;
        ObjectComparison expected;
        using (var session = DumpSession.Open(dump, cancellationToken: Cancellation))
        {
            arrays = [.. session.Runtime!.Heap.EnumerateObjects().Where(o => o.Type?.Name == "System.Byte[]").OrderByDescending(o => o.Size).Take(2).Select(o => o.Address)];
            expected = ObjectComparison.Compare(session, arrays[0], arrays[1], new ComparisonOptions { ElementOffset = 1, MaxElements = 4 }, Cancellation);
        }

        ObjectComparison compared = await Compare(new CompareObjectsRequest { Left = $"0x{arrays[0]:x}", Right = $"0x{arrays[1]:x}", ElementOffset = 1, MaxElements = 4 });
        var unknown = await Assert.ThrowsAsync<EngineException>(() => Compare(new CompareObjectsRequest { Left = $"0x{arrays[0]:x}", Right = "0x1000" }));
        var malformed = await Assert.ThrowsAsync<EngineException>(() => Compare(new CompareObjectsRequest { Left = "1000", Right = $"0x{arrays[0]:x}" }));

        Assert.Equal(
            JsonSerializer.Serialize(expected with { Tool = compared.Tool, Dump = compared.Dump }, AnalysisJsonContext.Default.ObjectComparison),
            JsonSerializer.Serialize(compared, AnalysisJsonContext.Default.ObjectComparison));
        Assert.Equal(ErrorCode.UnknownObject, unknown.Error.Code);
        Assert.Equal(ErrorCode.InvalidArguments, malformed.Error.Code);
        Assert.Contains("left", malformed.Error.Message, StringComparison.Ordinal);

        Task<ObjectComparison> Compare(CompareObjectsRequest request) =>
            engine.RequestAsync(EngineProtocol.CompareObjects, request, EngineJsonContext.Default.CompareObjectsRequest, AnalysisJsonContext.Default.ObjectComparison, null, Cancellation);
    }

    [Fact]
    public async Task A_stack_reads_as_the_library_reads_it()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);
        await Open(engine, dump);
        int thread;
        StackReport expected;
        // Offline, as the engine opened it: PDBs only from this machine and the symbol cache.
        using (var session = DumpSession.Open(dump, new DumpOpenOptions { Symbols = new() { Offline = true } }, Cancellation))
        {
            thread = session.Runtime!.Threads.Where(t => t.IsAlive).MaxBy(t => t.EnumerateStackTrace().Count())!.ManagedThreadId;
            expected = StackReport.Read(session, thread, new StackOptions { Skip = 1, Top = 3 }, Cancellation);
        }

        StackReport read = await Stack(new StackRequest { Thread = thread, Skip = 1, Top = 3 });
        var unknown = await Assert.ThrowsAsync<EngineException>(() => Stack(new StackRequest { Thread = int.MaxValue }));
        var negative = await Assert.ThrowsAsync<EngineException>(() => Stack(new StackRequest { Thread = thread, Top = -1 }));

        Assert.Equal(
            JsonSerializer.Serialize(expected with { Tool = read.Tool, Dump = read.Dump }, AnalysisJsonContext.Default.StackReport),
            JsonSerializer.Serialize(read, AnalysisJsonContext.Default.StackReport));
        Assert.Equal(ErrorCode.UnknownThread, unknown.Error.Code);
        Assert.Equal(ErrorCode.InvalidArguments, negative.Error.Code);

        Task<StackReport> Stack(StackRequest request) =>
            engine.RequestAsync(EngineProtocol.Stack, request, EngineJsonContext.Default.StackRequest, AnalysisJsonContext.Default.StackReport, null, Cancellation);
    }

    [Fact]
    public async Task Closing_with_no_dump_open_does_nothing()
    {
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);

        await Close(engine);
        await Close(engine);
        var error = await Assert.ThrowsAsync<EngineException>(() => engine.RequestAsync(EngineProtocol.Analyze, new AnalyzeRequest(), EngineJsonContext.Default.AnalyzeRequest, AnalysisJsonContext.Default.AnalysisReport, null, Cancellation));

        Assert.Equal(ErrorCode.InvalidArguments, error.Error.Code);
    }

    [Fact]
    public async Task An_unknown_method_fails()
    {
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine(), _ => { }, Cancellation);

        var error = await Assert.ThrowsAsync<EngineException>(() => engine.RequestAsync("format-disk", new Empty(), EngineJsonContext.Default.Empty, EngineJsonContext.Default.EngineInfo, null, Cancellation));

        Assert.Contains("format-disk", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_engine_that_dies_fails_the_waiting_request_with_its_exit_code_and_last_errors()
    {
        await using EngineClient engine = await EngineClient.StartAsync(DumpMinerProcess.Engine((EngineProtocol.CrashOnVariable, EngineProtocol.Open)), _ => { }, Cancellation);

        var crash = await Assert.ThrowsAsync<EngineCrashedException>(() => Open(engine, typeof(EngineTests).Assembly.Location));

        Assert.Equal(ErrorCode.EngineCrashed, crash.Error.Code);
        Assert.NotEqual(0, crash.ExitCode);
        Assert.Contains(crash.LastErrorLines, line => line.Contains(nameof(EngineServer), StringComparison.Ordinal));
        Assert.True(engine.HasEnded);
        await Assert.ThrowsAsync<EngineCrashedException>(() => Open(engine, typeof(EngineTests).Assembly.Location));
    }

    [Fact]
    public async Task An_engine_that_ignores_a_cancel_is_stopped_after_the_grace_period()
    {
        EngineLaunch launch = DumpMinerProcess.Engine((EngineProtocol.HangOnVariable, EngineProtocol.Analyze)) with { CancelGracePeriod = TimeSpan.FromSeconds(1) };
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);

        // Cancel once the engine is inside the request; a cancel that arrives first is answered without the grace period.
        await using EngineClient engine = await EngineClient.StartAsync(
            launch, line => { if (line.StartsWith(EngineProtocol.HangOnVariable, StringComparison.Ordinal)) cancel.Cancel(); }, Cancellation);

        var crash = await Assert.ThrowsAsync<EngineCrashedException>(
            () => engine.RequestAsync(EngineProtocol.Analyze, new AnalyzeRequest(), EngineJsonContext.Default.AnalyzeRequest, AnalysisJsonContext.Default.AnalysisReport, null, cancel.Token))
            .WaitAsync(TimeSpan.FromSeconds(30), Cancellation);

        Assert.Equal(ErrorCode.EngineCrashed, crash.Error.Code);
        Assert.True(engine.HasEnded);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[null]")]
    [InlineData("[\"\"]")]
    public async Task Rules_that_name_no_rule_are_invalid_parameters(string rules)
    {
        await using var output = new MemoryStream();
        string requests = $$$"""
            {"jsonrpc":"2.0","id":1,"method":"analyze","params":{"rules":{{{rules}}}}}

            """;

        await EngineServer.RunAsync(new MemoryStream(Encoding.UTF8.GetBytes(requests)), output, TextWriter.Null, _ => null, cancellationToken: Cancellation);

        JsonElement answer = JsonElement.Parse(Encoding.UTF8.GetString(output.ToArray()));
        Assert.Equal(-32602, answer.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal("invalid-arguments", answer.GetProperty("error").GetProperty("data").GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_queued_request_that_is_cancelled_is_answered_without_being_served()
    {
        // The first answer blocks until the engine has read every line, so the second request is still queued when its cancel arrives.
        string requests = """
            {"jsonrpc":"2.0","id":1,"method":"initialize"}
            {"jsonrpc":"2.0","id":2,"method":"initialize"}
            {"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":2}}

            """;
        var input = new EndSignallingStream(Encoding.UTF8.GetBytes(requests));
        var output = new GatedStream(input.Ended);

        await EngineServer.RunAsync(input, output, TextWriter.Null, _ => null, cancellationToken: Cancellation);

        JsonElement[] answers = [.. Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonElement.Parse(line))];
        Assert.Equal(2, answers.Length);
        Assert.True(answers[0].TryGetProperty("result", out _));
        Assert.Equal(2, answers[1].GetProperty("id").GetInt32());
        Assert.Equal("cancelled", answers[1].GetProperty("error").GetProperty("data").GetProperty("code").GetString());
    }

    private static Task<Empty> Close(EngineClient engine) =>
        engine.RequestAsync(EngineProtocol.Close, new Empty(), EngineJsonContext.Default.Empty, EngineJsonContext.Default.Empty, null, Cancellation);

    private static Task<ThreadReport> Threads(EngineClient engine) =>
        engine.RequestAsync(EngineProtocol.Threads, new Empty(), EngineJsonContext.Default.Empty, AnalysisJsonContext.Default.ThreadReport, null, Cancellation);

    private static Task<LockReport> Locks(EngineClient engine, LockOptions? options = null) =>
        engine.RequestAsync(EngineProtocol.Locks, options ?? new LockOptions(), EngineJsonContext.Default.LockOptions, AnalysisJsonContext.Default.LockReport, null, Cancellation);

    private static Task<SegmentReport> Segments(EngineClient engine, SegmentOptions options) =>
        engine.RequestAsync(EngineProtocol.Segments, options, EngineJsonContext.Default.SegmentOptions, AnalysisJsonContext.Default.SegmentReport, null, Cancellation);

    private static Task<RetainedReport> Retained(EngineClient engine, RetainedOptions options) =>
        engine.RequestAsync(EngineProtocol.Retained, options, EngineJsonContext.Default.RetainedOptions, AnalysisJsonContext.Default.RetainedReport, null, Cancellation);

    private static Task<MemoryReport> Memory(EngineClient engine, MemoryOptions options) =>
        engine.RequestAsync(EngineProtocol.Memory, options, EngineJsonContext.Default.MemoryOptions, AnalysisJsonContext.Default.MemoryReport, null, Cancellation);

    private static string Wire(HeapCensus census) => JsonSerializer.Serialize(census, EngineJsonContext.Default.HeapCensus);

    private static Task<HeapCensus> Census(EngineClient engine, bool owners) =>
        engine.RequestAsync(EngineProtocol.Census, new CensusRequest { Owners = owners }, EngineJsonContext.Default.CensusRequest, EngineJsonContext.Default.HeapCensus, null, Cancellation);

    private static Task<WhatIfReport> WhatIf(EngineClient engine, WhatIfRequest request) =>
        engine.RequestAsync(EngineProtocol.WhatIf, request, EngineJsonContext.Default.WhatIfRequest, AnalysisJsonContext.Default.WhatIfReport, null, Cancellation);

    private static Task<ReferrerReport> FindReferrers(EngineClient engine, ReferrersRequest request) =>
        engine.RequestAsync(EngineProtocol.Referrers, request, EngineJsonContext.Default.ReferrersRequest, AnalysisJsonContext.Default.ReferrerReport, null, Cancellation);

    private static Task<RootPathReport> FindRoots(EngineClient engine, RootsRequest request) =>
        engine.RequestAsync(EngineProtocol.Roots, request, EngineJsonContext.Default.RootsRequest, AnalysisJsonContext.Default.RootPathReport, null, Cancellation);

    private static Task<DecompileReport> Decompile(EngineClient engine, DecompileRequest request) =>
        engine.RequestAsync(EngineProtocol.Decompile, request, EngineJsonContext.Default.DecompileRequest, AnalysisJsonContext.Default.DecompileReport, null, Cancellation);

    private static Task<MetadataReport> Metadata(EngineClient engine, MetadataRequest request) =>
        engine.RequestAsync(EngineProtocol.Metadata, request, EngineJsonContext.Default.MetadataRequest, AnalysisJsonContext.Default.MetadataReport, null, Cancellation);

    private static Task<MemberUsageReport> Usages(EngineClient engine, UsagesRequest request) =>
        engine.RequestAsync(EngineProtocol.Usages, request, EngineJsonContext.Default.UsagesRequest, AnalysisJsonContext.Default.MemberUsageReport, null, Cancellation);

    private static Task<ObjectReport> ReadObject(EngineClient engine, ObjectRequest request) =>
        engine.RequestAsync(EngineProtocol.ReadObject, request, EngineJsonContext.Default.ObjectRequest, AnalysisJsonContext.Default.ObjectReport, null, Cancellation);

    private static Task<ObjectListReport> Objects(EngineClient engine, ObjectListOptions options) =>
        engine.RequestAsync(EngineProtocol.Objects, options, EngineJsonContext.Default.ObjectListOptions, AnalysisJsonContext.Default.ObjectListReport, null, Cancellation);

    private static Task<HeapQueryReport> Query(EngineClient engine, QueryRequest request) =>
        engine.RequestAsync(EngineProtocol.Query, request, EngineJsonContext.Default.QueryRequest, AnalysisJsonContext.Default.HeapQueryReport, null, Cancellation);

    private static Task<FieldListReport> Fields(EngineClient engine, FieldListOptions options) =>
        engine.RequestAsync(EngineProtocol.Fields, options, EngineJsonContext.Default.FieldListOptions, AnalysisJsonContext.Default.FieldListReport, null, Cancellation);

    private static Task<TypeReport> Types(EngineClient engine, TypeOptions options) =>
        engine.RequestAsync(EngineProtocol.Types, options, EngineJsonContext.Default.TypeOptions, AnalysisJsonContext.Default.TypeReport, null, Cancellation);

    private static Task<ModuleReport> Extract(EngineClient engine, ExtractRequest request) =>
        engine.RequestAsync(EngineProtocol.Extract, request, EngineJsonContext.Default.ExtractRequest, AnalysisJsonContext.Default.ModuleReport, null, Cancellation);

    private static Task<DumpInfo> Open(EngineClient engine, string path) =>
        engine.RequestAsync(EngineProtocol.Open, new OpenRequest { Path = path, Offline = true }, EngineJsonContext.Default.OpenRequest, AnalysisJsonContext.Default.DumpInfo, null, Cancellation);
}

/// <summary>A request stream that says when the engine has read all of it.</summary>
internal sealed class EndSignallingStream(byte[] content) : MemoryStream(content)
{
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Ended => _ended.Task;

    public override int Read(byte[] buffer, int offset, int count) => Signal(base.Read(buffer, offset, count));

    public override int Read(Span<byte> buffer) => Signal(base.Read(buffer));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Signal(await base.ReadAsync(buffer, cancellationToken));

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        Signal(await base.ReadAsync(buffer.AsMemory(offset, count), cancellationToken));

    private int Signal(int read)
    {
        if (read == 0)
        {
            _ended.TrySetResult();
        }

        return read;
    }
}

/// <summary>An answer stream whose writes wait until <paramref name="open"/> completes.</summary>
internal sealed class GatedStream(Task open) : MemoryStream
{
    public override void Write(byte[] buffer, int offset, int count)
    {
        open.Wait();
        base.Write(buffer, offset, count);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        open.Wait();
        base.Write(buffer);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await open.WaitAsync(cancellationToken);
        await base.WriteAsync(buffer, cancellationToken);
    }

    public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        await open.WaitAsync(cancellationToken);
        await base.WriteAsync(buffer.AsMemory(offset, count), cancellationToken);
    }
}
