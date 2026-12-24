// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Mcp;
using DumpMiner.Memory;
using DumpMiner.Privacy;

namespace DumpMiner.Tests.Mcp;

/// <summary>
/// Every tool on every corpus dump through a real server, as an agent calls them: results are what the published
/// schemas describe (CI validates the samples), the analysis is the CLI's after redaction, and no path leaves.
/// </summary>
public sealed class CorpusToolTests(McpServerFixture fixture) : IClassFixture<McpServerFixture>
{
    public const string CorpusVariable = "DUMPMINER_CORPUS";
    public const string SampleVariable = "DUMPMINER_SAMPLE_OUTPUT";

    // Small enough that most corpus dumps list owners over several pages.
    private const long RetainedMinBytes = 64 << 10;

    public static TheoryData<string> Cases()
    {
        var data = new TheoryData<string>();
        foreach (string dump in CorpusPart.Of(CorpusDumps()))
        {
            data.Add(Path.GetFileName(Path.GetDirectoryName(dump))!);
        }

        if (data.Count == 0)
        {
            data.Add("(no corpus)");
        }

        return data;
    }

    /// <summary>The main dump of every case of the corpus in <see cref="CorpusVariable"/>.</summary>
    public static IEnumerable<string> CorpusDumps() =>
        Environment.GetEnvironmentVariable(CorpusVariable) is { Length: > 0 } root
            ? Directory.EnumerateFiles(root, "dump.dmp", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            : [];

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Every_tool_works_and_matches_the_cli(string id)
    {
        string dump = CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == id) ?? throw SkipNoCorpus();
        McpServerProcess server = fixture.Server;
        var results = new List<(string Schema, string Text)>();

        async Task<JsonElement> Call(string tool, string schema, object arguments)
        {
            var result = await server.CallAsync(tool, arguments);
            string text = McpServerProcess.TextOf(result);
            Assert.False(result.IsError == true, $"{tool} failed on {id}: {text}");
            results.Add((schema, text));
            return result.StructuredContent!.Value;
        }

        // Every item of a paged list, a page at a time, and the last page.
        async Task<(JsonArray Items, JsonElement Last)> PageAll(string tool, string schema, string property, JsonObject arguments)
        {
            var items = new JsonArray();
            string? next = null;
            JsonElement page;
            do
            {
                var call = (JsonObject)arguments.DeepClone();
                if (next is not null)
                {
                    call["cursor"] = next;
                }

                page = await Call(tool, schema, call);
                foreach (JsonElement item in page.GetProperty(property).EnumerateArray())
                {
                    items.Add(JsonNode.Parse(item.GetRawText()));
                }

                next = page.GetProperty("page").GetProperty("nextCursor").GetString();
            }
            while (next is not null);
            return (items, page);
        }

        JsonElement opened = await Call("open_dump", McpSchemas.OpenedDump.Name, new { path = dump });
        string handle = opened.GetProperty("handle").GetString()!;
        Assert.Equal("dump.dmp", opened.GetProperty("dump").GetProperty("path").GetString());

        // Where the memory goes, before any analysis, and the call its largest cost points to, made as suggested.
        JsonElement memory = await Call("get_memory", McpSchemas.MemoryView.Name, new { handle });
        JsonElement[] memoryHints = [.. memory.GetProperty("next").EnumerateArray()];
        switch (LargestCost(AssertSameMemoryAsCli(dump, memory, freeSpace: true)))
        {
            case MemoryCategory.ManagedHeap:
                AssertHint(Assert.Single(memoryHints), "get_retained", new JsonObject { ["handle"] = handle });
                break;
            case MemoryCategory.NativeUnclaimed:
                JsonElement hint = Assert.Single(memoryHints);
                AssertHint(hint, "analyze_dump", new JsonObject { ["handle"] = handle, ["rules"] = new JsonArray("DM0200") });
                JsonElement native = await Call("analyze_dump", McpSchemas.AnalysisOverview.Name, hint.GetProperty("arguments"));
                Assert.Equal("DM0200", Assert.Single(native.GetProperty("rules").EnumerateArray()).GetProperty("ruleId").GetString());
                break;
            default:
                Assert.Empty(memoryHints);
                break;
        }

        JsonElement overview = await Call("analyze_dump", McpSchemas.AnalysisOverview.Name, new { handle });
        AssertSameAnalysisAsCli(dump, overview);
        string[] nextTools = [.. overview.GetProperty("next").EnumerateArray().Select(n => n.GetProperty("tool").GetString()!)];
        Assert.Equal(overview.GetProperty("verdict").GetProperty("findingIds").GetArrayLength() > 0 ? "get_finding" : "list_threads", nextTools.Distinct().Single());

        foreach (JsonElement finding in overview.GetProperty("findings").EnumerateArray())
        {
            JsonElement detail = await Call("get_finding", McpSchemas.FindingDetail.Name, new { handle, findingId = finding.GetProperty("id").GetString() });
            Assert.True(JsonElement.DeepEquals(finding, detail.GetProperty("finding")));

            // The query that a comparison of objects suggests lists the ones it counted.
            JsonElement[] queries = [.. detail.GetProperty("next").EnumerateArray().Where(static h => h.GetProperty("tool").GetString() == "query_heap")];
            JsonElement[] compared = [.. detail.GetProperty("evidence").EnumerateObject().Select(static e => e.Value).Where(static e => e.GetProperty("kind").GetString() == "value-comparison" && e.GetProperty("query").ValueKind != JsonValueKind.Null)];
            Assert.Equal(compared.Count(static e => e.GetProperty("countMissing").GetInt64() > 0), queries.Length);
            foreach ((JsonElement query, JsonElement comparison) in queries.Zip(compared))
            {
                JsonElement listed = await Call("query_heap", McpSchemas.HeapQueryView.Name, query.GetProperty("arguments"));
                Assert.Equal(comparison.GetProperty("countMissing").GetInt64(), listed.GetProperty("matched").GetProperty("count").GetInt64());
            }
        }

        string[] evidenceIds = [.. overview.GetProperty("evidence").EnumerateObject().Select(p => p.Name)];
        var objects = new List<string>();
        var pathEnds = new List<string>();
        foreach (string[] chunk in evidenceIds.Chunk(50))
        {
            JsonElement evidence = await Call("get_evidence", McpSchemas.EvidenceList.Name, new { handle, evidenceIds = chunk });
            Assert.Equal(chunk, evidence.GetProperty("evidence").EnumerateObject().Select(p => p.Name));
            Assert.All(evidence.GetProperty("evidence").EnumerateObject(), item => AssertExceptionMessagesWithheld(item.Value));
            JsonElement[] objectPaths = [.. evidence.GetProperty("evidence").EnumerateObject().Select(item => item.Value).Where(item => item.GetProperty("kind").GetString() == "object-path")];
            objects.AddRange(objectPaths.SelectMany(path => path.GetProperty("steps").EnumerateArray().Select(step => step.GetProperty("address").GetString()!)));
            pathEnds.AddRange(objectPaths.Select(path => path.GetProperty("steps")[path.GetProperty("steps").GetArrayLength() - 1].GetProperty("address").GetString()!));
        }

        // Native libraries follow the PE modules: a small page has a page that holds both.
        int modules = 0;
        var libraries = new List<JsonElement>();
        string? cursor = null;
        int total;
        do
        {
            JsonElement page = await Call("list_modules", McpSchemas.ModuleList.Name, cursor is null ? new { handle, maxItems = 7 } : new { handle, maxItems = 7, cursor });
            int onPage = page.GetProperty("modules").GetArrayLength();
            Assert.True(onPage == 0 || libraries.Count == 0, "A PE module came after a native library.");
            modules += onPage;
            libraries.AddRange(page.GetProperty("nativeLibraries").EnumerateArray());
            total = page.GetProperty("page").GetProperty("total").GetInt32();
            cursor = page.GetProperty("page").GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);
        Assert.Equal(total, modules + libraries.Count);
        Assert.Equal(libraries.Count, libraries.Select(l => l.GetProperty("imageBase").GetString()).Distinct().Count());
        Assert.All(libraries, l => Assert.Equal("<path>", l.GetProperty("path").GetString()));
        if (opened.GetProperty("dump").GetProperty("os").GetString() == "linux")
        {
            Assert.Contains(libraries, l => l.GetProperty("name").GetString() == "libcoreclr.so");
        }

        // Two groups a page, so that most dumps take more than one.
        var groups = new JsonArray();
        cursor = null;
        JsonElement threads;
        do
        {
            threads = await Call("list_threads", McpSchemas.ThreadList.Name, cursor is null ? new { handle, maxItems = 2, maxFrames = Limits.MaxFrames } : new { handle, maxItems = 2, maxFrames = Limits.MaxFrames, cursor });
            foreach (JsonElement group in threads.GetProperty("groups").EnumerateArray())
            {
                groups.Add(JsonNode.Parse(group.GetRawText()));
            }

            cursor = threads.GetProperty("page").GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);
        AssertSameThreadsAsCli(dump, threads, groups);

        // The stack of a thread that runs managed code, 20 frames; StackToolTests checks get_stack against the command line.
        if (groups.FirstOrDefault(g => g!["frames"]!.AsArray().Any(f => f!["kind"]!.GetValue<string>() == "managed")) is { } running)
        {
            await Call("get_stack", McpSchemas.StackView.Name, new { handle, thread = running["threads"]![0]!["managedThreadId"]!.GetValue<int>(), maxItems = 20 });
        }

        // One lock a page, so that a lock with waiters takes more than one.
        var locks = new JsonArray();
        cursor = null;
        JsonElement lockPage;
        do
        {
            lockPage = await Call("list_locks", McpSchemas.LockList.Name, cursor is null ? new { handle, maxItems = 1 } : new { handle, maxItems = 1, cursor });
            foreach (JsonElement entry in lockPage.GetProperty("locks").EnumerateArray())
            {
                locks.Add(JsonNode.Parse(entry.GetRawText()));
            }

            cursor = lockPage.GetProperty("page").GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);
        AssertSameLocksAsCli(dump, lockPage, locks);
        if (lockPage.GetProperty("locks") is { ValueKind: JsonValueKind.Array } lastLocks && lastLocks.GetArrayLength() > 0)
        {
            AssertHint(Hint(lockPage, "get_object"), "get_object", new JsonObject { ["handle"] = handle, ["address"] = lastLocks[0].GetProperty("lockObject").GetProperty("address").GetString() });
        }

        var types = new List<LiveType>();
        cursor = null;
        JsonElement typePage;
        do
        {
            typePage = await Call("list_types", McpSchemas.TypeList.Name, cursor is null ? new { handle, maxItems = Limits.MaxItems } : new { handle, maxItems = Limits.MaxItems, cursor });
            types.AddRange(typePage.GetProperty("types").Deserialize(McpJsonContext.Default.IReadOnlyListLiveType)!);
            cursor = typePage.GetProperty("page").GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);
        AssertSameTypesAsCli(dump, typePage, types);
        if (typePage.GetProperty("types") is { ValueKind: JsonValueKind.Array } lastTypes && lastTypes.GetArrayLength() > 0)
        {
            AssertHint(Hint(typePage, "list_objects"), "list_objects", new JsonObject { ["handle"] = handle, ["type"] = lastTypes[0].GetProperty("type").GetString() });
        }

        // The objects of the largest type, two pages of 50: as many and as many bytes as list_types counts, and the CLI
        // lists them alike.
        if (types is [var largestType, ..])
        {
            var listed = new List<HeapObject>();
            JsonElement objectPage = default;
            cursor = null;
            for (int page = 0; page < 2 && (page == 0 || cursor is not null); page++)
            {
                objectPage = await Call("list_objects", McpSchemas.ObjectListView.Name, cursor is null ? new { handle, type = largestType.Type, maxItems = 50 } : new { handle, type = largestType.Type, maxItems = 50, cursor });
                listed.AddRange(objectPage.GetProperty("objects").Deserialize(AnalysisJsonContext.Default.IReadOnlyListHeapObject)!);
                if (page == 0)
                {
                    AssertHint(Hint(objectPage, "find_roots"), "find_roots", new JsonObject { ["handle"] = handle, ["address"] = listed[0].Address });
                }

                cursor = objectPage.GetProperty("page").GetProperty("nextCursor").GetString();
                if (page == 0 && cursor is not null && types.Count > 1)
                {
                    // A cursor only continues the type it came from.
                    Assert.Equal("invalid-arguments", await server.CallFailingAsync("list_objects", new { handle, type = types[1].Type, maxItems = 50, cursor }));
                }
            }

            Assert.Equal((largestType.Count, largestType.Bytes), (objectPage.GetProperty("page").GetProperty("total").GetInt64(), objectPage.GetProperty("bytes").GetInt64()));
            Assert.All(listed, o => Assert.Equal(largestType.Type, o.Type));
            AssertSameObjectsAsCli(dump, largestType.Type, objectPage, listed);
        }

        // The handles, the finalization queues, the segments and the heap's exceptions, paged as an agent pages them, are
        // what the CLI lists, after redaction.
        var (handles, handlePage) = await PageAll("list_handles", McpSchemas.HandleListView.Name, "handles", new JsonObject { ["handle"] = handle, ["maxItems"] = 7 });
        HandleReport handleReport = Cli(["handles", dump, "--json", "--top", "0"], AnalysisJsonContext.Default.HandleReport);
        AssertSameJson(handleReport.Handles?.Items ?? [], McpJsonContext.Default.IReadOnlyListGCHandleEntry, handles);
        AssertSameJson(handleReport.Kinds, McpJsonContext.Default.IReadOnlyListHandleKindCount, handlePage.GetProperty("kinds"));

        var (finalizableTypes, typesPage) = await PageAll("get_finalizer_queue", McpSchemas.FinalizerQueueView.Name, "types", new JsonObject { ["handle"] = handle, ["maxItems"] = 5 });
        var (finalizable, _) = await PageAll("get_finalizer_queue", McpSchemas.FinalizerQueueView.Name, "objects", new JsonObject { ["handle"] = handle, ["list"] = "objects", ["maxItems"] = Limits.MaxItems });
        FinalizerQueueReport finalizerReport = Cli(["finalizer", dump, "--json", "--top", "0"], AnalysisJsonContext.Default.FinalizerQueueReport);
        AssertSameJson(finalizerReport.Types, McpJsonContext.Default.IReadOnlyListFinalizableType, finalizableTypes);
        AssertSameJson(finalizerReport.Objects?.Items ?? [], McpJsonContext.Default.IReadOnlyListFinalizableObject, finalizable);
        Assert.Equal((finalizerReport.Ready, finalizerReport.Registered), (typesPage.GetProperty("ready").GetInt64(), typesPage.GetProperty("registered").GetInt64()));

        var (segments, segmentPage) = await PageAll("list_segments", McpSchemas.SegmentListView.Name, "segments", new JsonObject { ["handle"] = handle, ["maxItems"] = 3 });
        SegmentReport segmentReport = Cli(["segments", dump, "--json"], AnalysisJsonContext.Default.SegmentReport);
        AssertSameJson(segmentReport.Segments.Items, McpJsonContext.Default.IReadOnlyListHeapSegment, segments);
        AssertSameJson(segmentReport.Kinds, McpJsonContext.Default.IReadOnlyListSegmentKindTotal, segmentPage.GetProperty("kinds"));

        // The duplicate strings, the sync block table, the heap check and the out-of-memory records are what the CLI
        // reads, the text of the strings withheld.
        var (strings, _) = await PageAll("list_strings", McpSchemas.StringListView.Name, "values", new JsonObject { ["handle"] = handle, ["maxItems"] = 50 });
        StringReport stringReport = Cli(["strings", dump, "--json", "--top", "0", "--max-length", "0"], AnalysisJsonContext.Default.StringReport);
        AssertSameJson(stringReport.Values?.Items ?? [], McpJsonContext.Default.IReadOnlyListStringValue, strings);

        var (syncBlocks, syncBlockPage) = await PageAll("list_sync_blocks", McpSchemas.SyncBlockListView.Name, "entries", new JsonObject { ["handle"] = handle, ["maxItems"] = 50 });
        SyncBlockReport syncBlockReport = Cli(["sync-blocks", dump, "--json", "--top", "0"], AnalysisJsonContext.Default.SyncBlockReport);
        AssertSameJson(syncBlockReport.Entries?.Items ?? [], McpJsonContext.Default.IReadOnlyListSyncBlockEntry, syncBlocks);
        Assert.Equal((syncBlockReport.Total, syncBlockReport.Held), (syncBlockPage.GetProperty("total").GetInt32(), syncBlockPage.GetProperty("held").GetInt32()));

        var (corruptions, checkPage) = await PageAll("verify_heap", McpSchemas.HeapVerificationView.Name, "corruptions", new JsonObject { ["handle"] = handle, ["maxItems"] = 50 });
        HeapVerificationReport verification = Cli(["verify-heap", dump, "--json", "--top", "0"], AnalysisJsonContext.Default.HeapVerificationReport);
        AssertSameJson(verification.Corruptions?.Items ?? [], McpJsonContext.Default.IReadOnlyListHeapCorruption, corruptions);
        Assert.Equal((verification.Objects, verification.Segments), (checkPage.GetProperty("objects").GetInt64(), checkPage.GetProperty("segments").GetInt32()));

        JsonElement outOfMemory = await Call("get_out_of_memory", McpSchemas.OutOfMemoryView.Name, new { handle });
        AssertSameJson(Cli(["out-of-memory", dump, "--json"], AnalysisJsonContext.Default.OutOfMemoryReport).Records, McpJsonContext.Default.IReadOnlyListOutOfMemoryRecord, outOfMemory.GetProperty("records"));

        // The domains and loader heaps, and a type's slots paged as an agent pages them, are what the CLI reads.
        JsonElement runtimeDomains = await Call("get_runtime", McpSchemas.RuntimeView.Name, new { handle });
        RuntimeReport domainReport = Cli(["runtime", dump, "--json"], AnalysisJsonContext.Default.RuntimeReport);
        AssertSameJson(domainReport.Domains ?? [], McpJsonContext.Default.IReadOnlyListRuntimeDomain, runtimeDomains.GetProperty("domains"));
        AssertSameJson(domainReport.CodeManagers ?? [], McpJsonContext.Default.IReadOnlyListCodeManager, runtimeDomains.GetProperty("codeManagers"));

        JsonArray? slots = new();
        string? slotCursor = null;
        do
        {
            var call = new JsonObject { ["handle"] = handle, ["type"] = "System.String", ["maxItems"] = 50 };
            if (slotCursor is not null)
            {
                call["cursor"] = slotCursor;
            }

            JsonElement runtimePage = await Call("get_runtime", McpSchemas.RuntimeView.Name, call);
            JsonElement pageSlots = runtimePage.GetProperty("type").GetProperty("slots");
            if (pageSlots.ValueKind == JsonValueKind.Null)
            {
                // Without the runtime's data access library, as for .NET Framework: no slots, and a note says why.
                slots = null;
                break;
            }

            foreach (JsonElement slot in pageSlots.EnumerateArray())
            {
                slots.Add(JsonNode.Parse(slot.GetRawText()));
            }

            slotCursor = runtimePage.GetProperty("page").GetProperty("nextCursor").GetString();
        }
        while (slotCursor is not null);
        RuntimeReport typeReport = Cli(["runtime", dump, "--json", "--type", "System.String"], AnalysisJsonContext.Default.RuntimeReport);
        if (slots is null)
        {
            Assert.Null(typeReport.Type?.Slots);
            Assert.NotEmpty(typeReport.Notes);
        }
        else
        {
            AssertSameJson(typeReport.Type?.Slots ?? [], McpJsonContext.Default.IReadOnlyListRuntimeSlot, slots);
        }

        // A method table found as the CLI finds it, with the call that shows what the runtime keeps of it.
        string stringTable = typeReport.Type!.MethodTable;
        JsonElement whatIs = await Call("what_is", McpSchemas.WhatIsView.Name, new { handle, value = stringTable });
        WhatIsReport whatIsReport = Cli(["whatis", dump, stringTable, "--json"], AnalysisJsonContext.Default.WhatIsReport);
        AssertSameJson(whatIsReport.Meanings, McpJsonContext.Default.IReadOnlyListWhatIsMeaning, whatIs.GetProperty("meanings"));
        Assert.Equal("method-table", whatIs.GetProperty("meanings")[0].GetProperty("kind").GetString());
        Assert.Equal("get_runtime", whatIs.GetProperty("next")[0].GetProperty("tool").GetString());

        var (exceptions, _) = await PageAll("list_exceptions", McpSchemas.ExceptionListView.Name, "exceptions", new JsonObject { ["handle"] = handle, ["maxItems"] = 3 });
        ExceptionListReport exceptionReport = Cli(["exceptions", dump, "--json", "--top", "0"], AnalysisJsonContext.Default.ExceptionListReport);
        var exceptionRedactor = new McpRedactor(includePaths: false, includeExceptionMessages: false);
        AssertSameJson([.. (exceptionReport.Exceptions?.Items ?? []).Select(exceptionRedactor.Exception)], McpJsonContext.Default.IReadOnlyListExceptionEntry, exceptions);
        Assert.All(exceptions, e => Assert.Null(e!["message"]?.GetValue<string>()));

        // The thread pool, the timers and the async chains page through what the CLI lists.
        var (workItems, pool) = await PageAll("get_threadpool", McpSchemas.ThreadPoolView.Name, "workItems", new JsonObject { ["handle"] = handle, ["maxItems"] = 5 });
        ThreadPoolReport poolReport = Cli(["threadpool", dump, "--json", "--top", "0"], AnalysisJsonContext.Default.ThreadPoolReport);
        AssertSameJson(poolReport.WorkItems?.Items ?? [], McpJsonContext.Default.IReadOnlyListQueuedWorkItemView, workItems);
        AssertSameJson(poolReport.Threads, McpJsonContext.Default.IReadOnlyListThreadPoolThreadView, JsonNode.Parse(pool.GetProperty("threads").GetRawText())!.AsArray());
        var (timerItems, _) = await PageAll("list_timers", McpSchemas.TimerListView.Name, "timers", new JsonObject { ["handle"] = handle, ["maxItems"] = 50 });
        AssertSameJson(Cli(["timers", dump, "--json", "--top", "0"], AnalysisJsonContext.Default.TimerReport).Timers?.Items ?? [], McpJsonContext.Default.IReadOnlyListTimerView, timerItems);
        var (chains, _) = await PageAll("list_async", McpSchemas.AsyncListView.Name, "chains", new JsonObject { ["handle"] = handle, ["maxItems"] = 50, ["maxFrames"] = 10 });
        AssertSameJson(Cli(["async", dump, "--json", "--top", "0", "--frames", "10"], AnalysisJsonContext.Default.AsyncReport).Chains?.Items ?? [], McpJsonContext.Default.IReadOnlyListAsyncChain, chains);

        // Without the free space, and after the analysis: the native hint now points to its DM0200 finding instead of an
        // analysis that would replace it.
        JsonElement memoryWithoutFreeSpace = await Call("get_memory", McpSchemas.MemoryView.Name, new { handle, freeSpace = false });
        memoryHints = [.. memoryWithoutFreeSpace.GetProperty("next").EnumerateArray()];
        string? nativeFinding = overview.GetProperty("findings").EnumerateArray().Where(f => f.GetProperty("ruleId").GetString() == "DM0200").Select(f => f.GetProperty("id").GetString()).FirstOrDefault();
        switch (LargestCost(AssertSameMemoryAsCli(dump, memoryWithoutFreeSpace, freeSpace: false)))
        {
            case MemoryCategory.ManagedHeap:
                AssertHint(Assert.Single(memoryHints), "get_retained", new JsonObject { ["handle"] = handle });
                break;
            case MemoryCategory.NativeUnclaimed when nativeFinding is not null:
                AssertHint(Assert.Single(memoryHints), "get_finding", new JsonObject { ["handle"] = handle, ["findingId"] = nativeFinding });
                break;
            default:
                Assert.Empty(memoryHints);
                break;
        }

        // The objects on the paths the analysis cites, an array's elements two pages of 50 at most.
        foreach (string address in objects.Distinct().Take(10))
        {
            var elements = new List<ArrayElement>();
            JsonElement view = default;
            cursor = null;
            for (int page = 0; page < 2 && (page == 0 || cursor is not null); page++)
            {
                view = await Call("get_object", McpSchemas.ObjectView.Name, cursor is null ? new { handle, address, maxItems = 50 } : new { handle, address, maxItems = 50, cursor });
                if (view.GetProperty("elements").ValueKind == JsonValueKind.Object)
                {
                    elements.AddRange(view.GetProperty("elements").GetProperty("items").Deserialize(AnalysisJsonContext.Default.IReadOnlyListArrayElement)!);
                    cursor = view.GetProperty("page").GetProperty("nextCursor").GetString();
                }
            }

            AssertSameObjectAsCli(dump, address, view, elements);
        }

        // The first two objects the analysis cites, compared; CompareObjectsToolTests checks the result against the command line.
        if (objects.Distinct().Take(2).ToArray() is [var left, var right])
        {
            await Call("compare_objects", McpSchemas.ObjectComparisonView.Name, new { handle, left, right });
        }

        // What the first cited object retains, and what keeps it alive, as the command line measures it; the next call
        // leads to that holder.
        if (objects.FirstOrDefault() is { } measured)
        {
            JsonElement view = await Call("get_object", McpSchemas.ObjectView.Name, new { handle, address = measured, maxItems = 1, retained = true });
            ObjectReport cli = CliObject(dump, measured, "--retained");
            Assert.Equal(cli.Retained, view.GetProperty("retained").Deserialize(AnalysisJsonContext.Default.ObjectRetained));
            JsonElement[] holders = [.. view.GetProperty("next").EnumerateArray().Where(n => n.GetProperty("arguments").TryGetProperty("retained", out _))];
            Assert.Equal(cli.Retained!.Dominator is null ? 0 : 1, holders.Length);
            if (cli.Retained.Dominator is { } dominator)
            {
                AssertHint(holders[0], "get_object", new JsonObject { ["handle"] = handle, ["address"] = dominator.Address, ["retained"] = true });
            }
        }

        // What keeps the objects at the end of the first cited paths alive, one root a page, so that most take pages.
        foreach (string address in pathEnds.Distinct().Take(2))
        {
            var found = new List<RootPath>();
            JsonElement rootPage;
            cursor = null;
            do
            {
                rootPage = await Call("find_roots", McpSchemas.RootPathView.Name, cursor is null ? new { handle, address, maxItems = 1 } : new { handle, address, maxItems = 1, cursor });
                found.AddRange(rootPage.GetProperty("roots").Deserialize(AnalysisJsonContext.Default.IReadOnlyListRootPath)!);
                cursor = rootPage.GetProperty("page").GetProperty("nextCursor").GetString();
                if (found.Count == 1 && cursor is not null)
                {
                    // A cursor only continues the query it came from, and the chains' length is part of it.
                    Assert.Equal("invalid-arguments", await server.CallFailingAsync("find_roots", new { handle, address, maxItems = 1, maxSteps = 5, cursor }));
                }
            }
            while (cursor is not null);
            AssertSameRootsAsCli(dump, address, rootPage, found);
        }

        // Who references the objects at the end and in the middle of the first cited paths: two referrers on the first
        // page, then a quarter of them a page (up to the tool's limit), so that an object with thousands of referrers takes a
        // few pages, not thousands.
        foreach (string address in pathEnds.Distinct().Take(2))
        {
            var referrers = new List<Referrer>();
            JsonElement referrerPage;
            cursor = null;
            int maxItems = 2;
            do
            {
                referrerPage = await Call("find_referrers", McpSchemas.ReferrerView.Name, cursor is null ? new { handle, address, maxItems } : new { handle, address, maxItems, cursor });
                if (cursor is null && referrerPage.GetProperty("page") is { ValueKind: JsonValueKind.Object } first)
                {
                    maxItems = Math.Clamp((first.GetProperty("total").GetInt32() + 3) / 4, 2, Limits.MaxItems);
                }

                referrers.AddRange(referrerPage.GetProperty("referrers").Deserialize(AnalysisJsonContext.Default.IReadOnlyListReferrer)!);
                cursor = referrerPage.GetProperty("page").GetProperty("nextCursor").GetString();
                if (referrers.Count == 2 && cursor is not null)
                {
                    // A cursor only continues the query it came from, and the type is part of it.
                    Assert.Equal("invalid-arguments", await server.CallFailingAsync("find_referrers", new { handle, address, type = "Shop.Other", maxItems = 2, cursor }));
                }
            }
            while (cursor is not null);
            AssertSameReferrersAsCli(dump, address, referrerPage, referrers);
        }

        // Who holds the memory: the owners and the roots of 64 KiB or more, from one measurement of the heap, a few
        // a page so that most dumps take more than one.
        var owners = new List<RetainedOwner>();
        var retainedRoots = new List<RetainedRoot>();
        var totals = new Dictionary<string, int>();
        var whatIfHints = new Dictionary<string, JsonElement>();
        JsonElement ownerPage = default;
        foreach ((string list, int maxItems) in ((string, int)[])[("owners", 7), ("roots", 2)])
        {
            cursor = null;
            do
            {
                JsonElement page = await Call("get_retained", McpSchemas.RetainedView.Name, cursor is null ? new { handle, list, minBytes = RetainedMinBytes, maxItems } : new { handle, list, minBytes = RetainedMinBytes, maxItems, cursor });
                if (cursor is null)
                {
                    if (page.GetProperty("next").EnumerateArray().FirstOrDefault(n => n.GetProperty("tool").GetString() == "what_if") is { ValueKind: JsonValueKind.Object } hint)
                    {
                        whatIfHints[list] = hint.GetProperty("arguments").Clone();
                    }

                    if (page.GetProperty("page") is { ValueKind: JsonValueKind.Object } first && first.GetProperty("nextCursor").GetString() is { } firstCursor)
                    {
                        // A cursor only continues the query it came from: the list and the minimum are part of it.
                        string other = list == "owners" ? "roots" : "owners";
                        Assert.Equal("invalid-arguments", await server.CallFailingAsync("get_retained", new { handle, list = other, minBytes = RetainedMinBytes, maxItems, cursor = firstCursor }));
                        Assert.Equal("invalid-arguments", await server.CallFailingAsync("get_retained", new { handle, list, minBytes = RetainedMinBytes * 2, maxItems, cursor = firstCursor }));
                    }
                }

                if (list == "owners")
                {
                    ownerPage = page;
                    owners.AddRange(page.GetProperty("owners").Deserialize(AnalysisJsonContext.Default.IReadOnlyListRetainedOwner) ?? []);
                }
                else
                {
                    retainedRoots.AddRange(page.GetProperty("roots").Deserialize(AnalysisJsonContext.Default.IReadOnlyListRetainedRoot) ?? []);
                }

                (cursor, totals[list]) = page.GetProperty("page") is { ValueKind: JsonValueKind.Object } position
                    ? (position.GetProperty("nextCursor").GetString(), position.GetProperty("total").GetInt32())
                    : (null, -1);
            }
            while (cursor is not null);
        }

        AssertSameRetainedAsCli(dump, ownerPage, owners, retainedRoots, totals);

        // The first owner page suggests what_if on its largest owner: call it as suggested.
        if (owners is [var largest, ..])
        {
            JsonElement arguments = whatIfHints["owners"];
            Assert.Equal($"owner:{largest.Signature}", Assert.Single(arguments.GetProperty("cuts").EnumerateArray()).GetString());
            Assert.Equal(RetainedMinBytes, arguments.GetProperty("minBytes").GetInt64());
            JsonElement whatIf = await Call("what_if", McpSchemas.WhatIfView.Name, arguments);
            AssertSameWhatIfAsCli(dump, $"owner:{largest.Signature}", whatIf);
        }

        // The first root page suggests a cut of its largest static field or GC handle, which a program can let go of.
        RetainedRoot? releasable = retainedRoots.Take(2).FirstOrDefault(r => r.Kind is RootKind.StaticField or RootKind.ThreadStatic or RootKind.Handle);
        Assert.Equal(releasable is not null, whatIfHints.TryGetValue("roots", out JsonElement rootHint));
        if (releasable is not null)
        {
            string cut = Assert.Single(rootHint.GetProperty("cuts").EnumerateArray()).GetString()!;
            Assert.True(HeapCut.TryParse(cut, out HeapCut? parsed, out string? parseError), parseError);
            Assert.Equal((HeapCutKind.Root, releasable.Name), (parsed.Kind, parsed.Target));
        }

        await Call("list_rules", PublishedSchema.RuleCatalog.Name, new { });
        await Call("close_dump", McpSchemas.ClosedDump.Name, new { handle });
        Assert.Equal("unknown-handle", await server.CallFailingAsync("analyze_dump", new { handle }));

        string corpus = Path.GetDirectoryName(Path.GetDirectoryName(dump))!;
        foreach ((string schema, string text) in results)
        {
            Assert.False(Redaction.HasPath(text), $"A {schema} result on {id} holds a path: {text}");
            Assert.DoesNotContain(corpus, text, StringComparison.OrdinalIgnoreCase);
        }

        // The message given to Environment.FailFast is the program's own text, withheld as exception messages are.
        if (JsonNode.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(dump)!, "labels.json")))!["facts"]?["message"]?.GetValue<string>() is { } failFast)
        {
            Assert.All(results, result => Assert.DoesNotContain(failFast, result.Text, StringComparison.Ordinal));
        }

        SaveSamples(id, results);
    }

    // The MCP analysis must be the CLI's: same Core call, same report, only redacted.
    private static void AssertSameAnalysisAsCli(string dump, JsonElement overview)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["analyze", dump, "--json"], output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error.ToString());
        AnalysisReport report = JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.AnalysisReport)!;

        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: false);
        JsonNode expected = redactor.Finish(new JsonObject
        {
            ["status"] = JsonSerializer.SerializeToNode(report.Status, AnalysisJsonContext.Default.AnalysisStatus),
            ["verdict"] = JsonSerializer.SerializeToNode(redactor.Verdict(report), AnalysisJsonContext.Default.Verdict),
            ["findings"] = JsonSerializer.SerializeToNode<IReadOnlyList<Finding>>([.. report.Findings.Select(f => redactor.Finding(f, report))], AnalysisJsonContext.Default.IReadOnlyListFinding),
            ["links"] = JsonSerializer.SerializeToNode(report.Links, AnalysisJsonContext.Default.IReadOnlyListCausalLink),
            ["rules"] = JsonSerializer.SerializeToNode<IReadOnlyList<RuleRun>>([.. report.Rules.Select(redactor.Rule)], AnalysisJsonContext.Default.IReadOnlyListRuleRun),
        });
        var actual = new JsonObject();
        foreach (string name in (string[])["status", "verdict", "findings", "links", "rules"])
        {
            actual[name] = JsonNode.Parse(overview.GetProperty(name).GetRawText());
        }

        Assert.Equal(expected.ToJsonString(), actual.ToJsonString());
        Assert.Equal(report.Evidence.Keys, overview.GetProperty("evidence").EnumerateObject().Select(p => p.Name));
    }

    // list_threads pages the report of the CLI's threads command, redacted as evidence is.
    private static void AssertSameThreadsAsCli(string dump, JsonElement lastPage, JsonArray groups)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["threads", dump, "--json"], output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error.ToString());
        ThreadReport report = JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.ThreadReport)!;

        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: false);
        IReadOnlyList<ThreadGroupEvidence> redacted = [.. report.Groups.Select(g => (ThreadGroupEvidence)redactor.Evidence(g, Limits.MaxFrames))];
        JsonNode expected = redactor.Finish(JsonSerializer.SerializeToNode(redacted, McpJsonContext.Default.IReadOnlyListThreadGroupEvidence)!);

        Assert.Equal(expected.ToJsonString(), groups.ToJsonString());
        Assert.Equal(report.Threads, lastPage.GetProperty("threads").GetInt32());
        Assert.Equal(report.Groups.Count, lastPage.GetProperty("page").GetProperty("total").GetInt32());
        Assert.Equal(JsonSerializer.Serialize(report.Status, AnalysisJsonContext.Default.AnalysisStatus), lastPage.GetProperty("status").GetRawText());
    }

    private static T Cli<T>(string[] args, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(args, output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error.ToString());
        return JsonSerializer.Deserialize(output.ToString(), type)!;
    }

    // The CLI's items as the server sends them, paths removed, and the items the tool sent.
    private static void AssertSameJson<T>(T expected, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, JsonArray actual) =>
        Assert.Equal(new McpRedactor(includePaths: false, includeExceptionMessages: false).Finish(JsonSerializer.SerializeToNode(expected, type)!).ToJsonString(), actual.ToJsonString());

    private static void AssertSameJson<T>(T expected, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, JsonElement actual) =>
        AssertSameJson(expected, type, JsonNode.Parse(actual.GetRawText())!.AsArray());

    // list_locks pages the report of the CLI's locks command.
    private static void AssertSameLocksAsCli(string dump, JsonElement lastPage, JsonArray locks)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["locks", dump, "--json"], output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error.ToString());
        LockReport report = JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.LockReport)!;

        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: false);
        Assert.Equal(redactor.Finish(JsonSerializer.SerializeToNode(report.Locks.Items, McpJsonContext.Default.IReadOnlyListLockEntry)!).ToJsonString(), locks.ToJsonString());
        Assert.Equal(JsonSerializer.SerializeToNode(report.UnknownWaiters, McpJsonContext.Default.IReadOnlyListThreadRef)!.ToJsonString(), JsonNode.Parse(lastPage.GetProperty("unknownWaiters").GetRawText())!.ToJsonString());
        Assert.Equal((report.Waiting, report.Locks.Total), (lastPage.GetProperty("waiting").GetInt32(), lastPage.GetProperty("page").GetProperty("total").GetInt32()));
        Assert.Equal(JsonSerializer.Serialize(report.Status, AnalysisJsonContext.Default.AnalysisStatus), lastPage.GetProperty("status").GetRawText());
    }

    // list_types pages the census of the CLI's types command; type names are sent as the dump names them.
    private static void AssertSameTypesAsCli(string dump, JsonElement lastPage, List<LiveType> types)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["types", dump, "--json", "--top", "0"], output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error.ToString());
        TypeReport report = JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.TypeReport)!;

        Assert.Equal(report.Types?.Items ?? [], types);
        Assert.Equal(report.Heap, lastPage.GetProperty("heap").Deserialize(AnalysisJsonContext.Default.LiveHeapTotals));
        Assert.Equal(JsonSerializer.Serialize(report.Status, AnalysisJsonContext.Default.AnalysisStatus), lastPage.GetProperty("status").GetRawText());
    }

    // list_objects lists what the CLI's objects command lists, in the same order.
    private static void AssertSameObjectsAsCli(string dump, string type, JsonElement lastPage, List<HeapObject> listed)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["objects", dump, "--type", type, "--json", "--top", listed.Count.ToString(CultureInfo.InvariantCulture)], output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error.ToString());
        ObjectListReport report = JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.ObjectListReport)!;

        Assert.Equal((report.Status, report.ReasonCode), (lastPage.GetProperty("status").Deserialize(AnalysisJsonContext.Default.AnalysisStatus), lastPage.GetProperty("reasonCode").Deserialize(AnalysisJsonContext.Default.NullableOutcomeReason)));
        Assert.Equal(report.Heap, lastPage.GetProperty("heap").Deserialize(AnalysisJsonContext.Default.LiveHeapTotals));
        Assert.Equal(report.Objects!.Items, listed);
    }

    // get_memory measures what the CLI's memory command measures, with or without the free space.
    private static MemoryReport AssertSameMemoryAsCli(string dump, JsonElement view, bool freeSpace)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(freeSpace ? ["memory", dump, "--json"] : ["memory", dump, "--json", "--no-free-space"], output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error.ToString());
        MemoryReport report = JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.MemoryReport)!;

        var expected = new JsonObject
        {
            ["schemaVersion"] = report.SchemaVersion,
            ["status"] = JsonSerializer.SerializeToNode(report.Status, AnalysisJsonContext.Default.AnalysisStatus),
            ["reasonCode"] = JsonSerializer.SerializeToNode(report.ReasonCode, AnalysisJsonContext.Default.NullableOutcomeReason),
            ["note"] = report.Note,
            ["source"] = JsonSerializer.SerializeToNode(report.Source, AnalysisJsonContext.Default.MemoryMapKind),
            ["totals"] = JsonSerializer.SerializeToNode(report.Totals, AnalysisJsonContext.Default.MemoryTotals),
            ["processCounters"] = JsonSerializer.SerializeToNode(report.ProcessCounters, AnalysisJsonContext.Default.ProcessMemoryCounters),
            ["categories"] = JsonSerializer.SerializeToNode(report.Categories, AnalysisJsonContext.Default.IReadOnlyListMemoryCategoryNode),
        };
        var actual = new JsonObject();
        foreach ((string name, _) in expected)
        {
            actual[name] = JsonNode.Parse(view.GetProperty(name).GetRawText());
        }

        Assert.Equal(expected.ToJsonString(), actual.ToJsonString());
        return report;
    }

    // The top-level category that costs the most, as get_memory ranks them for its hint: native memory by its written
    // pages off Windows, as DM0200 counts it; none for a partial report.
    private static MemoryCategory? LargestCost(MemoryReport report) =>
        report.Status == AnalysisStatus.Complete
            ? report.Categories.MaxBy(c => (c.Category == MemoryCategory.NativeUnclaimed && report.Source != MemoryMapKind.MinidumpMemoryInfo ? c.WrittenBytes : c.Bytes) ?? 0)?.Category
            : null;

    // The one call of this tool that a result suggests next.
    private static JsonElement Hint(JsonElement view, string tool) =>
        view.GetProperty("next").EnumerateArray().Single(h => h.GetProperty("tool").GetString() == tool);

    private static void AssertHint(JsonElement hint, string tool, JsonObject arguments)
    {
        Assert.Equal(tool, hint.GetProperty("tool").GetString());
        Assert.Equal(arguments.ToJsonString(), JsonNode.Parse(hint.GetProperty("arguments").GetRawText())!.ToJsonString());
    }

    // find_roots finds what the CLI's roots command finds, page by page.
    private static void AssertSameRootsAsCli(string dump, string address, JsonElement lastPage, List<RootPath> paths)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["roots", dump, address, "--json", "--max-paths", "0"], output, error, TestContext.Current.CancellationToken);
        Assert.Equal(CliApp.Success, exitCode);
        RootPathReport report = JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.RootPathReport)!;

        Assert.Equal(report.Target, lastPage.GetProperty("target").Deserialize(AnalysisJsonContext.Default.HeapObject));
        Assert.Equal((report.Live, report.UnscannedThreadStacks), (lastPage.GetProperty("live").GetBoolean(), lastPage.GetProperty("unscannedThreadStacks").GetInt32()));
        Assert.Equal(report.Roots!.Total, lastPage.GetProperty("page").GetProperty("total").GetInt32());
        Assert.Equal(
            JsonSerializer.Serialize(report.Roots.Items, AnalysisJsonContext.Default.IReadOnlyListRootPath),
            JsonSerializer.Serialize<IReadOnlyList<RootPath>>(paths, AnalysisJsonContext.Default.IReadOnlyListRootPath));
    }

    // find_referrers lists what the CLI's referrers command lists, page by page.
    private static void AssertSameReferrersAsCli(string dump, string address, JsonElement lastPage, List<Referrer> referrers)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["referrers", dump, address, "--json", "--top", "0"], output, error, TestContext.Current.CancellationToken);
        Assert.Equal(CliApp.Success, exitCode);
        ReferrerReport report = JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.ReferrerReport)!;

        Assert.Equal(report.Target, lastPage.GetProperty("target").Deserialize(AnalysisJsonContext.Default.HeapObject));
        Assert.Equal(report.Roots, lastPage.GetProperty("roots").Deserialize(AnalysisJsonContext.Default.IReadOnlyListPathRoot));
        Assert.Equal(report.Referrers!.ByType, lastPage.GetProperty("byType").Deserialize(AnalysisJsonContext.Default.IReadOnlyListReferrerTypeCount));
        Assert.Equal((report.Referrers.Total, report.Referrers.Matching), (lastPage.GetProperty("total").GetInt32(), lastPage.GetProperty("page").GetProperty("total").GetInt32()));
        Assert.Equal(report.Referrers.Items, referrers);
    }

    // get_retained pages the report of the CLI's retained command, measured once with every item listed.
    private static void AssertSameRetainedAsCli(string dump, JsonElement lastOwnerPage, List<RetainedOwner> owners, List<RetainedRoot> roots, Dictionary<string, int> totals)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["retained", dump, "--json", "--top", "0", "--min-bytes", RetainedMinBytes.ToString(CultureInfo.InvariantCulture)], output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error.ToString());
        RetainedReport report = JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.RetainedReport)!;

        Assert.Equal(
            JsonSerializer.Serialize(report.Owners?.Items ?? [], AnalysisJsonContext.Default.IReadOnlyListRetainedOwner),
            JsonSerializer.Serialize<IReadOnlyList<RetainedOwner>>(owners, AnalysisJsonContext.Default.IReadOnlyListRetainedOwner));
        Assert.Equal(report.Roots?.Items ?? [], roots);
        Assert.Equal((report.Owners?.Total ?? -1, report.Roots?.Total ?? -1), (totals["owners"], totals["roots"]));
        Assert.Equal(report.Heap, lastOwnerPage.GetProperty("heap").Deserialize(AnalysisJsonContext.Default.RetainedHeap));
        Assert.Equal(report.Owners?.SignatureVersion, lastOwnerPage.GetProperty("signatureVersion").GetString());
        Assert.Equal(JsonSerializer.Serialize(report.Status, AnalysisJsonContext.Default.AnalysisStatus), lastOwnerPage.GetProperty("status").GetRawText());
    }

    // what_if measures what the CLI's whatif command measures.
    private static void AssertSameWhatIfAsCli(string dump, string cut, JsonElement view)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["whatif", dump, "--cut", cut, "--json", "--top", "20", "--min-bytes", RetainedMinBytes.ToString(CultureInfo.InvariantCulture)], output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error.ToString());
        WhatIfReport report = JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.WhatIfReport)!;

        var expected = new JsonObject
        {
            ["cuts"] = JsonSerializer.SerializeToNode(report.Cuts, AnalysisJsonContext.Default.IReadOnlyListWhatIfCut),
            ["before"] = JsonSerializer.SerializeToNode(report.Before, AnalysisJsonContext.Default.HeapTotals),
            ["after"] = JsonSerializer.SerializeToNode(report.After, AnalysisJsonContext.Default.HeapTotals),
            ["freed"] = JsonSerializer.SerializeToNode(report.Freed, AnalysisJsonContext.Default.FreedObjects),
            ["owners"] = JsonSerializer.SerializeToNode(report.Owners, AnalysisJsonContext.Default.RetainedOwners),
        };
        var actual = new JsonObject();
        foreach (string name in (string[])["cuts", "before", "after", "freed", "owners"])
        {
            actual[name] = JsonNode.Parse(view.GetProperty(name).GetRawText());
        }

        Assert.Equal(expected.ToJsonString(), actual.ToJsonString());
        Assert.True(report.Freed!.Bytes > 0, $"Cutting {cut} frees nothing.");
    }

    // get_object reads what the CLI's object command reads; string text and the elements of arrays of primitives are withheld.
    private static void AssertSameObjectAsCli(string dump, string address, JsonElement lastPage, List<ArrayElement> elements)
    {
        ObjectReport report = CliObject(dump, address, "--max-elements", "100");
        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: false);

        Assert.Equal(report.Target, lastPage.GetProperty("target").Deserialize(AnalysisJsonContext.Default.HeapObject));
        Assert.Equal(
            (report.MethodTable, report.TypeModule, report.TypeToken),
            (lastPage.GetProperty("methodTable").GetString(), lastPage.GetProperty("typeModule").GetString(), lastPage.GetProperty("typeToken").GetString()));
        Assert.Equal(report.Header, lastPage.GetProperty("header").Deserialize(AnalysisJsonContext.Default.ObjectHeader));
        Assert.Equal(
            JsonSerializer.Serialize(report.Exception is { } exception ? redactor.Exception(exception, Limits.DefaultFrames) : null, AnalysisJsonContext.Default.ExceptionDetail),
            JsonSerializer.Serialize(lastPage.GetProperty("exception").Deserialize(AnalysisJsonContext.Default.ExceptionDetail), AnalysisJsonContext.Default.ExceptionDetail));
        Assert.Equal(JsonValueKind.Null, lastPage.GetProperty("retained").ValueKind);
        Assert.Equal(
            JsonSerializer.Serialize(report.Fields, AnalysisJsonContext.Default.IReadOnlyListObjectField),
            JsonSerializer.Serialize(lastPage.GetProperty("fields").Deserialize(AnalysisJsonContext.Default.IReadOnlyListObjectField), AnalysisJsonContext.Default.IReadOnlyListObjectField));
        Assert.Equal(
            JsonSerializer.Serialize(redactor.Elements(report.Elements)?.Items ?? [], AnalysisJsonContext.Default.IReadOnlyListArrayElement),
            JsonSerializer.Serialize<IReadOnlyList<ArrayElement>>(elements, AnalysisJsonContext.Default.IReadOnlyListArrayElement));
        Assert.Equal(redactor.Text(report.Text), lastPage.GetProperty("text").Deserialize(AnalysisJsonContext.Default.StringText));
        // The layout's parts as the command line lays them out, its bytes withheld.
        ObjectLayout? layout = lastPage.GetProperty("layout").Deserialize(AnalysisJsonContext.Default.ObjectLayout);
        Assert.NotNull(layout);
        Assert.Equal(report.Layout!.Parts, layout.Parts);
        Assert.Equal((report.Layout.PointerSize, report.Layout.Boxed, report.Layout.HeaderWord), (layout.PointerSize, layout.Boxed, layout.HeaderWord));
        Assert.Equal(redactor.Layout(report.Layout)?.Bytes, layout.Bytes);
        Assert.Null(layout.Bytes);
        Assert.Equal(redactor.Redactions.ObjectContents, lastPage.GetProperty("redactions").GetProperty("objectContents").GetInt32());
    }

    private static ObjectReport CliObject(string dump, string address, params string[] options)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["object", dump, address, "--json", .. options], output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode == CliApp.Success, error.ToString());
        return JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.ObjectReport)!;
    }

    // Exception messages are free text the dumped program wrote; the server withholds them by default.
    private static void AssertExceptionMessagesWithheld(JsonElement evidence)
    {
        JsonElement exception = evidence.TryGetProperty("exception", out JsonElement value) ? value : default;
        while (exception.ValueKind == JsonValueKind.Object)
        {
            Assert.Equal(JsonValueKind.Null, exception.GetProperty("message").ValueKind);
            exception = exception.TryGetProperty("innerException", out value) ? value : default;
        }
    }

    private static void SaveSamples(string id, List<(string Schema, string Text)> results)
    {
        if (Environment.GetEnvironmentVariable(SampleVariable) is not { Length: > 0 } root)
        {
            return;
        }

        foreach (var (group, index) in results.GroupBy(r => r.Schema).SelectMany(g => g.Select((r, i) => (r, i))))
        {
            string folder = Path.Combine(root, "mcp", group.Schema);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, $"{id}.{index}.json"), group.Text[(DumpMinerTools.Preamble.Length + 1)..]);
        }
    }

    /// <summary>
    /// list_async offers the chains of the calls that may wait forever, the gravest verdict first, and lists only those;
    /// it offers none where every call can go on.
    /// </summary>
    [Theory]
    [InlineData("async-hang.net11.0", "hung")]
    [InlineData("async-lock-leak.net11.0", "hung")]
    [InlineData("async-static-gate.net11.0", "only-static-fields")]
    [InlineData("async-waits.net11.0", null)]
    public async Task List_async_offers_the_calls_that_may_wait_forever(string id, string? gravest)
    {
        string dump = CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == id) ?? throw SkipNoCorpus();
        McpServerProcess server = fixture.Server;
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;

        JsonElement all = await server.CallOkAsync("list_async", new { handle, maxItems = 1, maxFrames = 1 });
        JsonElement[] offered = [.. all.GetProperty("next").EnumerateArray().Where(n => n.GetProperty("tool").GetString() == "list_async" && n.GetProperty("arguments").TryGetProperty("wait", out _))];
        if (gravest is null)
        {
            Assert.Empty(offered);
            Assert.All(all.GetProperty("methods").EnumerateArray(), m => Assert.Equal(0, m.GetProperty("waits").GetProperty("hung").GetInt32()));
        }
        else
        {
            JsonElement hint = Assert.Single(offered);
            AssertHint(hint, "list_async", new JsonObject { ["handle"] = handle, ["wait"] = gravest });
            JsonElement stuck = await server.CallOkAsync("list_async", new { handle, wait = gravest, maxItems = 50 });
            JsonElement[] chains = [.. stuck.GetProperty("chains").EnumerateArray()];
            Assert.NotEmpty(chains);
            Assert.All(chains, c => Assert.Contains(c.GetProperty("frames").EnumerateArray(), f => f.GetProperty("wait").GetString() == gravest));
        }

        await server.CallOkAsync("close_dump", new { handle });
    }

    /// <summary>A minidump has no heap: the heap tools say so, with nothing to page and no call to follow.</summary>
    [Fact]
    public async Task A_minidump_has_no_heap_to_measure()
    {
        string mini = CorpusDumps().Select(d => Path.Combine(Path.GetDirectoryName(d)!, "dump.mini.dmp")).FirstOrDefault(File.Exists) ?? throw SkipNoCorpus();
        McpServerProcess server = fixture.Server;
        string handle = (await server.CallOkAsync("open_dump", new { path = mini })).GetProperty("handle").GetString()!;

        JsonElement retained = await server.CallOkAsync("get_retained", new { handle });
        JsonElement whatIf = await server.CallOkAsync("what_if", new { handle, cuts = (string[])["root:Shop.Cache.Entries"] });
        JsonElement[] lists =
        [
            await server.CallOkAsync("list_handles", new { handle }),
            await server.CallOkAsync("get_finalizer_queue", new { handle, list = "objects" }),
            await server.CallOkAsync("list_exceptions", new { handle }),
            await server.CallOkAsync("list_timers", new { handle }),
            await server.CallOkAsync("list_async", new { handle }),
        ];
        JsonElement pool = await server.CallOkAsync("get_threadpool", new { handle });
        await server.CallOkAsync("close_dump", new { handle });

        Assert.All(lists, list =>
        {
            Assert.Equal(("failed", "heap-not-in-dump"), (list.GetProperty("status").GetString(), list.GetProperty("reasonCode").GetString()));
            Assert.Equal((0, JsonValueKind.Null), (list.GetProperty("page").GetProperty("total").GetInt32(), list.GetProperty("page").GetProperty("nextCursor").ValueKind));
            Assert.Empty(list.GetProperty("next").EnumerateArray());
        });

        Assert.Equal(("partial", "heap-not-in-dump", JsonValueKind.Null), (pool.GetProperty("status").GetString(), pool.GetProperty("reasonCode").GetString(), pool.GetProperty("queues").ValueKind));
        Assert.Equal(("failed", "heap-not-in-dump"), (retained.GetProperty("status").GetString(), retained.GetProperty("reasonCode").GetString()));
        Assert.All((string[])["heap", "signatureVersion", "page", "owners", "roots"], name => Assert.Equal(JsonValueKind.Null, retained.GetProperty(name).ValueKind));
        Assert.Empty(retained.GetProperty("next").EnumerateArray());
        Assert.Equal(("failed", "heap-not-in-dump"), (whatIf.GetProperty("status").GetString(), whatIf.GetProperty("reasonCode").GetString()));
        Assert.All((string[])["before", "after", "freed", "owners"], name => Assert.Equal(JsonValueKind.Null, whatIf.GetProperty(name).ValueKind));
        JsonElement cut = Assert.Single(whatIf.GetProperty("cuts").EnumerateArray());
        Assert.Equal(("root:Shop.Cache.Entries", JsonValueKind.Null), (cut.GetProperty("cut").GetString(), cut.GetProperty("matchedReferences").ValueKind));
    }

    internal static Exception SkipNoCorpus() => Xunit.Sdk.SkipException.ForSkip($"Set {CorpusVariable} to a generated corpus to run this test.");
}

/// <summary>One server for every corpus case, as one agent session would use it.</summary>
public sealed class McpServerFixture : IAsyncLifetime
{
    public McpServerProcess Server { get; private set; } = null!;

    public async ValueTask InitializeAsync() => Server = await DumpMinerProcess.StartServerAsync();

    public ValueTask DisposeAsync() => Server.DisposeAsync();
}
