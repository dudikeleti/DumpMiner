// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>
/// Writes an investigation as Markdown, for people: the rules' verdict, the model's conclusion as the evidence check left
/// it, the alternatives and statements, rejected ones kept apart so they are never read as facts, what to capture
/// next, then every tool call and what was sent.
/// </summary>
public static class MarkdownInvestigationWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="investigation"/> to <paramref name="writer"/>.</summary>
    public static void Write(Investigation investigation, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(investigation);
        ArgumentNullException.ThrowIfNull(writer);

        int modelCalls = investigation.Steps.Count(s => s.Origin == StepOrigin.Model);
        writer.WriteLine($"# DumpMiner investigation of {Escape(investigation.Dump)}");
        writer.WriteLine();
        writer.WriteLine($"- Verdict of the rules: {(investigation.RulesVerdict is { } verdict ? Escape(verdict.Text) : "none, the analysis failed")}");
        writer.WriteLine($"- Model: {Escape(investigation.Model.Name)} through {Provider(investigation.Model.Provider)} at {Escape(investigation.Model.Endpoint)}{(investigation.Model.IsLocal ? ", on this machine" : "")}");
        if (investigation.Request.Question is { } question)
        {
            writer.WriteLine($"- Question: {Escape(question)}");
        }

        if (investigation.Request.Place is { } place)
        {
            writer.WriteLine($"- About: {Words(place.Kind)} {Escape(place.Value)}");
        }

        writer.WriteLine(string.Create(Invariant, $"- Tool calls: {investigation.Steps.Count - modelCalls} to open, then {modelCalls} of the {investigation.Request.MaxToolCalls} the model was allowed"));

        switch (investigation.Status)
        {
            case InvestigationStatus.Complete when investigation.Conclusion is { } conclusion:
                WriteConclusion(conclusion, writer);
                WriteAlternatives(investigation.Alternatives, writer);
                WriteStatements(investigation.Statements, writer);
                WriteCapture(investigation.NextCapture, writer);
                break;
            case InvestigationStatus.Complete when investigation.Answer is { } answer:
                WriteAnswer(answer, writer);
                WriteStatements(investigation.Statements, writer);
                WriteCapture(investigation.NextCapture, writer);
                WriteNextQuestions(answer.NextQuestions, writer);
                break;
            case InvestigationStatus.Failed when investigation.Error is { } error:
                writer.WriteLine();
                writer.WriteLine(investigation.Request.Question is null ? "## No conclusion" : "## No answer");
                writer.WriteLine();
                writer.WriteLine(Escape(error.Hint is null ? error.Message : $"{error.Message} {error.Hint}"));
                break;
        }

        WriteHypotheses(investigation.Hypotheses, writer);
        WriteSteps(investigation.Steps, writer);
        WriteSent(investigation, writer);
    }

    private static void WriteConclusion(Conclusion conclusion, TextWriter writer)
    {
        writer.WriteLine();
        writer.WriteLine("## The model's conclusion");
        writer.WriteLine();
        writer.WriteLine(conclusion.Kind switch
        {
            ConclusionKind.Diagnosed => $"Diagnosed: {Escape(conclusion.Problem ?? "")}.",
            ConclusionKind.Inconclusive when conclusion.Problem is { } problem => $"Inconclusive. Most likely: {Escape(problem)}, not proven.",
            ConclusionKind.Inconclusive => "Inconclusive.",
            _ => "No problem found. Like a clean verdict, this does not mean the process was healthy.",
        });
        writer.WriteLine();
        writer.WriteLine(StatementLine(conclusion.Summary));
        if (conclusion.Subjects.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine($"About: {string.Join(", ", conclusion.Subjects.Select(s => $"{Words(s.Kind)} {Escape(s.Id)}"))}");
        }

        if (conclusion.UncitedSubjects is { Count: > 0 } uncited)
        {
            writer.WriteLine();
            writer.WriteLine($"Also named, but not in what the summary cites, so not part of the diagnosis: {string.Join(", ", uncited.Select(s => $"{Words(s.Kind)} {Escape(s.Id)}"))}");
        }

        if (conclusion.Downgrade is { } downgrade)
        {
            writer.WriteLine();
            writer.WriteLine($"The model called this a diagnosis; the evidence check lowered it: {Escape(downgrade.Message)}");
        }

        if (conclusion.DisagreesWithRules)
        {
            writer.WriteLine();
            writer.WriteLine("This disagrees with the problem the rules diagnosed. The rules' verdict stands; check the conclusion against the evidence it cites.");
        }
    }

    private static void WriteAnswer(InvestigationAnswer answer, TextWriter writer)
    {
        writer.WriteLine();
        writer.WriteLine("## The model's answer");
        writer.WriteLine();
        writer.WriteLine(StatementLine(answer.Summary));
        if (answer.CannotTell)
        {
            writer.WriteLine();
            writer.WriteLine("The model says the results cannot decide the question.");
        }
    }

    private static void WriteAlternatives(IReadOnlyList<Alternative> alternatives, TextWriter writer)
    {
        if (alternatives.Count == 0)
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine("## Other problems the model weighed");
        writer.WriteLine();
        foreach (Alternative alternative in alternatives)
        {
            writer.WriteLine($"- {Escape(alternative.Problem)}, {Words(alternative.Status)}: {StatementLine(alternative.Reason)[2..]}");
        }
    }

    private static void WriteStatements(IReadOnlyList<Statement> statements, TextWriter writer)
    {
        if (statements.Count == 0)
        {
            return;
        }

        int rejected = statements.Count(s => s.Status == StatementStatus.Rejected);
        writer.WriteLine();
        writer.WriteLine("## More from the model");
        writer.WriteLine();
        writer.WriteLine(string.Create(Invariant, $"{statements.Count - rejected} of {statements.Count} statements passed the check against the evidence. Suggestions are advice: their threads, addresses and links were checked, the code they name was not."));
        writer.WriteLine();
        foreach (Statement statement in statements.OrderBy(s => s.Status))
        {
            writer.WriteLine($"{StatementLine(statement)} ({Words(statement.Kind)})");
        }
    }

    private static void WriteCapture(IReadOnlyList<CaptureRecipe> recipes, TextWriter writer)
    {
        if (recipes.Count == 0)
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine("## What to capture next time");
        foreach (CaptureRecipe recipe in recipes)
        {
            writer.WriteLine();
            writer.WriteLine($"{Escape(recipe.Title)}. Why: {Escape(recipe.Reason)}");
            string commands = string.Join('\n', recipe.Commands.Select(c => c.Platform == "any" ? c.Command : $"# {c.Platform}\n{c.Command}"));
            string fence = Fence(commands);
            writer.WriteLine();
            writer.WriteLine(fence);
            writer.WriteLine(commands);
            writer.WriteLine(fence);
        }
    }

    private static void WriteNextQuestions(IReadOnlyList<NextQuestion>? questions, TextWriter writer)
    {
        if (questions is not { Count: > 0 })
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine("## Questions to ask next");
        writer.WriteLine();
        foreach (NextQuestion next in questions)
        {
            string about = next.About is { } place ? $"{Words(place.Kind)} {Escape(place.Value)}" : "the whole dump";
            writer.WriteLine($"- {Escape(next.Question)} About: {about}.");
        }
    }

    private static void WriteHypotheses(IReadOnlyList<Hypothesis> hypotheses, TextWriter writer)
    {
        if (hypotheses.Count == 0)
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine("## Hypotheses when the model stopped");
        writer.WriteLine();
        foreach (Hypothesis hypothesis in hypotheses)
        {
            writer.WriteLine($"- {Escape(hypothesis.Id)} {Escape(hypothesis.Problem)}, {Words(hypothesis.Status)}: {Escape(hypothesis.Claim)} {Citations(hypothesis.Citations)}".TrimEnd());
        }
    }

    private static void WriteSteps(IReadOnlyList<InvestigationStep> steps, TextWriter writer)
    {
        writer.WriteLine();
        writer.WriteLine("## Tool calls");
        writer.WriteLine();
        writer.WriteLine("| Result | Tool | Arguments | Why |");
        writer.WriteLine("| --- | --- | --- | --- |");
        foreach (InvestigationStep step in steps)
        {
            string outcome = step.Error is { } error ? $", failed: {AnalysisJsonContext.Wire(error)}" : step.Truncated ? ", shortened" : "";
            string why = step.Origin == StepOrigin.Opening ? "opening" : Escape(step.Reason ?? "");
            writer.WriteLine(string.Create(Invariant, $"| {step.ObservationId}{outcome} | {step.Tool} | {Escape(step.Arguments.GetRawText())} | {why} |"));
        }
    }

    private static void WriteSent(Investigation investigation, TextWriter writer)
    {
        InvestigationTranscript sent = investigation.Sent;
        bool dryRun = investigation.Status == InvestigationStatus.NotSent;
        writer.WriteLine();
        writer.WriteLine(dryRun ? "## What would be sent first (dry run, nothing was sent)" : "## What was sent");
        writer.WriteLine();
        string paths = investigation.Request.IncludePaths ? "kept file paths" : "had file paths reduced to file names or `<path>`";
        string messages = investigation.Request.IncludeExceptionMessages ? "kept exception messages" : "withheld exception messages";
        string contents = investigation.Request.IncludeObjectContents ? "kept the text of strings and the elements of arrays" : "withheld the text of strings and the elements of arrays";
        string requests = dryRun ? "" : string.Create(Invariant, $", over {sent.Requests} requests");
        writer.WriteLine(string.Create(Invariant, $"- {sent.Characters:N0} characters in {sent.Messages.Count} messages{requests}. Tool results {paths}, {messages}, and {contents}."));
        if (!dryRun)
        {
            writer.WriteLine("- The JSON form of this investigation holds the exact messages.");
            return;
        }

        foreach (TranscriptMessage message in sent.Messages)
        {
            string fence = Fence(message.Text);
            writer.WriteLine();
            writer.WriteLine($"{Words(message.Role)} message:");
            writer.WriteLine();
            writer.WriteLine(fence);
            writer.WriteLine(Visible(message.Text));
            writer.WriteLine(fence);
        }
    }

    // "- text [O1, F2]", with a rejected statement struck through and the reason after it.
    private static string StatementLine(Statement statement) => statement.Status == StatementStatus.Rejected
        ? $"- ~~{Escape(statement.Text)}~~ {Citations(statement.Citations)} Rejected: {Escape(statement.Rejection?.Message ?? "")}"
        : $"- {Escape(statement.Text)} {Citations(statement.Citations)}".TrimEnd();

    private static string Citations(IReadOnlyList<string> citations) => citations.Count == 0 ? "" : $"[{string.Join(", ", citations.Select(Escape))}]";

    private static string Provider(ModelProvider provider) => provider switch
    {
        ModelProvider.Ollama => "Ollama",
        ModelProvider.OpenAI => "the OpenAI API",
        _ => provider.ToString(),
    };
}
