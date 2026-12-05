// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.AI;

/// <summary>
/// Accepts a model's statement only when what it cites exists and contains every dump-specific detail it mentions.
/// </summary>
/// <remarks>
/// The check is deterministic and errs on the side of rejecting. It proves that addresses, threads, links and code
/// names come from the cited evidence; it cannot prove that the reasoning connecting them is right. Suggestions are
/// general advice, so their code names are not checked: a suggestion may name an API the dump does not contain,
/// such as <c>Task.ConfigureAwait</c>.
/// </remarks>
internal static class StatementCheck
{
    public static Statement Check(StatementKind kind, string text, IEnumerable<string?> citations, GroundingContext context)
    {
        string[] cited = [.. citations.OfType<string>().Select(c => c.Trim().ToUpperInvariant()).Where(c => c.Length > 0).Distinct()];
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

    private static StatementRejection? Reject(StatementKind kind, string text, string[] cited, GroundingContext context)
    {
        if (cited.Length == 0)
        {
            return Rejection(RejectionCode.NoCitation, "It cites no finding, evidence or rule.");
        }

        string[] named = [.. cited, .. Mentions.Ids(text)];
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

        if (kind != StatementKind.Suggestion && Mentions.Names(text).FirstOrDefault(n => !facts.HasName(n)) is { } name)
        {
            return Rejection(RejectionCode.UngroundedName, $"It mentions {name}, which is not in {Sources()}.");
        }

        return null;
    }

    private static StatementRejection Rejection(RejectionCode code, string message) => new() { Code = code, Message = message };
}
