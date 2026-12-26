// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;

namespace DumpMiner.Privacy;

// Free text that the dumped program wrote and a finding quotes: the message given to Environment.FailFast, the message
// the C library recorded before it aborted, or a C++ exception's message, which a fatal-error finding quotes from its
// evidence. It is withheld as exception messages are. The string literals of an expression that was null or zero are the
// program's strings, and are withheld where those are, and so are the texts that objects without a value share.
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
        return Rebuilt(finding, a => QuotesProgramText(a, evidence) ? MessagePlaceholder : a.Text, out withheld);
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
        return Rebuilt(verdict, findings.Select(f => (f, WithoutProgramText(f, evidence, out _))), out withheld);
    }

    /// <summary>
    /// The finding with the text of the string literals in an expression that was null or zero, such as
    /// <c>prices["EUR"]</c>, replaced with "&lt;withheld&gt;", and its sentence rebuilt with it.
    /// <paramref name="withheld"/> counts the arguments changed.
    /// </summary>
    public static Finding WithoutStringLiterals(Finding finding, IReadOnlyDictionary<string, Evidence> evidence, out int withheld)
    {
        ArgumentNullException.ThrowIfNull(finding);
        ArgumentNullException.ThrowIfNull(evidence);
        return Rebuilt(finding, a => QuotesExpression(a, evidence) ? WithoutStringLiterals(a.Text) : a.Text, out withheld);
    }

    /// <summary>
    /// The verdict with the sentence of each finding in <paramref name="findings"/> that quotes such an expression replaced
    /// with the sentence <see cref="WithoutStringLiterals(Finding, IReadOnlyDictionary{string, Evidence}, out int)"/> rebuilds.
    /// <paramref name="withheld"/> is true when the verdict changed.
    /// </summary>
    public static Verdict WithoutStringLiterals(Verdict verdict, IReadOnlyList<Finding> findings, IReadOnlyDictionary<string, Evidence> evidence, out bool withheld)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        ArgumentNullException.ThrowIfNull(findings);
        return Rebuilt(verdict, findings.Select(f => (f, WithoutStringLiterals(f, evidence, out _))), out withheld);
    }

    /// <summary>What was null or zero, with the text of each string literal in its expressions replaced with "&lt;withheld&gt;"; the same instance when there is none.</summary>
    public static FaultingValue WithoutStringLiterals(FaultingValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        FaultingValue kept = value with
        {
            Expression = WithoutStringLiterals(value.Expression),
            From = value.From is { } from ? WithoutStringLiterals(from) : null,
            Sources = [.. value.Sources.Select(static s => s with { Name = WithoutStringLiterals(s.Name) })],
        };
        return (kept.Expression, kept.From) == (value.Expression, value.From) && kept.Sources.SequenceEqual(value.Sources) ? value : kept;
    }

    /// <summary>
    /// What the code does with a member, with the text of each string literal in its expressions replaced with
    /// "&lt;withheld&gt;". <paramref name="withheld"/> counts the places that had one.
    /// </summary>
    public static MemberUsage WithoutStringLiterals(MemberUsage usage, out int withheld)
    {
        ArgumentNullException.ThrowIfNull(usage);
        int places = 0;
        MemberUsage kept = usage with
        {
            Sets = usage.Sets is { } sets ? sets with { Items = [.. sets.Items.Select(s => s.Expression is { } stored ? s with { Expression = Without(stored) } : s)] } : null,
            Uses = usage.Uses is { } uses ? uses with { Items = [.. uses.Items.Select(u => u with { Expression = Without(u.Expression) })] } : null,
        };
        withheld = places;
        return places == 0 ? usage : kept;

        string Without(string expression)
        {
            string text = WithoutStringLiterals(expression);
            places += text == expression ? 0 : 1;
            return text;
        }
    }

    /// <summary>What the code does with a member, with the source file of each place reduced to its name.</summary>
    public static MemberUsage WithoutFolders(MemberUsage usage)
    {
        ArgumentNullException.ThrowIfNull(usage);
        return usage with
        {
            Sets = usage.Sets is { } sets ? sets with { Items = [.. sets.Items.Select(Without)] } : null,
            Creations = usage.Creations is { } creations ? creations with { Items = [.. creations.Items.Select(Without)] } : null,
            Uses = usage.Uses is { } uses ? uses with { Items = [.. uses.Items.Select(Without)] } : null,
        };

        static T Without<T>(T place)
            where T : CodeLocation => place.Source is { } source ? place with { Source = source with { File = FileNameOf(source.File) } } : place;
    }

    /// <summary>
    /// The comparison with the texts that objects share replaced with their lengths: they are the program's strings.
    /// <paramref name="withheld"/> counts them.
    /// </summary>
    public static ValueComparisonEvidence WithoutTexts(ValueComparisonEvidence comparison, out int withheld)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        withheld = comparison.Traits.Count(static t => t.Value is { Kind: QueryValueKind.Text, Text.Length: > 0 });
        return withheld == 0 ? comparison : comparison with
        {
            Traits = [.. comparison.Traits.Select(static t => t.Value is { Kind: QueryValueKind.Text, Text: { Length: > 0 } text } value ? t with { Value = value with { Text = null, Length = value.Length ?? text.Length } } : t)],
        };
    }

    private static Finding Rebuilt(Finding finding, Func<MessageArgument, string> textOf, out int changed)
    {
        FindingMessage message = finding.Message;
        MessageArgument[] arguments = [.. message.Arguments.Select(a => a with { Text = textOf(a) })];
        changed = arguments.Zip(message.Arguments).Count(static p => p.First.Text != p.Second.Text);
        if (changed == 0)
        {
            return finding;
        }

        string text = string.Format(CultureInfo.InvariantCulture, CompositeFormat.Parse(message.Template), [.. arguments.Select(static a => (object?)a.Text)]);
        return finding with { Message = message with { Text = text, Arguments = arguments } };
    }

    private static Verdict Rebuilt(Verdict verdict, IEnumerable<(Finding Finding, Finding Kept)> findings, out bool changed)
    {
        string text = findings.Aggregate(verdict.Text, static (text, f) =>
            ReferenceEquals(f.Finding, f.Kept) ? text : text.Replace(f.Finding.Message.Text, f.Kept.Message.Text, StringComparison.Ordinal));
        changed = text != verdict.Text;
        return changed ? verdict with { Text = text } : verdict;
    }

    private static string WithoutStringLiterals(string expression) => StringLiteral().Replace(expression, $"\"{DecompileReport.WithheldString}\"");

    private static bool QuotesProgramText(MessageArgument argument, IReadOnlyDictionary<string, Evidence> evidence) =>
        argument.EvidenceId is { } id && evidence.TryGetValue(id, out Evidence? cited) && cited is FatalErrorEvidence fatal
        && (fatal.Message == argument.Text || fatal.AbortMessage == argument.Text || fatal.Fault?.CxxException?.Message == argument.Text);

    private static bool QuotesExpression(MessageArgument argument, IReadOnlyDictionary<string, Evidence> evidence) =>
        argument.EvidenceId is { } id && evidence.TryGetValue(id, out Evidence? cited) && cited is ExceptionEvidence exception
        && exception.Exception.Chain().Any(e => e.FaultingValue?.Expression == argument.Text);

    // As ILNames.Quote writes one: a quote or a backslash inside it has a backslash before it.
    [GeneratedRegex(@"""(?:[^""\\]|\\.)*""", RegexOptions.CultureInvariant)]
    private static partial Regex StringLiteral();
}
