// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Code;

namespace DumpMiner.Rules;

/// <summary>DM0016: which code sets the field whose null or zero an exception was thrown for, and which other code uses it without a check.</summary>
internal sealed class MemberUsageRule : IRule
{
    // The places of each kind that the evidence lists; dumpminer usages gives them all.
    private const int MaxPlaces = 20;

    private static readonly FrozenDictionary<Sentence, CompositeFormat> Sentences = Compose();

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0016",
        Title = "Code that sets and uses the value",
        Problem = "missing-value",
        Cost = RuleCost.Stacks,
        HeapAccess = HeapAccess.Objects,
        Description =
            "When an exception was thrown because a field was null or zero, lists the code that sets the field and the code "
            + "that creates an object and leaves the field without a value, and the other places that use the field the same "
            + "way without a check for null or zero in the same method. When a method had returned the null or the zero, lists "
            + "the other places that use its result without a check. It reads the IL of the program's modules, so it knows "
            + "what the code does and not what the program did: reflection, serializers and native code set fields too, and a "
            + "caller may have made sure of a value. It is a lead for the one who looks for the cause and not the cause.",
        MessageFormat = Sentences[new Sentence(SetBy.Cleared, Used: true, MissingValue.Null)],
        OtherMessageFormats = [.. Sentences.Where(static s => s.Key != new Sentence(SetBy.Cleared, Used: true, MissingValue.Null)).Select(static s => s.Value)],
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        List<Missed> missed = [.. RuleSupport.MissingValues(context)
            .Select(m => context.OriginOf(m.Value) is { } origin ? new Missed(m.Exception, m.Value.Missing, origin) : null)
            .OfType<Missed>()];
        List<Finding> findings = [];
        Inconclusive? undecided = RuleSupport.ValuesNotSearched(context);
        while (missed is [var first, ..])
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<Missed> by = missed.FindAll(m => m.Origin.Member.Is(first.Origin.Member));
            missed.RemoveAll(by.Contains);

            // Of the results of .NET's own methods, such as FirstOrDefault, one says nothing of another.
            if (first.Origin.Member.Definition is (var module, _, _) && MemberScan.IsProgram(module)
                && context.UsagesOf(first.Origin.Member, MaxPlaces, [.. by.SelectMany(static m => m.Origin.Failed)], cancellationToken) is { } usage)
            {
                if (NotSearched(usage) is { } inconclusive)
                {
                    undecided ??= inconclusive;
                }
                else if (Report(context, usage, by) is { } finding)
                {
                    findings.Add(finding);
                }
            }
        }

        return findings.Count > 0 ? new Detected(findings) : undecided is not null ? undecided
            : new RuledOut("No thread was throwing an exception for a null or a zero of the program's own field, or of a method whose result other code uses without a check.")
            {
                RestsOnObjects = RuleSupport.MayThrowForValue(context),
            };
    }

    /// <summary>What to say when nothing was found and there was code that could not be searched; null otherwise.</summary>
    internal static Inconclusive? NotSearched(MemberUsage usage) =>
        usage is { ModulesNotRead: { Count: > 0 } modules, Sets: null or { Total: 0 }, Creations: null or { Total: 0 }, Uses: null or { Total: 0 } }
            ? new Inconclusive(
                OutcomeReason.ImageNotFound,
                $"Neither the dump nor this machine has the code of {RuleSupport.List(modules)}, so the code that "
                + $"{(usage.Kind == MemberKind.Method ? $"uses the result of {usage.Member}" : $"sets and uses {usage.Member}")} was not found.")
            : null;

    private static Finding? Report(RuleContext context, MemberUsage usage, List<Missed> by)
    {
        int cleared = usage.Sets?.CountClearing ?? 0;
        // The places that always leave the field without a value come first.
        SetBy setBy = (usage.Sets, usage.Creations) switch
        {
            (null, _) => SetBy.Result,
            (_, { Items: [{ Sometimes: false }, ..] }) => cleared > 0 ? SetBy.ClearedAndLeftOut : SetBy.LeftOut,
            (_, { Total: > 0 }) => cleared > 0 ? SetBy.ClearedAndMayLeaveOut : SetBy.MayLeaveOut,
            ({ Total: > 0 }, _) => cleared > 0 ? SetBy.Cleared : SetBy.OtherValues,
            _ => SetBy.Nothing,
        };
        bool used = usage.Uses is { Total: > 0 };
        if (setBy == SetBy.Result && !used)
        {
            return null;
        }

        List<string> arguments = [usage.Member];
        List<Subject> subjects = [usage.Kind == MemberKind.Method ? Subject.Method(usage.Member) : Subject.Field(usage.Member)];
        switch (setBy)
        {
            case SetBy.Cleared or SetBy.ClearedAndLeftOut or SetBy.ClearedAndMayLeaveOut:
                Add(cleared, usage.Sets!.Items[0], "places");
                break;
            case SetBy.OtherValues:
                Add(usage.Sets!.Total, usage.Sets.Items[0], "places");
                break;
        }

        if (setBy is SetBy.LeftOut or SetBy.MayLeaveOut or SetBy.ClearedAndLeftOut or SetBy.ClearedAndMayLeaveOut)
        {
            Add(usage.Creations!.Total, usage.Creations.Items[0], "places");
        }

        if (used)
        {
            Add(usage.Uses!.Total, usage.Uses.Items[0], "other places");
        }

        string id = context.AddEvidence(new MemberUsageEvidence
        {
            Title = usage.Kind == MemberKind.Method ? $"Code that uses the result of {usage.Member}" : $"Code that sets and uses {usage.Member}",
            Usage = usage,
        });
        return context.CreateFinding(
            FindingRole.Info,
            Severity.Info,
            Confidence.High,
            arguments: [.. arguments.Select(a => new MessageArgument { Text = a, EvidenceId = id })],
            subjects: [.. subjects.Distinct()],
            evidenceIds: [id, .. by.Select(m => context.AddEvidence(m.Exception)).Distinct(StringComparer.Ordinal)],
            messageFormat: Sentences[new Sentence(setBy, used, by[0].Missing)]);

        // One place is told by its method.
        void Add(int count, CodeLocation first, string noun)
        {
            arguments.Add(count == 1 ? first.Method : $"{HeapFindings.Count(count)} {noun}");
            if (count == 1)
            {
                subjects.Add(Subject.Method(first.Method));
            }
        }
    }

    private static FrozenDictionary<Sentence, CompositeFormat> Compose()
    {
        Dictionary<Sentence, CompositeFormat> sentences = [];
        foreach ((MissingValue missing, string what) in ((MissingValue, string)[])[(MissingValue.Null, "null"), (MissingValue.Zero, "0")])
        {
            Add(SetBy.Cleared, $"{{0}} is set to {what} in {{1}}.", 2);
            Add(SetBy.LeftOut, $"{{0}} is left {what} by the code that creates the object in {{1}}.", 2);
            Add(SetBy.MayLeaveOut, $"{{0}} can be left {what} by the code that creates the object in {{1}}.", 2);
            Add(SetBy.ClearedAndLeftOut, $"{{0}} is set to {what} in {{1}}, and left {what} by the code that creates the object in {{2}}.", 3);
            Add(SetBy.ClearedAndMayLeaveOut, $"{{0}} is set to {what} in {{1}}, and can be left {what} by the code that creates the object in {{2}}.", 3);
            Add(SetBy.OtherValues, $"{{0}} is set in {{1}}, and not to a constant {what} there.", 2);
            Add(SetBy.Nothing, "No code was found that sets {0}.", 1);
            sentences.Add(new Sentence(SetBy.Result, Used: true, missing), CompositeFormat.Parse($"The result of {{0}} is also used in {{1}} without a check for {what} there."));

            void Add(SetBy setBy, string text, int next)
            {
                sentences.Add(new Sentence(setBy, Used: true, missing), CompositeFormat.Parse($"{text} It is also used in {{{next}}} without a check for {what} there."));
                sentences.Add(new Sentence(setBy, Used: false, missing), CompositeFormat.Parse($"{text} No other code was found that uses it without a check for {what}."));
            }
        }

        return sentences.ToFrozenDictionary();
    }

    /// <summary>An exception that was thrown for a null or a zero, and the member that it came from.</summary>
    private sealed record Missed(ExceptionEvidence Exception, MissingValue Missing, MissingOrigin Origin);

    /// <summary>What decides how a finding is worded.</summary>
    private readonly record struct Sentence(SetBy SetBy, bool Used, MissingValue Missing);

    private enum SetBy
    {
        Cleared,
        LeftOut,
        MayLeaveOut,
        ClearedAndLeftOut,
        ClearedAndMayLeaveOut,
        OtherValues,
        Nothing,
        Result,
    }
}
