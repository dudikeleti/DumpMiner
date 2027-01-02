// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Reporting;
using DumpMiner.Tests.Analysis;

namespace DumpMiner.Tests.Reporting;

public sealed class MarkdownExplanationWriterTests
{
    private static readonly Explanation Answered = new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = ToolInfo.Current,
        Status = ExplanationStatus.Complete,
        Model = new ModelInfo { Provider = ModelProvider.Ollama, Name = "qwen", Endpoint = "http://127.0.0.1:11434/", IsLocal = true },
        Request = new ExplanationRequest { Question = "Why?", FindingIds = [], IncludeExceptionMessages = false, IncludePaths = false },
        Sent = new SentContent
        {
            Messages = [new SentMessage { Role = MessageRole.System, Text = "Explain." }, new SentMessage { Role = MessageRole.User, Text = "Report ``` with a fence" }],
            Characters = 31,
            WithheldExceptionMessages = 1,
            OmittedFrames = 0,
        },
        Statements =
        [
            Accepted(StatementKind.Fact, "Threads 4 and 5 are deadlocked."),
            Accepted(StatementKind.Inference, "Two transfers ran in opposite directions."),
            Accepted(StatementKind.Suggestion, "Take the locks in a fixed order."),
            new Statement
            {
                Kind = StatementKind.Fact,
                Text = "~~~\n# Thread 9 <b>waits</b> [here](https://example.com)",
                Citations = ["E1"],
                Status = StatementStatus.Rejected,
                Rejection = new StatementRejection { Code = RejectionCode.UngroundedThread, Message = "It mentions thread 9, which is not in E1." },
            },
        ],
        Timing = new ExplanationTiming { ModelMs = 1000, TotalMs = 1010 },
        Report = SampleReport.Create(),
    };

    [Fact]
    public void Accepted_statements_are_grouped_by_kind_and_rejected_ones_kept_apart()
    {
        string markdown = Write(Answered);

        int facts = markdown.IndexOf("## What the evidence shows", StringComparison.Ordinal);
        int inferences = markdown.IndexOf("## What the model concludes from it", StringComparison.Ordinal);
        int suggestions = markdown.IndexOf("## What to check or change next", StringComparison.Ordinal);
        int rejected = markdown.IndexOf("## Rejected statements", StringComparison.Ordinal);
        Assert.True(facts > 0 && facts < inferences && inferences < suggestions && suggestions < rejected);
        Assert.Contains("- Threads 4 and 5 are deadlocked. [F1]", markdown, StringComparison.Ordinal);
        Assert.Contains("The model made 4 statements: 3 passed the check against the evidence, 1 failed it.", markdown, StringComparison.Ordinal);
        Assert.Contains("- Question: Why?", markdown, StringComparison.Ordinal);
        Assert.Contains("- Withheld: 1 exception message,", markdown, StringComparison.Ordinal);
        Assert.Contains("replaced with `<path>`", markdown, StringComparison.Ordinal);
        Assert.Contains("sent as they are", Write(Answered with { Request = Answered.Request with { IncludePaths = true } }), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, 1_490, "- Left out: 1 finding and 1,490 pieces of evidence, because the report is too long for a model. The most important")]
    [InlineData(0, 1, "- Left out: 1 piece of evidence, because the report is too long for a model. The first of each kind is sent.")]
    [InlineData(0, 0, null)]
    public void What_a_long_report_leaves_out_is_said(int findings, int evidence, string? said)
    {
        string markdown = Write(Answered with { Sent = Answered.Sent with { OmittedFindings = findings, OmittedEvidence = evidence } });

        Assert.Equal(said is not null, markdown.Contains("too long for a model", StringComparison.Ordinal));
        Assert.Contains(said ?? "", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Model_text_cannot_inject_markdown()
    {
        string markdown = Write(Answered);

        Assert.Contains(@"- ~~\~\~\~ \# Thread 9 \<b\>waits\</b\> \[here\](https://example.com)~~ [E1]", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Failure_shows_the_reason_and_the_hint()
    {
        Explanation failed = Answered with
        {
            Status = ExplanationStatus.Failed,
            Statements = [],
            Error = new ErrorDetail { Code = ErrorCode.AIModelNotFound, Message = "The model qwen was not found.", Hint = "Run ollama pull qwen." },
        };

        string markdown = Write(failed);

        Assert.Contains("## No explanation\n\nThe model qwen was not found. Run ollama pull qwen.", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("## What the evidence shows", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Dry_run_shows_each_message_in_a_fence_longer_than_any_inside_it()
    {
        string markdown = Write(Answered with { Status = ExplanationStatus.NotSent, Statements = [] });

        Assert.Contains("## What would be sent (dry run, nothing was sent)", markdown, StringComparison.Ordinal);
        Assert.Contains("user message:\n\n````\nReport ``` with a fence\n````", markdown, StringComparison.Ordinal);
    }

    private static Statement Accepted(StatementKind kind, string text) => new()
    {
        Kind = kind,
        Text = text,
        Citations = ["F1"],
        Status = StatementStatus.Accepted,
    };

    private static string Write(Explanation explanation)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        MarkdownExplanationWriter.Write(explanation, writer);
        return writer.ToString();
    }
}
