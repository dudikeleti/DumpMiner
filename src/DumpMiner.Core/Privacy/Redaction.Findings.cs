// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;

namespace DumpMiner.Privacy;

// Free text that the dumped program wrote and a finding quotes: the message given to Environment.FailFast, the message
// the C library recorded before it aborted, or a C++ exception's message, which a fatal-error finding quotes from its
// evidence. It is
// withheld as exception messages are.
public static partial class Redaction
{
    /// <summary>What a message that the dumped program wrote is replaced with.</summary>
    public const string MessagePlaceholder = "(message withheld)";

    /// <summary>
    /// The finding with each message argument that quotes free text the dumped program wrote, such as the message given
    /// to <c>Environment.FailFast</c>, replaced with "(message withheld)", and its sentence rebuilt with it.
    /// <paramref name="withheld"/> counts the arguments withheld.
    /// </summary>
    public static Finding WithoutProgramText(Finding finding, IReadOnlyDictionary<string, Evidence> evidence, out int withheld)
    {
        ArgumentNullException.ThrowIfNull(finding);
        ArgumentNullException.ThrowIfNull(evidence);
        FindingMessage message = finding.Message;
        withheld = message.Arguments.Count(a => QuotesProgramText(a, evidence));
        if (withheld == 0)
        {
            return finding;
        }

        MessageArgument[] arguments = [.. message.Arguments.Select(a => QuotesProgramText(a, evidence) ? a with { Text = MessagePlaceholder } : a)];
        string text = string.Format(CultureInfo.InvariantCulture, CompositeFormat.Parse(message.Template), [.. arguments.Select(static a => (object?)a.Text)]);
        return finding with { Message = message with { Text = text, Arguments = arguments } };
    }

    /// <summary>
    /// The verdict with the sentence of each finding in <paramref name="findings"/> that quotes free text the dumped
    /// program wrote replaced with the sentence <see cref="WithoutProgramText(Finding, IReadOnlyDictionary{string, Evidence}, out int)"/>
    /// rebuilds. <paramref name="withheld"/> is true when the verdict quoted such text.
    /// </summary>
    public static Verdict WithoutProgramText(Verdict verdict, IReadOnlyList<Finding> findings, IReadOnlyDictionary<string, Evidence> evidence, out bool withheld)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        ArgumentNullException.ThrowIfNull(findings);
        string text = verdict.Text;
        foreach (Finding finding in findings)
        {
            Finding kept = WithoutProgramText(finding, evidence, out int quoted);
            if (quoted > 0)
            {
                text = text.Replace(finding.Message.Text, kept.Message.Text, StringComparison.Ordinal);
            }
        }

        withheld = text != verdict.Text;
        return withheld ? verdict with { Text = text } : verdict;
    }

    private static bool QuotesProgramText(MessageArgument argument, IReadOnlyDictionary<string, Evidence> evidence) =>
        argument.EvidenceId is { } id && evidence.TryGetValue(id, out Evidence? cited) && cited is FatalErrorEvidence fatal
        && (fatal.Message == argument.Text || fatal.AbortMessage == argument.Text || fatal.Fault?.CxxException?.Message == argument.Text);
}
