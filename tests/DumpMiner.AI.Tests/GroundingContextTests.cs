// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DumpMiner.AI;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Tests.Analysis;

namespace DumpMiner.Tests.AI;

public sealed class GroundingContextTests
{
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly ExplanationRequest All = new() { FindingIds = [], IncludeExceptionMessages = false, IncludePaths = false };

    [Fact]
    public void Paths_never_leave_even_inside_free_text()
    {
        string json = GroundingContext.Build(ReportWithPaths(), All).Json;

        Assert.DoesNotContain("Jane", json, StringComparison.Ordinal);
        Assert.DoesNotContain("jane", json, StringComparison.Ordinal);
        Assert.DoesNotContain("shop.dmp", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Program Files", json, StringComparison.Ordinal);
        Assert.DoesNotContain(@"\\build", json, StringComparison.Ordinal);
        Assert.Contains("Could not load <path>", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Paths_in_text_are_sent_only_when_asked_for()
    {
        string json = GroundingContext.Build(ReportWithPaths(), All with { IncludePaths = true }).Json;

        Assert.Contains("/home/jane/.dotnet/dac.so", json, StringComparison.Ordinal);
        Assert.DoesNotContain("<path>", json, StringComparison.Ordinal);
        Assert.DoesNotContain("shop.dmp", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Program Files", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Exception_messages_are_withheld_unless_asked_for()
    {
        AnalysisReport report = SampleReport.Create();

        GroundingContext withheld = GroundingContext.Build(report, All);
        GroundingContext included = GroundingContext.Build(report, All with { IncludeExceptionMessages = true });

        Assert.DoesNotContain("Cache is full.", withheld.Json, StringComparison.Ordinal);
        Assert.Contains("\"messageWithheld\":true", withheld.Json, StringComparison.Ordinal);
        Assert.Equal(2, withheld.WithheldExceptionMessages);
        Assert.Contains("Cache is full.", included.Json, StringComparison.Ordinal);
        Assert.Equal(0, included.WithheldExceptionMessages);
    }

    [Fact]
    public void An_inner_exceptions_kept_stack_is_sent_without_folders_and_without_what_is_no_frame()
    {
        AnalysisReport sample = SampleReport.Create();
        var thrown = (ExceptionEvidence)sample.Evidence["E6"];
        ExceptionDetail inner = thrown.Exception.InnerException!;
        AnalysisReport report = sample with
        {
            Evidence = new Dictionary<string, Evidence>(sample.Evidence)
            {
                ["E6"] = thrown with { Exception = thrown.Exception with { InnerException = inner with { KeptStack = inner.KeptStack! with { Lines = [.. inner.KeptStack.Lines, "Quota of jane@example.com"], LineCount = 4 } } } },
            },
        };

        GroundingContext withheld = GroundingContext.Build(report, All);
        GroundingContext included = GroundingContext.Build(report, All with { IncludeExceptionMessages = true, IncludePaths = true });

        JsonNode exception = JsonNode.Parse(withheld.Json)!["evidence"]!["E6"]!["exception"]!;
        Assert.Equal(3, (int?)exception["innerExceptionCount"]);
        JsonNode sent = exception["innerException"]!["keptStack"]!;
        Assert.Equal((4, false), ((int?)sent["lineCount"], (bool?)sent["lineCountIsLowerBound"]));
        Assert.Equal(
            ["at System.GC.AllocateUninitializedArray[T](Int32 length, Boolean pinned)", "at Shop.Quotas.Read(String path) in Quotas.cs:line 12", "at Shop.Quotas..cctor()", "(message withheld)"],
            sent["lines"]!.AsArray().Select(static l => (string?)l));
        Assert.Equal(3, withheld.WithheldExceptionMessages);
        Assert.Contains("Quota of jane@example.com", included.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("src\\\\Shop", included.Json, StringComparison.Ordinal);
    }

    [Fact]
    public void What_was_null_is_sent_without_the_programs_strings_and_folders()
    {
        JsonNode sent = JsonNode.Parse(GroundingContext.Build(SampleReport.WithMissingValue(), All with { IncludeExceptionMessages = true, IncludePaths = true }).Json)!;

        const string Sentence = "Thread 4 was throwing System.InvalidOperationException: quotas[\"<withheld>\"].Limit was null.";
        Assert.Equal(Sentence, (string?)sent["verdict"]!["text"]);
        Assert.Contains(sent["findings"]!.AsArray(), f => (string?)f!["message"] == Sentence);
        JsonNode value = sent["evidence"]!["E6"]!["exception"]!["faultingValue"]!;
        Assert.Equal("quotas[\"<withheld>\"].Limit", (string?)value["expression"]);
        Assert.Equal("""{"file":"Cache.cs","line":42}""", value["source"]!.ToJsonString());
    }

    [Fact]
    public void The_message_given_to_FailFast_is_withheld_from_findings_verdict_and_evidence_unless_asked_for()
    {
        AnalysisReport report = SampleReport.WithFailFast();

        GroundingContext withheld = GroundingContext.Build(report, All);
        GroundingContext included = GroundingContext.Build(report, All with { IncludeExceptionMessages = true });

        Assert.DoesNotContain(SampleReport.FailFastMessage, withheld.Json, StringComparison.Ordinal);
        JsonNode sent = JsonNode.Parse(withheld.Json)!;
        Assert.Equal(
            "Thread 4 ended the process: Shop.Ledger.Post called Environment.FailFast with the message \"(message withheld)\".",
            sent["verdict"]!["text"]!.GetValue<string>());
        Assert.True(sent["evidence"]!["E9"]!["messageWithheld"]!.GetValue<bool>());
        Assert.Equal("Shop.Ledger.Post", sent["evidence"]!["E9"]!["caller"]!.GetValue<string>());

        // The sample's exception message and failed rule, and the FailFast message in the finding, the verdict and the evidence.
        Assert.Equal(5, withheld.WithheldExceptionMessages);
        Assert.Contains(SampleReport.FailFastMessage, included.Json, StringComparison.Ordinal);
        Assert.Equal(0, included.WithheldExceptionMessages);
    }

    [Fact]
    public void Only_the_innermost_frames_of_a_stack_are_sent()
    {
        Frame[] frames = [.. Enumerable.Range(0, 20).Select(i => new Frame { Kind = FrameKind.Managed, Name = $"Shop.Deep.Level{i}", Module = "Shop.dll", InstructionPointer = "0x1" })];
        AnalysisReport sample = SampleReport.Create();
        AnalysisReport report = sample with
        {
            Evidence = new Dictionary<string, Evidence>(sample.Evidence) { ["E1"] = ((ThreadGroupEvidence)sample.Evidence["E1"]) with { Frames = frames, FrameCount = 20 } },
        };

        GroundingContext context = GroundingContext.Build(report, All);

        JsonArray sent = JsonNode.Parse(context.Json)!["evidence"]!["E1"]!["frames"]!.AsArray();
        Assert.Equal(GroundingContext.FramesPerStack, sent.Count);
        Assert.Equal("Shop.Deep.Level0 (Shop.dll)", sent[0]!.GetValue<string>());
        Assert.Equal(20 - GroundingContext.FramesPerStack, context.OmittedFrames);
        Assert.DoesNotContain("instructionPointer", context.Json, StringComparison.Ordinal);
    }

    [Fact]
    public void Message_of_a_failed_rule_is_withheld_unless_asked_for()
    {
        AnalysisReport report = SampleReport.Create();

        GroundingContext withheld = GroundingContext.Build(report, All);
        GroundingContext included = GroundingContext.Build(report, All with { IncludeExceptionMessages = true });

        Assert.DoesNotContain("the stack could not be read", withheld.Json, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException: (message withheld)", withheld.Json, StringComparison.Ordinal);
        Assert.Equal(2, withheld.WithheldExceptionMessages);
        Assert.Contains("the stack could not be read", included.Json, StringComparison.Ordinal);
        Assert.Equal(0, included.WithheldExceptionMessages);
    }

    [Fact]
    public void Message_of_a_rule_that_failed_because_the_engine_crashed_is_sent()
    {
        AnalysisReport sample = SampleReport.Create();
        RuleRun crashed = sample.Rules.First(r => r.Outcome == RuleOutcome.Failed) with
        {
            Message = "The analysis engine stopped while the check ran (exit code 139).",
            ReasonCode = OutcomeReason.EngineCrashed,
        };
        AnalysisReport report = sample with { Rules = [.. sample.Rules.Select(r => r.RuleId == crashed.RuleId ? crashed : r)] };

        Assert.Contains("The analysis engine stopped while the check ran (exit code 139).", GroundingContext.Build(report, All).Json, StringComparison.Ordinal);
    }

    private static readonly CaughtBy Caught = new()
    {
        Method = "Shop.Ledger.TryTransfer",
        MethodDesc = "0x7f5a0c3b1f28",
        CatchType = "System.InvalidOperationException",
        FilterOffset = null,
        PassedAt = 0x12,
        TryOffset = 0x10,
        TryLength = 0x08,
        HandlerOffset = 0x18,
        HandlerLength = 0x0c,
        RunsAt = 0x1a,
        Source = new SourceLocation("/src/Shop/Ledger.cs", 57, 13),
        SourceNote = null,
    };

    private static readonly FinallyRun Finally = new()
    {
        Method = "Shop.Ledger.Post",
        MethodDesc = "0x7f5a0c3b1f40",
        CatchMethod = "Shop.Ledger.TryTransfer",
        PassedAt = 0x08,
        TryOffset = 0x06,
        TryLength = 0x0a,
        HandlerOffset = 0x10,
        HandlerLength = 0x07,
        RunsAt = 0x12,
        Source = new SourceLocation("/src/Shop/Ledger.cs", 81, 9),
        SourceNote = null,
    };

    [Fact]
    public void An_exception_on_its_way_to_a_catch_is_sent_with_the_finally_block_that_runs()
    {
        AnalysisReport sample = SampleReport.Create();
        AnalysisReport report = sample with
        {
            Evidence = new OrderedDictionary<string, Evidence>(sample.Evidence) { ["E6"] = (ExceptionEvidence)sample.Evidence["E6"] with { RunsFinally = Finally } },
        };

        JsonNode evidence = JsonNode.Parse(GroundingContext.Build(report, All).Json)!["evidence"]!;

        Assert.Equal(
            """{"method":"Shop.Ledger.Post","catchMethod":"Shop.Ledger.TryTransfer","file":"Ledger.cs","line":81}""",
            evidence["E6"]!["runsFinally"]!.ToJsonString());
        Assert.Null(evidence["E6"]!["caughtBy"]);
        Assert.Null(JsonNode.Parse(GroundingContext.Build(sample, All).Json)!["evidence"]!["E6"]!["runsFinally"]);
    }

    [Fact]
    public void A_caught_exception_is_sent_with_its_catch_by_method_type_file_name_and_line_never_with_the_path_the_PDB_records()
    {
        AnalysisReport sample = SampleReport.Create();
        AnalysisReport report = sample with
        {
            Evidence = new OrderedDictionary<string, Evidence>(sample.Evidence) { ["E6"] = (ExceptionEvidence)sample.Evidence["E6"] with { CaughtBy = Caught } },
        };
        foreach (bool paths in (bool[])[false, true])
        {
            JsonNode evidence = JsonNode.Parse(GroundingContext.Build(report, All with { IncludePaths = paths }).Json)!["evidence"]!;

            Assert.Equal(
                """{"method":"Shop.Ledger.TryTransfer","catchType":"System.InvalidOperationException","file":"Ledger.cs","line":57}""",
                evidence["E6"]!["caughtBy"]!.ToJsonString());
            Assert.DoesNotContain("/src/Shop", evidence.ToJsonString(), StringComparison.Ordinal);
        }

        // An exception the dump does not show caught says nothing about a catch.
        Assert.Null(JsonNode.Parse(GroundingContext.Build(sample, All).Json)!["evidence"]!["E6"]!["caughtBy"]);
    }

    // A report of many hung methods must still fit a small model: the calls of one method look alike, so each shows fewer,
    // while the count still says how many there are.
    [Theory]
    [InlineData(1, 5)]
    [InlineData(5, 5)]
    [InlineData(9, 2)]
    [InlineData(40, 1)]
    public void Hung_calls_are_sent_fewer_of_each_method_the_more_methods_there_are(int methods, int sent)
    {
        AnalysisReport sample = SampleReport.Create();
        var hung = (AsyncCallsEvidence)sample.Evidence["E8"];
        string[] ids = [.. Enumerable.Range(100, methods).Select(static i => $"E{i}")];
        AnalysisReport report = sample with
        {
            Evidence = new OrderedDictionary<string, Evidence>(sample.Evidence.Where(static e => e.Key != "E8")
                .Concat(ids.Select(id => KeyValuePair.Create<string, Evidence>(id, hung with { Count = 12, Calls = [.. Enumerable.Repeat(hung.Calls[0], 12)] })))),
            Findings = [sample.Findings[0] with { EvidenceIds = [.. sample.Findings[0].EvidenceIds.Where(static id => id != "E8"), .. ids] }, .. sample.Findings.Skip(1)],
        };

        JsonNode evidence = JsonNode.Parse(GroundingContext.Build(report, All).Json)!["evidence"]!;

        Assert.All(ids, id => Assert.Equal((12, sent), (evidence[id]!["count"]!.GetValue<int>(), evidence[id]!["calls"]!.AsArray().Count)));
    }

    // A process in which hundreds of threads fail at once, each at another place, gives a finding for each: more than a model reads.
    [Fact]
    public void Of_a_report_too_long_for_a_model_the_most_important_findings_are_sent()
    {
        AnalysisReport report = SampleReport.WithManyThrown(findings: 300, threadsEach: 1);
        Finding last = report.Findings[^1];
        report = report with { Findings = [.. report.Findings.SkipLast(1).Select(static f => f with { Severity = Severity.Medium }), last] };

        GroundingContext context = GroundingContext.Build(report, All);

        JsonNode sent = JsonNode.Parse(context.Json)!;
        string[] findings = [.. sent["findings"]!.AsArray().Select(static f => f!["id"]!.GetValue<string>())];
        Assert.InRange(context.Json.Length, GroundingContext.MaxCharacters * 9 / 10, GroundingContext.MaxCharacters);
        Assert.Equal([last.Id, .. report.Findings.Take(findings.Length - 1).Select(static f => f.Id)], findings);
        Assert.All(report.Findings, f => Assert.Equal(findings.Contains(f.Id), context.Contains(f.Id)));
        Assert.All(report.Findings, f => Assert.Equal(findings.Contains(f.Id), context.Contains(f.EvidenceIds[0])));
        Assert.Equal((300 - findings.Length, 300 - findings.Length), (context.OmittedFindings, context.OmittedEvidence));
        JsonNode rule = Assert.Single(sent["rules"]!.AsArray())!;
        Assert.Equal((findings.Length, 300 - findings.Length), (rule["findingIds"]!.AsArray().Count, rule["findingsLeftOut"]!.GetValue<int>()));

        // The messages of the exceptions that were left out were not sent either.
        Assert.Equal(300, context.WithheldExceptionMessages);
    }

    [Fact]
    public void Of_a_finding_with_hundreds_of_threads_the_first_few_are_sent()
    {
        AnalysisReport report = SampleReport.WithManyThrown(findings: 1, threadsEach: 400);

        GroundingContext context = GroundingContext.Build(report, All);

        JsonNode finding = Assert.Single(JsonNode.Parse(context.Json)!["findings"]!.AsArray())!;
        const int Sent = ReportExcerpt.Alike;
        Assert.InRange(context.Json.Length, 1, GroundingContext.MaxCharacters);
        Assert.Equal(report.Findings[0].EvidenceIds.Take(Sent), finding["evidenceIds"]!.AsArray().Select(static id => id!.GetValue<string>()));
        Assert.Equal((400 - Sent, 400 - Sent), (finding["evidenceLeftOut"]!.GetValue<int>(), finding["subjectsLeftOut"]!.GetValue<int>()));
        Assert.Equal((0, 400 - Sent), (context.OmittedFindings, context.OmittedEvidence));
        Assert.False(context.Contains(report.Findings[0].EvidenceIds[Sent]));
    }

    [Fact]
    public void Another_finding_of_a_long_report_can_be_asked_for()
    {
        AnalysisReport report = SampleReport.WithManyThrown(findings: 300, threadsEach: 1);

        GroundingContext context = GroundingContext.Build(report, All with { FindingIds = ["F299"] });

        Assert.True(context.Contains("F299"));
        Assert.Equal((0, 0), (context.OmittedFindings, context.OmittedEvidence));
        Assert.DoesNotContain("LeftOut", context.Json, StringComparison.Ordinal);
    }

    [Fact]
    public void A_hung_call_is_sent_with_the_name_of_the_file_it_waits_in_and_the_line_never_with_the_path_the_PDB_records()
    {
        foreach (bool paths in (bool[])[false, true])
        {
            JsonNode evidence = JsonNode.Parse(GroundingContext.Build(SampleReport.Create(), All with { IncludePaths = paths }).Json)!["evidence"]!;
            JsonArray calls = evidence["E8"]!["calls"]!.AsArray();

            Assert.Equal("""{"file":"Checkout.cs","line":41}""", calls[0]!["waitsAt"]!.ToJsonString());
            // A call whose await is not known says nothing about where it waits.
            Assert.Null(calls[1]!["waitsAt"]);
            Assert.DoesNotContain("/src/Shop", evidence.ToJsonString(), StringComparison.Ordinal);
        }
    }

    // A new property in the report must not reach a model unnoticed: add it here only after deciding it may be sent.
    [Fact]
    public void Only_reviewed_properties_are_sent()
    {
        string[] reviewed =
        [
            "abortMessage", "abortMessageWithheld", "address", "architecture", "awaits", "basis", "call", "caller", "calls", "catchMethod", "catchType", "caughtBy",
            "clears", "code",
            "compared", "confidence", "count", "countClearing", "countMissing", "countModules", "countNotRead", "countOfOthers", "countReaders", "creations",
            "cxxException", "doubt", "dump", "duringGarbageCollection", "effect", "error", "evidence", "evidenceIds", "exception", "exceptionCode", "explanation",
            "expression", "failFast", "fault", "faultAccess", "faultAddress", "faultingValue", "faultLocation", "field", "file", "fileVersion", "findingIds", "findings",
            "frameCount", "frameCountIsLowerBound", "frames", "from", "function", "generation", "generations", "guardCheckedTarget", "heapCount", "heapFailure", "holder",
            "hResult", "id", "inConstructor", "innerException", "innerExceptionCount", "inRuntime", "instruction", "instructionAddress", "isArgument", "isServerGC", "items", "keptStack", "kind", "length",
            "limits", "line", "lineCount", "lineCountIsLowerBound", "lines", "links", "location", "lockObject", "locks", "managedHeapBytes", "managedThreadId", "member", "message", "messageWithheld",
            "method", "missing", "module", "modulesNotRead", "name", "nativeMethod", "notChecked", "notFollowed", "noTraits", "offset", "operationName", "origin", "os",
            "osThreadId", "outcome", "owner", "parameter", "parameters", "parentSpanId", "pointerOrigin", "problem", "problems", "property", "protection", "reasonCode",
            "recordedIn", "recursion", "recursionSource", "register", "registers", "relation", "returnAddresses", "role", "root", "ruleId", "rules", "runsFinally", "runtimes", "sets",
            "setSince", "severity", "signal", "signalCode", "sizeBytes", "sometimes", "source", "sources", "spanId", "startTime", "status", "steps", "subjects",
            "symbolFrom", "target", "text", "thread", "threads", "title", "to", "total", "traceId", "traits", "truncated", "type", "unhandled", "unit", "unverifiable",
            "usage", "used", "uses", "value", "verdict", "version", "waiters", "waitsAt",
        ];
        AnalysisReport sample = SampleReport.WithFailFast();
        var fatal = (FatalErrorEvidence)sample.Evidence["E9"];
        AnalysisReport report = sample with
        {
            Evidence = new OrderedDictionary<string, Evidence>(sample.Evidence)
            {
                ["E6"] = (ExceptionEvidence)sample.Evidence["E6"] with { CaughtBy = Caught, RunsFinally = Finally },
                ["E9"] = fatal with
                {
                    NativeMethod = new MethodRef { Name = "Shop.Native.Memset" },
                    Recursion = ["Shop.Menu.Trail"],
                    RecursionSource = RecursionSource.ReturnAddresses,
                    ReturnAddresses = 10_701,
                    FaultLocation = new NativeCodeLocation { Address = "0x7f22160a706d", Module = "libshop.so", Function = "shop_fill", Offset = 0x1c, InRuntime = false },
                    DuringGarbageCollection = false,
                    AbortMessage = "free(): double free detected in tcache 2",
                    Fault = new NativeFault
                    {
                        RegistersFrom = SavedContextSource.SignalFrame,
                        ContextAddress = "0x7f67877c5300",
                        Instruction = new FaultInstruction { Address = "0x7f22160a706d", Bytes = "c5fc1101", Text = "vmovups ymmword ptr [rcx], ymm0", CodeFrom = CodeSource.Dump },
                        Operands = [new FaultOperand { Text = "ymmword ptr [rcx]", Address = "0xc", Size = 32, Access = OperandAccess.Write, Registers = [new RegisterValue("rcx", "0xc")], Faulted = true }],
                        Address = new FaultAddress { Address = "0xc", Kind = FaultAddressKind.NearNull, From = FaultAddressSource.Record, Meanings = [], Protection = null },
                        Registers = [new FaultRegister { Name = "rcx", Value = "0xc", PointsTo = null }],
                        PointerOrigin = new FaultPointerOrigin { Register = "rcx", Value = "0xc", Frame = 9, Method = new MethodRef { Name = "Shop.Pixels.Clear" }, IsArgument = true, Name = "buffer", Index = 0, Type = "System.IntPtr" },
                        Call = new FaultCall { Address = "0x7f2216000180", Location = "libshop.so!invoke+0x10", Text = "call qword ptr [rax+8]", Slot = "0x7ffdf474e608", Registers = [new RegisterValue("rax", "0x7ffdf474e600")] },
                        GuardCheckedTarget = null,
                        Explanation = ["Address 0xc lies in the first 64 KiB, where no memory is ever mapped."],
                        Limits = ["The managed frames' arguments and locals could not be read."],
                    },
                },
                ["E10"] = new CrashEvidence { Title = "SIGSEGV on thread 0x4d2", OSThreadId = 1234, Signal = 11, ExceptionCode = "0xc0000005", SignalCode = 1, FaultAddress = "0xc", RecordedIn = CrashRecordSource.ThreadStack },
                ["E11"] = new ILCheckEvidence
                {
                    Title = "The IL of Shop.Menu.Trail: 1 problem the runtime meets",
                    Method = new MethodRef { Name = "Shop.Menu.Trail", Signature = "Shop.Menu.Trail(Int32)" },
                    Origin = MethodILOrigin.Rejit,
                    RejitId = 2,
                    Problems = [new ILProblem(7, ILProblemEffect.TypeUnsafe, "StackUnexpected", "The instruction needs ref 'string' on the stack but finds Int32.", "Int32", "ref 'string'", null, null)],
                    Unverifiable = 1,
                    Limits = "ILVerify stopped at a stack deeper than the body's maxstack at IL_0009, so it did not check the code it had not reached.",
                },
                ["E12"] = SampleReport.Comparison,
                ["E13"] = SampleReport.WithUsage().Evidence["E9"],
            },
            Rules = [.. sample.Rules, sample.Rules[0] with { RuleId = "DM9010", FindingIds = [], EvidenceIds = ["E10", "E11", "E12", "E13"] }],
        };
        Assert.Equal(
            typeof(Evidence).GetCustomAttributes<JsonDerivedTypeAttribute>().Select(a => a.DerivedType).OrderBy(t => t.Name),
            report.Evidence.Values.Select(e => e.GetType()).Distinct().OrderBy(t => t.Name));
        var sent = new SortedSet<string>(StringComparer.Ordinal);

        foreach (bool include in (bool[])[false, true])
        {
            string json = GroundingContext.Build(report, All with { IncludeExceptionMessages = include }).Json;
            Assert.Equal(include, json.Contains("double free detected", StringComparison.Ordinal));
            Collect(JsonNode.Parse(json), sent);
        }

        Assert.Equal(reviewed.Order(StringComparer.Ordinal), sent);

        static void Collect(JsonNode? node, SortedSet<string> names, bool keysAreIds = false)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var (key, child) in obj)
                    {
                        if (!keysAreIds)
                        {
                            names.Add(key);
                        }

                        Collect(child, names, keysAreIds: key == "evidence" && !keysAreIds);
                    }

                    break;
                case JsonArray array:
                    foreach (JsonNode? child in array)
                    {
                        Collect(child, names);
                    }

                    break;
            }
        }
    }

    [Fact]
    public void How_an_object_compares_with_the_others_is_sent_without_the_texts_they_share()
    {
        string json = GroundingContext.Build(SampleReport.WithComparison(), All with { IncludeExceptionMessages = true, IncludePaths = true }).Json;
        JsonNode sent = JsonNode.Parse(json)!["evidence"]!["E9"]!;

        Assert.DoesNotContain(SampleReport.SharedText, json, StringComparison.Ordinal);
        Assert.Equal((420, 3), (sent["count"]!.GetValue<int>(), sent["countMissing"]!.GetValue<int>()));
        Assert.Equal(["Source", "State", "Entries"], sent["traits"]!.AsArray().Select(static t => t!["field"]!.GetValue<string>()));
        Assert.Equal(SampleReport.SharedText.Length, sent["traits"]![0]!["value"]!["length"]!.GetValue<int>());
        Assert.Equal("Frozen", sent["traits"]![1]!["value"]!["member"]!.GetValue<string>());
        Assert.Null(sent["query"]);
    }

    [Fact]
    public void Code_that_uses_a_field_is_sent_without_the_texts_it_quotes_and_with_the_first_places_only()
    {
        AnalysisReport sample = SampleReport.WithUsage();
        MemberUsage usage = SampleReport.Usage;
        MemberUse[] places = [.. Enumerable.Range(1, 9).Select(line => usage.Uses!.Items[0] with { Source = new SourceLocation("/src/Shop/Mail.cs", line, 1) })];
        AnalysisReport many = sample with
        {
            Evidence = new OrderedDictionary<string, Evidence>(sample.Evidence)
            {
                ["E9"] = new MemberUsageEvidence { Title = "Code", Usage = usage with { Uses = new MemberUses(9, 0, false, places) } },
            },
        };

        string json = GroundingContext.Build(sample, All with { IncludeExceptionMessages = true, IncludePaths = true }).Json;
        JsonNode sent = JsonNode.Parse(json)!["evidence"]!["E9"]!["usage"]!;
        JsonNode first = JsonNode.Parse(GroundingContext.Build(many, All).Json)!["evidence"]!["E9"]!["usage"]!["uses"]!;

        Assert.DoesNotContain(SampleReport.QuotedText, json, StringComparison.Ordinal);
        Assert.Equal("""{"expression":"account.Owner","kind":"dereferenced","target":"Shop.Customer.Name","method":"Shop.Mail.Greet","source":{"file":"Mail.cs","line":23}}""", sent["uses"]!["items"]![0]!.ToJsonString(Readable));
        Assert.Equal((14, true), (sent["uses"]!["total"]!.GetValue<int>(), sent["uses"]!["truncated"]!.GetValue<bool>()));
        Assert.Equal(Enumerable.Range(1, 8), first["items"]!.AsArray().Select(static p => p!["source"]!["line"]!.GetValue<int>()));
        Assert.Equal((9, true), (first["total"]!.GetValue<int>(), first["truncated"]!.GetValue<bool>()));
    }

    [Fact]
    public void Every_evidence_kind_has_an_explicit_projection()
    {
        Type[] kinds = [.. typeof(Evidence).GetCustomAttributes<JsonDerivedTypeAttribute>().Select(a => a.DerivedType)];

        Assert.Equal(kinds.OrderBy(t => t.Name), GroundingContext.ProjectedEvidenceTypes.OrderBy(t => t.Name));
    }

    [Fact]
    public void Findings_evidence_and_rules_are_citable()
    {
        GroundingContext context = GroundingContext.Build(SampleReport.Create(), All);

        Assert.All(["F1", "F2", "E1", "E2", "E3", "E4", "E5", "E6", "E7", "E8", "DM9001", "DM9007"], id => Assert.True(context.Contains(id), id));
        Assert.False(context.Contains("E9"));
        Assert.False(context.Contains("F3"));
    }

    [Fact]
    public void Focus_sends_only_the_chosen_findings_and_their_evidence()
    {
        GroundingContext context = GroundingContext.Build(SampleReport.Create(), All with { FindingIds = ["F1"] });

        Assert.True(context.Contains("F1"));
        Assert.True(context.Contains("E2"));
        Assert.False(context.Contains("F2"));
        Assert.False(context.Contains("E4"));
        Assert.False(context.Contains("DM9002"));
        Assert.True(context.Contains("DM9003"));
    }

    [Fact]
    public void Focus_on_an_unknown_finding_is_refused() =>
        Assert.Throws<ArgumentException>(() => GroundingContext.Build(SampleReport.Create(), All with { FindingIds = ["F9"] }));

    [Fact]
    public void Facts_of_a_finding_include_its_evidence()
    {
        GroundingContext context = GroundingContext.Build(SampleReport.Create(), All);

        GroundingFacts facts = context.FactsOf(["F1"]);

        Assert.True(facts.HasThread(5));
        Assert.True(facts.HasThread(1235));
        Assert.True(facts.HasAddress("0x7f2000"));
        Assert.True(facts.HasName("Monitor.Enter"));
        Assert.False(facts.HasAddress("0x7f5000"));
    }

    // The dump summary's own paths are never sent; the runtime error is free text that mentions paths.
    private static AnalysisReport ReportWithPaths() => SampleReport.Create() with
    {
        Dump = new DumpSummary(
            @"C:\Users\Jane Doe\dumps\shop.dmp",
            DumpOS.Windows,
            "X64",
            [new RuntimeSummary(RuntimeKind.Core, "10.0.1", "10.0.126.57212", @"C:\Program Files\dotnet\shared\coreclr.dll", new DacCandidate(@"\\build\share\mscordaccore.dll", DacSource.UserSpecified, DacVerification.None), ["note"], null, null, null, null, null, @"Could not load C:\Users\Jane Doe\AppData\dac.dll and /home/jane/.dotnet/dac.so", null)]),
    };
}
