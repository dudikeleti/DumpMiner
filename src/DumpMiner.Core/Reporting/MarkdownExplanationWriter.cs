// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>
/// Writes an explanation as Markdown, for people: the rules' verdict, then the model's accepted statements by kind,
/// then the rejected ones, kept apart so they are never read as facts, then what was sent.
/// </summary>
public static class MarkdownExplanationWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="explanation"/> to <paramref name="writer"/>.</summary>
    public static void Write(Explanation explanation, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(explanation);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"# DumpMiner explanation of {Escape(Path.GetFileName(explanation.Report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Verdict of the rules: {Escape(explanation.Report.Verdict.Text)}");
        writer.WriteLine($"- Model: {Escape(explanation.Model.Name)} through {Provider(explanation.Model.Provider)} at {Escape(explanation.Model.Endpoint)}{(explanation.Model.IsLocal ? ", on this machine" : "")}");
        if (explanation.Request.Question is { } question)
        {
            writer.WriteLine($"- Question: {Escape(question)}");
        }

        switch (explanation.Status)
        {
            case ExplanationStatus.Complete:
                WriteStatements(explanation.Statements, writer);
                break;
            case ExplanationStatus.Failed when explanation.Error is { } error:
                writer.WriteLine();
                writer.WriteLine("## No explanation");
                writer.WriteLine();
                writer.WriteLine(Escape(error.Hint is null ? error.Message : $"{error.Message} {error.Hint}"));
                break;
        }

        WriteSent(explanation, writer);
    }

    private static void WriteStatements(IReadOnlyList<Statement> statements, TextWriter writer)
    {
        int rejected = statements.Count(s => s.Status == StatementStatus.Rejected);
        writer.WriteLine();
        writer.WriteLine($"The model made {Count(statements.Count, "statement")}: {statements.Count - rejected} passed the check against the evidence, {rejected} failed it.");
        WriteSection("What the evidence shows", StatementKind.Fact);
        WriteSection("What the model concludes from it", StatementKind.Inference);
        WriteSection("What to check or change next", StatementKind.Suggestion, "Advice from the model. Its threads, addresses and links were checked against the evidence; the code it names was not.");
        if (rejected == 0)
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine("## Rejected statements");
        writer.WriteLine();
        writer.WriteLine("The model wrote these, but what they cite does not support them. They are not facts about the dump.");
        writer.WriteLine();
        foreach (Statement statement in statements.Where(s => s.Status == StatementStatus.Rejected))
        {
            writer.WriteLine($"- ~~{Escape(statement.Text)}~~ {Citations(statement)} {Escape(statement.Rejection?.Message ?? "")}");
        }

        void WriteSection(string title, StatementKind kind, string? note = null)
        {
            Statement[] accepted = [.. statements.Where(s => s.Kind == kind && s.Status == StatementStatus.Accepted)];
            if (accepted.Length == 0)
            {
                return;
            }

            writer.WriteLine();
            writer.WriteLine($"## {title}");
            writer.WriteLine();
            if (note is not null)
            {
                writer.WriteLine(note);
                writer.WriteLine();
            }

            foreach (Statement statement in accepted)
            {
                writer.WriteLine($"- {Escape(statement.Text)} {Citations(statement)}");
            }
        }
    }

    private static void WriteSent(Explanation explanation, TextWriter writer)
    {
        SentContent sent = explanation.Sent;
        writer.WriteLine();
        writer.WriteLine(explanation.Status == ExplanationStatus.NotSent ? "## What would be sent (dry run, nothing was sent)" : "## What was sent");
        writer.WriteLine();
        string paths = explanation.Request.IncludePaths ? "File paths in the text were sent as they are." : "Anything that looked like a file path was replaced with `<path>`.";
        writer.WriteLine(string.Create(Invariant, $"- {sent.Characters:N0} characters: instructions, the verdict, findings, their evidence and the rule results. {paths}"));
        if (sent.WithheldExceptionMessages > 0)
        {
            writer.WriteLine($"- Withheld: {Count(sent.WithheldExceptionMessages, "exception message")}, because they are text from the process's memory.");
        }

        if (sent.OmittedFrames > 0)
        {
            writer.WriteLine($"- Left out: {Count(sent.OmittedFrames, "stack frame")}; only the innermost frames of each stack are sent.");
        }

        if (sent.OmittedFindings + sent.OmittedEvidence > 0)
        {
            string evidence = $"{Count(sent.OmittedEvidence, "piece")} of evidence";
            writer.WriteLine(sent.OmittedFindings > 0
                ? $"- Left out: {Count(sent.OmittedFindings, "finding")} and {evidence}, because the report is too long for a model. The most important findings are sent; to explain others, name them with `--finding`."
                : $"- Left out: {evidence}, because the report is too long for a model. The first of each kind is sent.");
        }

        if (explanation.Status != ExplanationStatus.NotSent)
        {
            writer.WriteLine("- The JSON form of this explanation holds the exact messages.");
        }

        if (explanation.Status != ExplanationStatus.NotSent)
        {
            return;
        }

        foreach (SentMessage message in sent.Messages)
        {
            string fence = new('`', Math.Max(3, LongestRun(message.Text, '`') + 1));
            writer.WriteLine();
            writer.WriteLine($"{Words(message.Role)} message:");
            writer.WriteLine();
            writer.WriteLine(fence);
            writer.WriteLine(message.Text);
            writer.WriteLine(fence);
        }
    }

    private static string Count(int count, string noun) => string.Create(Invariant, $"{count:N0} {noun}{(count == 1 ? "" : "s")}");

    private static string Citations(Statement statement) => statement.Citations.Count == 0 ? "" : $"[{string.Join(", ", statement.Citations.Select(Escape))}]";

    private static string Provider(ModelProvider provider) => provider switch
    {
        ModelProvider.Ollama => "Ollama",
        ModelProvider.OpenAI => "the OpenAI API",
        _ => provider.ToString(),
    };

    private static int LongestRun(string text, char c)
    {
        int longest = 0;
        int current = 0;
        foreach (char x in text)
        {
            current = x == c ? current + 1 : 0;
            longest = Math.Max(longest, current);
        }

        return longest;
    }
}
