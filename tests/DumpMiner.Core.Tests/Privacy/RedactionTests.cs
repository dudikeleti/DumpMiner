// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Privacy;
using DumpMiner.Tests.Analysis;

namespace DumpMiner.Tests.Privacy;

public sealed class RedactionTests
{
    [Theory]
    [InlineData(@"Cannot open C:\Users\Jane Doe\x.dmp", "Cannot open <path>")]
    [InlineData(@"Cannot open \\server\share\x.dmp", "Cannot open <path>")]
    [InlineData("Cannot open /home/jane/x.dmp: denied", "Cannot open <path> denied")]
    [InlineData("See https://example.com/a/b for help", "See https://example.com/a/b for help")]
    [InlineData("read and/or write", "read and/or write")]
    [InlineData("Shop.Orders+<Run>d__1.MoveNext", "Shop.Orders+<Run>d__1.MoveNext")]
    [InlineData("Loaded file:///home/jdoe/app/Shop.dll", "Loaded <path>")]
    [InlineData("Share //server/share/jdoe/x.dmp", "Share <path>")]
    [InlineData("path:/home/jdoe/x.so", "path:<path>")]
    [InlineData("Load ~jdoe/app/x.dll now", "Load <path> now")]
    [InlineData(@"x_C:\Users\jdoe\a", "x_<path>")]
    [InlineData("Cannot open /home/Jane Doe/app/x.so", "Cannot open <path>")]
    [InlineData("// not a path", "// not a path")]
    [InlineData(@"copy C:\Users\jdoe\a.dll to C:\Users\jdoe\b.dll", "copy <path> <path>")]
    [InlineData(@"start 'C:\Users\jdoe\tools\dumpminer.exe' in 'C:\Users\jdoe\src'", "start '<path>' in '<path>'")]
    [InlineData(@"Cannot open C:\Users\O'Brien\x.dmp", "Cannot open <path>")]
    [InlineData(@"Opened \Device\HarddiskVolume3\Users\jdoe\x.dmp", "Opened <path>")]
    [InlineData(@"Rooted \Users\jdoe\x.dmp here", "Rooted <path> here")]
    [InlineData(@"An escape \n is not a path", @"An escape \n is not a path")]
    [InlineData("Loaded FILE:///home/jdoe/app/Shop.dll", "Loaded <path>")]
    [InlineData(@"PATH=C:\Windows;C:\Users\jdoe\bin", "PATH=<path>")]
    [InlineData(@"Opened \\?\C:\Users\Jane Doe\x.dmp", "Opened <path>")]
    [InlineData(@"Opened \\?\UNC\srv\share\Jane Doe\x.dmp", "Opened <path>")]
    [InlineData(@"Opened \??\UNC\host\share\Jane Doe\x.dmp", "Opened <path>")]
    [InlineData(@"Opened \Device\HarddiskVolume3\Users\Jane Doe\x.dmp", "Opened <path>")]
    [InlineData(@"Could not load 'file:///C:\Users\Jane Doe\app\x.dll'.", "Could not load '<path>'.")]
    public void Absolute_paths_are_replaced(string text, string expected) =>
        Assert.Equal(expected, Redaction.WithoutPaths(text));

    [Theory]
    [InlineData(@"C:\Users\jdoe", @"Load C:\Users\jdoe\source\repos\Contoso\x.dll now", "Load <path> now")]
    [InlineData(@"C:\Users\jdoe", @"Load C:\Users\jdoe.CORP\x.dll", "Load <path>")]
    [InlineData(@"C:\Users\Jane Doe", @"Load c:\users\jane doe\x.dll", "Load <path>")]
    [InlineData("/Users/Jane Doe", "Home is /Users/Jane Doe", "Home is <path>")]
    [InlineData("/Users/Jane Doe", "Open /Users/Jane Doe/src/x.cs and more", "Open <path> and more")]
    [InlineData("/home/jdoe", "Not /home/jdoex/a", "Not <path>")]
    public void The_home_directory_is_replaced_with_the_rest_of_its_path(string home, string text, string expected) =>
        Assert.Equal(expected, Redaction.WithoutPaths(text, Redaction.HomePattern(home)));

    [Theory]
    [InlineData(@"C:\dumps\x.dmp", true)]
    [InlineData("/tmp/corpus/x.dmp", true)]
    [InlineData("Shop.Orders+<Run>d__1.MoveNext", false)]
    [InlineData("read and/or write", false)]
    public void Paths_are_detected(string text, bool expected) => Assert.Equal(expected, Redaction.HasPath(text));

    [Theory]
    [InlineData("System.IO.IOException: Disk full at /data", "System.IO.IOException: (message withheld)")]
    [InlineData("no type", "(message withheld)")]
    public void Exception_messages_are_withheld_but_the_type_is_kept(string message, string expected) =>
        Assert.Equal(expected, Redaction.WithoutExceptionMessage(message));

    [Fact]
    public void Every_string_value_in_a_json_tree_is_redacted_but_names_are_kept()
    {
        JsonNode node = JsonNode.Parse("""{"/home/jdoe/a/b": "/home/jdoe/x.dmp", "list": ["ok", {"inner": "at /usr/lib/x/libcoreclr.so"}], "n": 3}""")!;

        Redaction.RemovePaths(node);

        Assert.Equal("<path>", (string?)node["/home/jdoe/a/b"]);
        Assert.Equal("ok", (string?)node["list"]![0]);
        Assert.Equal("at <path>", (string?)node["list"]![1]!["inner"]);
        Assert.Equal(3, (int)node["n"]!);
    }

    [Fact]
    public void A_text_the_reader_knows_stays_and_a_longer_one_that_holds_it_does_not()
    {
        JsonNode node = JsonNode.Parse("""{"asked": "/srv/app/x", "list": ["/srv/app/x", "/srv/app/x and /srv/app/y"]}""")!;

        Redaction.RemovePaths(node, new HashSet<string> { "/srv/app/x" });

        Assert.Equal("/srv/app/x", (string?)node["asked"]);
        Assert.Equal("/srv/app/x", (string?)node["list"]![0]);
        Assert.Equal("<path>", ((string)node["list"]![1]!)[..6]);
        Assert.DoesNotContain("/srv", (string)node["list"]![1]!, StringComparison.Ordinal);
    }

    [Fact]
    public void The_message_given_to_FailFast_is_withheld_from_the_finding_that_quotes_it_and_from_the_verdict()
    {
        AnalysisReport report = SampleReport.WithFailFast();

        Finding finding = Redaction.WithoutProgramText(report.Findings[^1], report.Evidence, out int withheld);
        Verdict verdict = Redaction.WithoutProgramText(report.Verdict, report.Findings, report.Evidence, out bool verdictWithheld);

        const string expected = "Thread 4 ended the process: Shop.Ledger.Post called Environment.FailFast with the message \"(message withheld)\".";
        Assert.Equal(expected, finding.Message.Text);
        Assert.Equal(["4", "Shop.Ledger.Post", Redaction.MessagePlaceholder], finding.Message.Arguments.Select(a => a.Text));
        Assert.Equal(1, withheld);
        Assert.Equal(expected, verdict.Text);
        Assert.True(verdictWithheld);
    }

    [Fact]
    public void String_literals_are_withheld_from_the_finding_and_the_verdict_that_quote_an_expression()
    {
        AnalysisReport report = SampleReport.WithMissingValue();

        Finding finding = Redaction.WithoutStringLiterals(report.Findings[^1], report.Evidence, out int withheld);
        Verdict verdict = Redaction.WithoutStringLiterals(report.Verdict, report.Findings, report.Evidence, out bool verdictWithheld);

        const string expected = "Thread 4 was throwing System.InvalidOperationException: quotas[\"<withheld>\"].Limit was null.";
        Assert.Equal(expected, finding.Message.Text);
        Assert.Equal(1, withheld);
        Assert.Equal(expected, verdict.Text);
        Assert.True(verdictWithheld);
        Assert.Same(report.Findings[0], Redaction.WithoutStringLiterals(report.Findings[0], report.Evidence, out int none));
        Assert.Equal(0, none);
    }

    [Fact]
    public void String_literals_are_withheld_from_a_sentence_about_an_inner_exception()
    {
        AnalysisReport report = SampleReport.WithMissingValue();
        var thrown = (ExceptionEvidence)report.Evidence["E6"];
        var evidence = new Dictionary<string, Evidence>(report.Evidence)
        {
            ["E6"] = thrown with { Exception = thrown.Exception with { FaultingValue = null, InnerException = thrown.Exception.InnerException! with { FaultingValue = thrown.Exception.FaultingValue } } },
        };

        Finding finding = Redaction.WithoutStringLiterals(report.Findings[^1], evidence, out int withheld);

        Assert.Equal((1, false), (withheld, finding.Message.Text.Contains("images", StringComparison.Ordinal)));
    }

    // The program can put any text there, as it can in a message.
    [Fact]
    public void A_line_of_a_kept_stack_that_is_no_frame_is_withheld()
    {
        KeptStackText stack = SampleReport.KeptStack with
        {
            Lines = [.. SampleReport.KeptStack.Lines, "--- End of stack trace from previous location ---", "Card 4111 1111 1111 1111 was refused", "bei Kasse.Beleg.Drucken()"],
        };

        Assert.Equal([.. SampleReport.KeptStack.Lines, "--- End of stack trace from previous location ---", Redaction.MessagePlaceholder, "bei Kasse.Beleg.Drucken()"], Redaction.FramesOnly(stack).Lines);
        Assert.Same(SampleReport.KeptStack, Redaction.FramesOnly(SampleReport.KeptStack));
    }

    [Theory]
    [InlineData(@"at Shop.Quotas.Read(String path) in C:\Users\Jane Doe\Shop\Quotas.cs:line 12", "at Shop.Quotas.Read(String path) in Quotas.cs:line 12")]
    [InlineData("at Shop.Quotas.Read() in /home/jane/shop (old)/Quotas.cs:line 12", "at Shop.Quotas.Read() in Quotas.cs:line 12")]
    [InlineData(@"bei Shop.Quotas.Read() in C:\Shop\Quotas.cs:Zeile 12.", "bei Shop.Quotas.Read() in Quotas.cs:Zeile 12.")]
    [InlineData("at Shop.Quotas..cctor()", "at Shop.Quotas..cctor()")]
    public void A_line_of_a_kept_stack_names_the_file_without_its_folder(string line, string expected) =>
        Assert.Equal([expected], Redaction.WithFileNames(SampleReport.KeptStack with { Lines = [line] }).Lines);

    [Theory]
    [InlineData("""rates["EUR"].Value""", """rates["<withheld>"].Value""")]
    [InlineData("""Find("a \"quoted\" key", 3)["b\\"].Next""", """Find("<withheld>", 3)["<withheld>"].Next""")]
    [InlineData("order.Customer", "order.Customer")]
    public void Each_string_literal_of_an_expression_is_withheld_whole(string expression, string expected)
    {
        FaultingValue value = ((ExceptionEvidence)SampleReport.Create().Evidence["E6"]).Exception.FaultingValue! with
        {
            Expression = expression,
            From = expression,
            Sources = [new ValueSource { Kind = ValueSourceKind.Element, Name = expression }],
        };

        FaultingValue kept = Redaction.WithoutStringLiterals(value);

        Assert.Equal((expected, expected, expected), (kept.Expression, kept.From, Assert.Single(kept.Sources).Name));
        Assert.Equal(expression == expected, ReferenceEquals(value, kept));
    }

    [Fact]
    public void A_finding_that_quotes_no_text_of_the_program_is_kept_as_it_is()
    {
        AnalysisReport report = SampleReport.WithFailFast();
        Finding quoting = report.Findings[^1];

        // The same words, cited from evidence that does not hold them as the program's message.
        Finding other = quoting with { Message = quoting.Message with { Arguments = [.. quoting.Message.Arguments.Select(a => a with { EvidenceId = "E1" })] } };

        Assert.Same(report.Findings[0], Redaction.WithoutProgramText(report.Findings[0], report.Evidence, out int none));
        Assert.Same(other, Redaction.WithoutProgramText(other, report.Evidence, out int notQuoted));
        Assert.Equal((0, 0), (none, notQuoted));
        Verdict verdict = SampleReport.Create().Verdict;
        Assert.Same(verdict, Redaction.WithoutProgramText(verdict, report.Findings, report.Evidence, out bool withheld));
        Assert.False(withheld);
    }
}
