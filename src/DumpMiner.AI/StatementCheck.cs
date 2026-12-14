// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using DumpMiner.Analysis;

namespace DumpMiner.AI;

/// <summary>
/// Accepts a model's statement only when what it cites exists and contains every dump-specific detail it mentions.
/// </summary>
/// <remarks>
/// The check is deterministic and errs on the side of rejecting. It proves that addresses, threads, links and code names
/// come from the cited evidence, and the counts, sizes and percentages stated from what the model was given; it cannot
/// prove that the reasoning connecting them is right. Suggestions are general advice, so their code names and numbers are not checked: a
/// suggestion may name an API the dump does not contain, such as <c>Task.ConfigureAwait</c>, or a limit to set.
/// </remarks>
internal static partial class StatementCheck
{
    public static Statement Check(StatementKind kind, string text, IEnumerable<string?> citations, IGrounding context)
    {
        string[] cited = [.. citations.OfType<string>().Select(Citation).Where(c => c.Length > 0).Distinct()];
        StatementRejection? rejection = Reject(kind, text, cited, context);
        return new Statement
        {
            Kind = kind,
            Text = text,
            Citations = cited,
            Status = rejection is null ? StatementStatus.Accepted : StatementStatus.Rejected,
            Rejection = rejection,
        };
    }

    // Small models often write a citation as the ID and what it shows, such as "O1: rule DM0003 found a deadlock". The ID
    // is what is cited; the rest is not checked, so it is dropped, and the statement's own text is checked as usual.
    internal static string Citation(string citation) =>
        (LeadingId().Match(citation) is { Success: true } id ? id.Value : citation.Trim()).ToUpperInvariant();

    [GeneratedRegex(@"(?<=^\s*)(?:[OEF][1-9]\d*|DM\d{4})\b", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingId();

    private static StatementRejection? Reject(StatementKind kind, string text, string[] cited, IGrounding context)
    {
        if (cited.Length == 0)
        {
            return Rejection(RejectionCode.NoCitation, "It cites no finding, evidence or rule.");
        }

        string[] named = [.. cited, .. context.IdsIn(text)];
        if (named.FirstOrDefault(id => !context.Contains(id)) is { } unknown)
        {
            return Rejection(RejectionCode.UnknownCitation, $"It refers to {unknown}, which is not in what the model was given.");
        }

        GroundingFacts facts = context.FactsOf(named);
        string Sources() => string.Join(", ", named.Distinct());
        if (Mentions.Addresses(text).FirstOrDefault(a => !facts.HasAddress(a)) is { } address)
        {
            return Rejection(RejectionCode.UngroundedAddress, $"It mentions {address}, which is not in {Sources()}.");
        }

        foreach (long thread in Mentions.Threads(text))
        {
            if (!facts.HasThread(thread))
            {
                return Rejection(RejectionCode.UngroundedThread, $"It mentions thread {thread}, which is not in {Sources()}.");
            }
        }

        // Type and thread names come from the dump, which can be crafted to plant instructions; a link the evidence does
        // not hold is rejected, so it is never shown as advice.
        if (Mentions.Links(text).FirstOrDefault(l => !facts.HasName(l)) is { } link)
        {
            return Rejection(RejectionCode.UngroundedLink, $"It contains the link {link}, which is not in {Sources()}.");
        }

        if (kind == StatementKind.Suggestion)
        {
            return null;
        }

        if (Mentions.Names(text).FirstOrDefault(n => !facts.HasName(n)) is { } name)
        {
            return Rejection(RejectionCode.UngroundedName, $"It mentions {name}, which is not in {Sources()}.");
        }

        // A number is checked against everything the model was given, not only what it cites: small models often cite
        // the wrong item for a number they copied, while the numbers it computes, such as sums, are in nothing it was given.
        if (Mentions.Quantities(text).FirstOrDefault(q => !context.Given.HasNumber(q) && !facts.HasShare(q)) is { } quantity)
        {
            return Rejection(RejectionCode.UngroundedNumber, quantity.IsPercentage
                ? $"It states {quantity.Text}, which is not in what the model was given, nor the share of a total in {Sources()}."
                : $"It states {quantity.Text}, which is not in what the model was given.");
        }

        return null;
    }

    /// <summary>
    /// Why a question the model suggests asking next names something the model was not given: an ID, an address, a
    /// thread, a link, a code name or a number that no result showed; null when it names nothing else.
    /// </summary>
    public static string? QuestionProblem(string text, IGrounding context)
    {
        GroundingFacts given = context.Given;
        return context.IdsIn(text).FirstOrDefault(id => !context.Contains(id)) is { } unknown ? $"it refers to {unknown}"
            : Mentions.Addresses(text).FirstOrDefault(a => !given.HasAddress(a)) is { } address ? $"it mentions {address}"
            : Mentions.Threads(text).Where(t => !given.HasThread(t)).Select(t => (long?)t).FirstOrDefault() is { } thread ? $"it mentions thread {thread}"
            : Mentions.Links(text).FirstOrDefault(l => !given.HasName(l)) is { } link ? $"it contains the link {link}"
            : Mentions.Names(text).FirstOrDefault(n => !given.HasName(n)) is { } name ? $"it mentions {name}"
            : Mentions.Quantities(text).FirstOrDefault(q => !given.HasNumber(q)) is { } quantity ? $"it states {quantity.Text}"
            : null;
    }

    private static StatementRejection Rejection(RejectionCode code, string message) => new() { Code = code, Message = message };
}
