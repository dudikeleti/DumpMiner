// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;
using DumpMiner.Tests.Analysis;

namespace DumpMiner.Tests.Reporting;

public sealed class MarkdownReportWriterTests
{
    [Fact]
    public void Shows_the_verdict_every_finding_and_every_rule()
    {
        string markdown = Write(SampleReport.Create());

        Assert.Contains("Threads 4 and 5 are deadlocked on two Shop.Account locks.", markdown, StringComparison.Ordinal);
        Assert.Contains("### F1. ", markdown, StringComparison.Ordinal);
        Assert.Contains("### F2. ", markdown, StringComparison.Ordinal);
        Assert.Contains("It contributes to F1.", markdown, StringComparison.Ordinal);
        Assert.Equal(8, markdown.Split('\n').Count(l => l.StartsWith("| [DM900", StringComparison.Ordinal)));
        Assert.Contains("| inconclusive | The dump lacks the contents of some objects. |", markdown, StringComparison.Ordinal);
        Assert.Contains("- Runtime: .NET 11.0.0, opened; managed heap 1,048,576 bytes, all of it in the dump", markdown, StringComparison.Ordinal);
        Assert.Contains("| ruled out | The finalizer thread is idle. |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Names_the_app_and_when_the_dump_was_written_when_the_dump_records_them()
    {
        var report = SampleReport.Create();
        string linux = Write(report);
        string windows = Write(report with { Dump = report.Dump with { CapturedAt = new DateTimeOffset(2026, 12, 11, 7, 12, 30, TimeSpan.FromHours(2)) } });
        string neither = Write(report with { Dump = report.Dump with { EntryAssembly = null } });

        Assert.Contains("- App: Shop\n", linux.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.DoesNotContain("- Written:", linux, StringComparison.Ordinal);
        Assert.Contains("- Written: 2026-12-11 05:12:30 UTC", windows, StringComparison.Ordinal);
        Assert.DoesNotContain("- App:", neither, StringComparison.Ordinal);
    }

    [Fact]
    public void Says_whether_the_programs_code_can_be_read()
    {
        var report = SampleReport.Create();

        Assert.Contains("- Program files: neither the dump nor /srv/shop has the code of 2 of the program's 3 assemblies: Shop.Ledger.dll (the folder holds another build), Shop.Mail.dll", Write(report), StringComparison.Ordinal);
        Assert.DoesNotContain("- Program files:", Write(report with { Dump = report.Dump with { ProgramFiles = new ProgramFiles(null, 3, 3, []) } }), StringComparison.Ordinal);
    }

    [Fact]
    public void Renders_every_evidence_kind()
    {
        string markdown = Write(SampleReport.Create());

        Assert.Contains("Threads: 4 (OS 0x4d2), 5 (OS 0x4d3).", markdown, StringComparison.Ordinal);
        Assert.Contains("   ... at least 4093 more frames", markdown, StringComparison.Ordinal);
        Assert.Contains("| Shop.Account at 0x7f1000 | sync block | 4 (OS 0x4d2) | 5 (OS 0x4d3) |", markdown, StringComparison.Ordinal);
        Assert.Contains("._items -> System.Byte[] at 0x7f4000", markdown, StringComparison.Ordinal);
        Assert.Contains("retained-bytes: 67,108,864 bytes", markdown, StringComparison.Ordinal);
        Assert.Contains("| large object heap | 67,108,864 |", markdown, StringComparison.Ordinal);
        Assert.Contains("Inner, the first of 3: System.OutOfMemoryException: (no message) (HRESULT 0x8007000e)", markdown, StringComparison.Ordinal);
        Assert.Contains("Span 00f067aa0ba902b7, parent span a3ce929d0e0e4736, operation Microsoft.AspNetCore.Hosting.HttpRequestIn, started 2026-12-07 05:16:51.1079672 UTC, on thread 4 (OS 0x4d2).", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_fatal_error_shows_what_ended_the_process_and_the_message_as_code()
    {
        AnalysisReport sample = SampleReport.WithFailFast();
        var fatal = (FatalErrorEvidence)sample.Evidence["E9"];
        AnalysisReport report = sample with
        {
            Evidence = new OrderedDictionary<string, Evidence>(sample.Evidence)
            {
                ["E9"] = fatal with
                {
                    Message = "Out of *balance*",
                    NativeMethod = new MethodRef { Name = "Shop.Native.Memset" },
                    Recursion = ["Shop.Menu.Trail", "Shop.Menu.Prefix"],
                    RecursionSource = RecursionSource.ReturnAddresses,
                    ReturnAddresses = 10_701,
                },
            },
        };

        string markdown = Write(report);

        Assert.Contains("Error: fail fast, on thread 4 (OS 0x4d2).", markdown, StringComparison.Ordinal);
        Assert.Contains("Cycle of calls: Shop.Menu.Trail -\\> Shop.Menu.Prefix.", markdown, StringComparison.Ordinal);
        Assert.Contains("Read from 10,701 return addresses on the stack: the stack walk stopped before the recursion.", markdown, StringComparison.Ordinal);
        Assert.Contains("Caller: Shop.Ledger.Post.", markdown, StringComparison.Ordinal);
        Assert.Contains("Native method: Shop.Native.Memset.", markdown, StringComparison.Ordinal);
        Assert.Contains("```text\nMessage: Out of *balance*\n```", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_native_crash_shows_where_it_faulted_and_the_C_library_s_message()
    {
        AnalysisReport sample = SampleReport.WithFailFast();
        var fatal = (FatalErrorEvidence)sample.Evidence["E9"];
        AnalysisReport report = sample with
        {
            Evidence = new OrderedDictionary<string, Evidence>(sample.Evidence)
            {
                ["E9"] = fatal with
                {
                    Error = FatalErrorKind.NativeCrash,
                    Message = null,
                    FaultLocation = new NativeCodeLocation { Address = "0x7f22160a706d", Module = "libcoreclr.so", Offset = 0x4a706d, InRuntime = true },
                    DuringGarbageCollection = true,
                    AbortMessage = "free(): double free detected in tcache 2",
                },
            },
        };

        string markdown = Write(report);

        Assert.Contains("Faulted at: libcoreclr.so+0x4a706d (0x7f22160a706d), in the .NET runtime's own code.", markdown, StringComparison.Ordinal);
        Assert.Contains("A garbage collection was in progress when the dump was written.", markdown, StringComparison.Ordinal);
        Assert.Contains("```text\nC library message: free(): double free detected in tcache 2\n```", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void An_activity_shows_what_is_not_known()
    {
        AnalysisReport sample = SampleReport.Create();
        var activity = (ActivityEvidence)sample.Evidence["E7"];
        AnalysisReport report = sample with
        {
            Evidence = new OrderedDictionary<string, Evidence>(sample.Evidence) { ["E7"] = activity with { ParentSpanId = null, OperationName = null, StartTime = null } },
        };

        string markdown = Write(report);

        Assert.Contains("Span 00f067aa0ba902b7, no known parent span, operation unknown, on thread 4 (OS 0x4d2).", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_counter_of_objects_lists_them_and_says_when_it_lists_only_the_first()
    {
        AnalysisReport sample = SampleReport.Create();
        var counter = (CounterEvidence)sample.Evidence["E4"];
        ObjectRef[] objects = [new() { Address = "0x7f1000", Type = "Shop.Account" }, new() { Address = "0x7f2000", Type = "Shop.Account" }];
        AnalysisReport Of(double value) => sample with
        {
            Evidence = new OrderedDictionary<string, Evidence>(sample.Evidence) { ["E4"] = counter with { Value = value, Unit = CounterUnit.Count, Objects = objects } },
        };

        string some = Write(Of(300));
        string all = Write(Of(2));

        Assert.Contains("The first 2 by address:\n\n- Shop.Account at 0x7f1000\n- Shop.Account at 0x7f2000\n", some.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("Each of them:\n\n- Shop.Account at 0x7f1000\n", all.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void Evidence_cited_twice_is_shown_once()
    {
        AnalysisReport sample = SampleReport.Create();
        AnalysisReport report = sample with { Findings = [sample.Findings[0], sample.Findings[1] with { EvidenceIds = ["E1"] }] };

        string markdown = Write(report);

        Assert.Single(markdown.Split('\n'), l => l.StartsWith("Threads: ", StringComparison.Ordinal));
        Assert.Contains("**E1.** 2 threads blocked in Monitor.Enter: shown under F1.", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(10, null)]
    [InlineData(11, "1 more piece of evidence like this: the JSON report (`--format json`) has it.")]
    [InlineData(1_400, "1,390 more pieces of evidence like these: the JSON report (`--format json`) has them.")]
    public void Evidence_that_looks_alike_is_shown_ten_times_at_most(int threads, string? rest)
    {
        string markdown = Write(SampleReport.WithManyThrown(findings: 1, threads));

        Assert.Equal(10, markdown.Split('\n').Count(static l => l.StartsWith("**E", StringComparison.Ordinal)));
        if (rest is null)
        {
            Assert.DoesNotContain("of evidence like", markdown, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains($"\n{rest}\n", markdown, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Dump_text_cannot_inject_markdown()
    {
        AnalysisReport sample = SampleReport.Create();
        var exception = (ExceptionEvidence)sample.Evidence["E6"];
        AnalysisReport report = sample with
        {
            Verdict = sample.Verdict with { Text = "List<int> | *bold* [link](x)" },
            Evidence = new OrderedDictionary<string, Evidence>(sample.Evidence)
            {
                ["E6"] = exception with { Exception = exception.Exception with { Message = "```\n# not a heading" } },
            },
        };

        string markdown = Write(report);

        Assert.Contains("List\\<int\\> \\| \\*bold\\* \\[link\\](x)", markdown, StringComparison.Ordinal);
        Assert.Contains("````text\nSystem.InvalidOperationException: ```\n# not a heading (HRESULT 0x80131509)", markdown, StringComparison.Ordinal);
    }

    private static string Write(AnalysisReport report)
    {
        using var writer = new StringWriter();
        MarkdownReportWriter.Write(report, writer);
        return writer.ToString().ReplaceLineEndings("\n");
    }
}
