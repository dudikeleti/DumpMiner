// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Mcp;
using DumpMiner.Modules;
using DumpMiner.Tests.Analysis;

namespace DumpMiner.Tests.Mcp;

public sealed class McpRedactorTests
{
    private static readonly Frame[] Frames = [.. Enumerable.Range(0, 5).Select(i => new Frame { Kind = FrameKind.Managed, Name = $"Shop.Orders.Step{i}", Module = "Shop.dll", InstructionPointer = $"0x{i:x}" })];

    private static readonly ExceptionEvidence Exception = new()
    {
        Title = "InvalidOperationException on thread 4",
        Exception = new ExceptionDetail
        {
            Address = "0x10",
            Type = "System.InvalidOperationException",
            Message = "Order 42 for jane@example.com failed",
            HResult = -2146233079,
            Frames = Frames,
            FrameCount = Frames.Length,
            FrameCountIsLowerBound = false,
            InnerException = new ExceptionDetail { Address = "0x20", Type = "System.IO.IOException", Message = "Disk full", HResult = -2147024784, Frames = Frames, FrameCount = Frames.Length, FrameCountIsLowerBound = false },
        },
    };

    [Theory]
    [InlineData(false, "<path>")]
    [InlineData(true, "/usr/lib/x\"O(I.dll")]
    public void A_module_path_goes_whole_even_when_damage_puts_a_quote_in_it(bool includePaths, string expected)
    {
        var redactor = new McpRedactor(includePaths, includeExceptionMessages: false);

        DumpModule module = redactor.Module(new DumpModule("x\"O(I.dll", "/usr/lib/x\"O(I.dll", "0x1000", 4096, InLoaderList: true, InRuntimeList: true));

        Assert.Equal(expected, module.Path);
        Assert.Equal("x\"O(I.dll", module.Name);
    }

    // The text is the program's to set, so a line that is no frame can say anything, as a message can.
    [Theory]
    [InlineData(false, false, 3, new[] { "at Shop.Quotas.Read(String path) in Quotas.cs:line 12", "(message withheld)", "at Shop.Quotas..cctor()" })]
    [InlineData(true, false, 3, new[] { "at Shop.Quotas.Read(String path) in /src/Quotas.cs:line 12", "(message withheld)", "at Shop.Quotas..cctor()" })]
    [InlineData(false, true, 2, new[] { "at Shop.Quotas.Read(String path) in Quotas.cs:line 12", "Quota of jane@example.com" })]
    public void A_stack_that_an_exception_has_as_text_is_sent_without_what_is_no_frame_and_without_folders(bool includePaths, bool includeMessages, int maxFrames, string[] expected)
    {
        ExceptionDetail kept = Exception.Exception with
        {
            KeptStack = new KeptStackText { Lines = ["at Shop.Quotas.Read(String path) in /src/Quotas.cs:line 12", "Quota of jane@example.com", "at Shop.Quotas..cctor()"], LineCount = 3, LineCountIsLowerBound = false, ThrownIn = "Shop.Quotas.Read" },
        };

        KeptStackText sent = new McpRedactor(includePaths, includeMessages).Exception(kept, maxFrames).KeptStack!;

        Assert.Equal((3, "Shop.Quotas.Read"), (sent.LineCount, sent.ThrownIn));
        Assert.Equal(expected, sent.Lines);
    }

    [Theory]
    [InlineData(false, "Ledger.cs")]
    [InlineData(true, "/src/Shop/Ledger.cs")]
    public void The_source_file_of_the_catch_or_finally_that_handles_an_exception_becomes_its_name_unless_paths_are_included(bool includePaths, string expected)
    {
        var caught = Exception with
        {
            CaughtBy = new CaughtBy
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
            },
            RunsFinally = new FinallyRun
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
            },
        };

        var redacted = (ExceptionEvidence)new McpRedactor(includePaths, includeExceptionMessages: false).Evidence(caught, maxFrames: 2);

        Assert.Equal(caught.CaughtBy with { Source = new SourceLocation(expected, 57, 13) }, redacted.CaughtBy);
        Assert.Equal(caught.RunsFinally with { Source = new SourceLocation(expected, 81, 9) }, redacted.RunsFinally);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_objects_bytes_are_withheld_from_its_layout_unless_contents_are_included_and_its_parts_stay(bool includeObjectContents)
    {
        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: false, includeObjectContents);
        var layout = new ObjectLayout
        {
            PointerSize = 8,
            AlignedSize = 32,
            Boxed = false,
            HeaderWord = HeaderWordLayout.Wide,
            Parts = [new LayoutPart(-8, 4, LayoutPartKind.HeaderPadding, null, null), new LayoutPart(-4, 4, LayoutPartKind.HeaderWord, null, null), new LayoutPart(0, 8, LayoutPartKind.MethodTable, null, null), new LayoutPart(8, 4, LayoutPartKind.StringLength, null, null), new LayoutPart(12, 4, LayoutPartKind.Characters, null, 2), new LayoutPart(16, 2, LayoutPartKind.Terminator, null, null)],
            Bytes = "0000000000000000a071203a3a7f000002000000680069000000",
            Element = null,
        };

        ObjectLayout? sent = redactor.Layout(layout);

        Assert.Equal(includeObjectContents ? layout.Bytes : null, sent?.Bytes);
        Assert.Equal(layout.Parts, sent?.Parts);
        Assert.Equal(includeObjectContents ? 0 : 1, redactor.Redactions.ObjectContents);
        // A layout without bytes, as of a dump that lacks them, has nothing to withhold.
        ObjectLayout lacking = layout with { Bytes = null };
        Assert.Same(lacking, redactor.Layout(lacking));
        Assert.Null(redactor.Layout(null));
        Assert.Equal(includeObjectContents ? 0 : 1, redactor.Redactions.ObjectContents);
    }

    [Fact]
    public void Exception_messages_are_withheld_and_stacks_cut_and_both_counted()
    {
        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: false);

        var evidence = Assert.IsType<ExceptionEvidence>(redactor.Evidence(Exception, maxFrames: 2));

        Assert.Null(evidence.Exception.Message);
        Assert.Null(evidence.Exception.InnerException!.Message);
        Assert.Equal(2, evidence.Exception.Frames.Count);
        Assert.Equal(2, evidence.Exception.InnerException.Frames.Count);
        Assert.Equal(new Redactions { Paths = true, ExceptionMessages = 2, Frames = 6, ObjectContents = 0 }, redactor.Redactions);
    }

    [Fact]
    public void Messages_and_paths_stay_when_the_server_includes_them()
    {
        var redactor = new McpRedactor(includePaths: true, includeExceptionMessages: true);
        var dump = new DumpSummary("/home/jane/dumps/crash.dmp", DumpOS.Linux, "X64", []);

        var evidence = Assert.IsType<ExceptionEvidence>(redactor.Evidence(Exception, maxFrames: 200));

        Assert.Equal("Order 42 for jane@example.com failed", evidence.Exception.Message);
        Assert.Equal("/home/jane/dumps/crash.dmp", redactor.Dump(dump).Path);
        Assert.Equal(new Redactions { Paths = false, ExceptionMessages = 0, Frames = 0, ObjectContents = 0 }, redactor.Redactions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_message_given_to_FailFast_is_withheld_from_the_finding_the_verdict_and_the_evidence(bool include)
    {
        AnalysisReport report = SampleReport.WithFailFast();
        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: include);

        Finding finding = redactor.Finding(report.Findings[^1], report);
        Verdict verdict = redactor.Verdict(report);
        var evidence = Assert.IsType<FatalErrorEvidence>(redactor.Evidence(report.Evidence["E9"], maxFrames: 2));

        string shown = include ? SampleReport.FailFastMessage : "(message withheld)";
        string sentence = $"Thread 4 ended the process: Shop.Ledger.Post called Environment.FailFast with the message \"{shown}\".";
        Assert.Equal(sentence, finding.Message.Text);
        Assert.Equal(shown, finding.Message.Arguments[2].Text);
        Assert.Equal(sentence, verdict.Text);
        Assert.Equal(include ? SampleReport.FailFastMessage : null, evidence.Message);
        Assert.Equal("Shop.Ledger.Post", evidence.Caller?.Name);
        Assert.Equal(include ? 0 : 3, redactor.Redactions.ExceptionMessages);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Code_that_uses_a_field_keeps_its_folders_and_quoted_texts_only_when_they_are_included(bool paths, bool contents)
    {
        AnalysisReport report = SampleReport.WithUsage();
        var redactor = new McpRedactor(paths, includeExceptionMessages: false, contents);

        MemberUsage usage = Assert.IsType<MemberUsageEvidence>(redactor.Evidence(report.Evidence["E9"], maxFrames: 2)).Usage;

        Assert.Equal(paths ? "/src/Shop/Ledger.cs" : "Ledger.cs", usage.Sets!.Items[0].Source!.File);
        Assert.Null(usage.Creations!.Items[0].Source);
        Assert.Equal(paths ? "/src/Shop/Mail.cs" : "Mail.cs", usage.Uses!.Items[1].Source!.File);
        Assert.Equal(contents, usage.Uses.Items[1].Expression.Contains(SampleReport.QuotedText, StringComparison.Ordinal));
        Assert.Equal(("account.Owner", "owner"), (usage.Uses.Items[0].Expression, usage.Sets.Items[1].Expression));
        Assert.Equal(contents ? 0 : 1, redactor.Redactions.ObjectContents);
        Assert.Equal(paths && contents, SampleReport.Usage.Uses!.Items.SequenceEqual(usage.Uses.Items));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_text_that_objects_share_is_withheld_unless_object_contents_are_included(bool include)
    {
        AnalysisReport report = SampleReport.WithComparison();
        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: false, include);

        Finding finding = redactor.Finding(report.Findings[^1], report);
        var evidence = Assert.IsType<ValueComparisonEvidence>(redactor.Evidence(report.Evidence["E9"], maxFrames: 2));

        Assert.Same(report.Findings[^1], finding);
        Assert.Equal((include ? SampleReport.SharedText : null, include ? null : SampleReport.SharedText.Length), (evidence.Traits[0].Value!.Text, evidence.Traits[0].Value!.Length));
        Assert.Equal(SampleReport.Comparison.Traits.Skip(1), evidence.Traits.Skip(1));
        Assert.Equal(include ? 0 : 1, redactor.Redactions.ObjectContents);
    }

    [Theory]
    [InlineData(false, false, """quotas["<withheld>"].Limit""", "Cache.cs")]
    [InlineData(true, true, """quotas["images"].Limit""", "/src/Shop/Cache.cs")]
    public void The_string_literals_and_the_path_of_what_was_null_are_withheld_unless_they_are_included(bool contents, bool paths, string expression, string file)
    {
        AnalysisReport report = SampleReport.WithMissingValue();
        var redactor = new McpRedactor(paths, includeExceptionMessages: true, contents);

        Finding finding = redactor.Finding(report.Findings[^1], report);
        Verdict verdict = redactor.Verdict(report);
        var evidence = Assert.IsType<ExceptionEvidence>(redactor.Evidence(report.Evidence["E6"], maxFrames: 2));

        string sentence = $"Thread 4 was throwing System.InvalidOperationException: {expression} was null.";
        Assert.Equal(sentence, finding.Message.Text);
        Assert.Equal(sentence, verdict.Text);
        Assert.Equal(expression, evidence.Exception.FaultingValue?.Expression);
        Assert.Equal(file, evidence.Exception.FaultingValue?.Source?.File);
        Assert.Equal(contents ? 0 : 3, redactor.Redactions.ObjectContents);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_C_library_s_abort_message_is_withheld_from_the_finding_the_verdict_and_the_evidence(bool include)
    {
        const string Reported = "free(): double free detected in tcache 2";
        static string Sentence(string quoted) =>
            $"Thread 4 ended the process with signal 6 (SIGABRT, an abort) after the C library reported \"{quoted}\", in native code that Shop.Codec.Release called through Shop.Codec.Free.";
        AnalysisReport sample = SampleReport.WithFailFast();
        Finding abort = sample.Findings[^1] with
        {
            Message = new FindingMessage
            {
                Text = Sentence(Reported),
                Template = "Thread {0} ended the process with {1} after the C library reported \"{2}\", in native code that {3} called through {4}.",
                Arguments =
                [
                    new() { Text = "4", EvidenceId = "E9" }, new() { Text = "signal 6 (SIGABRT, an abort)", EvidenceId = "E9" }, new() { Text = Reported, EvidenceId = "E9" },
                    new() { Text = "Shop.Codec.Release", EvidenceId = "E9" }, new() { Text = "Shop.Codec.Free", EvidenceId = "E9" },
                ],
            },
        };
        AnalysisReport report = sample with
        {
            Findings = [.. sample.Findings.Take(sample.Findings.Count - 1), abort],
            Verdict = sample.Verdict with { Text = Sentence(Reported) },
            Evidence = new OrderedDictionary<string, Evidence>(sample.Evidence)
            {
                ["E9"] = (FatalErrorEvidence)sample.Evidence["E9"] with { Error = FatalErrorKind.NativeCrash, Message = null, AbortMessage = Reported },
            },
        };
        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: include);

        Finding finding = redactor.Finding(report.Findings[^1], report);
        Verdict verdict = redactor.Verdict(report);
        var evidence = Assert.IsType<FatalErrorEvidence>(redactor.Evidence(report.Evidence["E9"], maxFrames: 2));

        string shown = include ? Reported : "(message withheld)";
        Assert.Equal(Sentence(shown), finding.Message.Text);
        Assert.Equal(Sentence(shown), verdict.Text);
        Assert.Equal(include ? Reported : null, evidence.AbortMessage);
        Assert.Equal(include ? 0 : 3, redactor.Redactions.ExceptionMessages);
    }

    [Fact]
    public void String_text_and_the_elements_of_primitive_arrays_are_withheld_and_counted()
    {
        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: false);
        ArrayElement[] values = [Element(0, "112"), Element(1, "119")];

        // Nothing withheld says that more could be read.
        Assert.Equal(new StringText(9, null, false), redactor.Text(new StringText(9, "hunt", true)));
        foreach (string type in (string[])["System.Byte", "System.SByte", "System.Char", "System.UInt16", "System.Int32", "System.UInt32", "System.Int64", "System.Double", "System.Boolean", "System.IntPtr"])
        {
            Assert.Equal(new ArrayElements(type, 9, 0, false, []), redactor.Elements(new ArrayElements(type, 9, 0, true, values)));
        }

        Assert.Equal(new StringText(0, string.Empty, false), redactor.Text(new StringText(0, string.Empty, false)));
        Assert.Equal(11, redactor.Redactions.ObjectContents);
    }

    [Fact]
    public void The_elements_of_reference_enum_and_struct_arrays_are_sent()
    {
        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: false);
        ArrayElement[] values = [Element(0, "2")];

        foreach (string? type in (string?[])["System.String", "System.Threading.Tasks.TaskStatus", "System.Collections.Generic.Dictionary<System.String, System.Int32>+Entry", null])
        {
            Assert.Equal(values, redactor.Elements(new ArrayElements(type, 1, 0, false, values))!.Items);
        }

        Assert.Equal(0, redactor.Redactions.ObjectContents);
    }

    [Fact]
    public void Object_contents_stay_when_the_server_includes_them()
    {
        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: false, includeObjectContents: true);
        ArrayElement[] bytes = [Element(0, "112")];

        Assert.Equal("hunter2", redactor.Text(new StringText(7, "hunter2", false))!.Value);
        Assert.Equal(bytes, redactor.Elements(new ArrayElements("System.Byte", 1, 0, false, bytes))!.Items);
        Assert.Equal(0, redactor.Redactions.ObjectContents);
    }

    [Fact]
    public void The_dump_path_becomes_its_file_name()
    {
        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: false);

        Assert.Equal("crash.dmp", redactor.Dump(new DumpSummary(@"C:\Users\Jane\crash.dmp", DumpOS.Windows, "X64", [])).Path);
    }

    [Theory]
    [InlineData(false, "shop")]
    [InlineData(true, "/home/jane/shop")]
    public void The_program_folder_becomes_its_name(bool includePaths, string expected)
    {
        var redactor = new McpRedactor(includePaths, includeExceptionMessages: false);
        ProgramFileNotFound[] notFound = [new("Shop.dll", OtherBuildInFolder: true)];
        var dump = new DumpSummary("/dumps/crash.dmp", DumpOS.Linux, "X64", []) { ProgramFiles = new ProgramFiles("/home/jane/shop", 2, 1, notFound) };

        Assert.Equal(new ProgramFiles(expected, 2, 1, notFound), redactor.Dump(dump).ProgramFiles);
    }

    [Theory]
    [InlineData(RuleOutcome.Failed, null, "System.NullReferenceException: Object at /home/jane/x", "System.NullReferenceException: (message withheld)")]
    [InlineData(RuleOutcome.Failed, OutcomeReason.HeapNotInDump, "System.NullReferenceException: Object at /home/jane/x", "System.NullReferenceException: (message withheld)")]
    [InlineData(RuleOutcome.Failed, OutcomeReason.EngineCrashed, "The analysis engine stopped while the check ran (exit code 139).", "The analysis engine stopped while the check ran (exit code 139).")]
    [InlineData(RuleOutcome.RuledOut, null, "No thread waits on a lock.", "No thread waits on a lock.")]
    public void A_failed_rule_keeps_its_exception_type_but_not_its_message(RuleOutcome outcome, OutcomeReason? reason, string message, string expected)
    {
        var run = new RuleRun { RuleId = "DM0003", Title = "Deadlock", Problem = "deadlock", Cost = RuleCost.Stacks, HelpUri = new Uri("https://example.com"), Outcome = outcome, Message = message, ReasonCode = reason, FindingIds = [], EvidenceIds = [], Subjects = [] };

        Assert.Equal(expected, new McpRedactor(includePaths: false, includeExceptionMessages: false).Rule(run).Message);
    }

    private static ArrayElement Element(int index, string value) =>
        new() { Index = index, Kind = ObjectValueKind.Value, Value = value, EnumMember = null, Address = null, ObjectType = null, Fields = null, StructNote = null };
}
