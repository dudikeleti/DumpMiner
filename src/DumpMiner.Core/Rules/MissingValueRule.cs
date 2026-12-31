// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Code;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>DM0015: how many other objects are without the value whose absence an exception was thrown for, and what sets them apart.</summary>
internal sealed class MissingValueRule : IRule
{
    private static readonly FrozenDictionary<Sentence, CompositeFormat> Sentences = Compose();

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0015",
        Title = "Other objects without the value",
        Problem = "missing-value",
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Description =
            "When an exception was thrown because a field of an object was null or zero, reports how many of the live objects "
            + "of that type are without the value too, and what those have in common that the others do not: the same value "
            + "in another field, a null, an object of one type, an empty collection or a negative number. It reports only "
            + "what at least 90% of them share and at most 10% of the others do, and what chance gives in less than one "
            + "comparison of 200. For an element of an array or a list, reports how many of its elements are missing. It is "
            + "a fact worth knowing and not a cause.",
        MessageFormat = Sentences[new Sentence(Group.Several, MissingValue.Null, null)],
        OtherMessageFormats = [.. Sentences.Where(static s => s.Key != new Sentence(Group.Several, MissingValue.Null, null)).Select(static s => s.Value)],
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        List<Missed> missed = [.. RuleSupport.MissingValues(context)
            .Select(m => context.PlaceOf(m.Value) is { } place ? new Missed(m.Exception, m.Value, place) : null)
            .OfType<Missed>()];
        if (missed.Count == 0 || context.Session is not { } session)
        {
            return RuleSupport.ValuesNotSearched(context) ?? (RuleResult)new RuledOut("No thread was throwing an exception for a null or a zero that a field of an object or an element of an array or a list held.");
        }

        // The finding is how many of all objects lack the value, and a damaged heap has only some of them.
        if ((context.HeapShortfall(HeapAccess.Objects) ?? context.Damage()) is { } shortfall)
        {
            return shortfall;
        }

        using var comparer = new FieldComparer(session, cancellationToken);
        OrderedDictionary<(string Type, bool Derived, string Path, MissingValue Missing), (ComparedField Field, List<Missed> By)> fields = [];
        OrderedDictionary<(ulong Collection, MissingValue Missing), List<Missed>> collections = [];
        try
        {
            foreach (Missed one in missed)
            {
                if (one.Place is MissingElement { Collection: var collection })
                {
                    if (!collections.TryGetValue((collection, one.Value.Missing), out List<Missed>? by))
                    {
                        collections.Add((collection, one.Value.Missing), by = []);
                    }

                    by.Add(one);
                }
                else if (one.Place is MissingField place && comparer.FieldOf(place, one.Value.Missing) is { } field)
                {
                    var key = (field.Name, field.Derived, field.Path, field.Missing);
                    if (fields.TryGetValue(key, out var known))
                    {
                        field.Dispose();
                    }
                    else
                    {
                        fields.Add(key, known = (field, []));
                    }

                    known.By.Add(one);
                    if (place.Holder is { } holder)
                    {
                        known.Field.Used.Add(holder);
                    }
                }
            }

            if (fields.Count > 0)
            {
                comparer.Count(context.Heap, [.. fields.Values.Select(static f => f.Field)]);
            }

            List<Finding> findings = [];
            foreach ((ComparedField field, List<Missed> by) in Once(fields.Values))
            {
                // One object has no others to compare with. Without the one that the code used, nothing may be missing any more.
                if (field.HasName && field.Count > 1 && (field.CountMissing > 0 || field.Used.Count > 0))
                {
                    findings.Add(Report(context, comparer, field, by));
                }
            }

            foreach (((ulong collection, MissingValue missing), List<Missed> by) in collections)
            {
                if (comparer.Elements(collection, missing) is (var type, > 1 and var count, var without))
                {
                    findings.Add(Report(context, collection, type, count, without, by));
                }
            }

            return findings.Count > 0 ? new Detected(findings) : RuleSupport.ValuesNotSearched(context) ?? (RuleResult)new RuledOut("No other object of the type, and no other element, is there to compare with.");
        }
        finally
        {
            foreach ((ComparedField field, _) in fields.Values)
            {
                field.Dispose();
            }
        }
    }

    /// <summary>
    /// The fields, each once. An exception whose object the dump does not show is compared with every live object that has
    /// the field: when those are of one type, they are the ones an exception whose object the dump does show is compared with.
    /// </summary>
    private static IEnumerable<(ComparedField Field, List<Missed> By)> Once(IEnumerable<(ComparedField Field, List<Missed> By)> fields)
    {
        foreach (var same in fields.GroupBy(static f => (f.Field.Name, f.Field.Derived, f.Field.Path, f.Field.Missing)))
        {
            (ComparedField Field, List<Missed> By)[] all = [.. same.OrderByDescending(static f => f.Field.Used.Count)];
            // That the object the dump shows has a value by now says nothing about the one it does not show.
            if (all.Length > 1 && !IsSetSince(StatesOfUsed(all[0].Field)))
            {
                yield return (all[0].Field, [.. same.SelectMany(static f => f.By)]);
                continue;
            }

            foreach (var one in all)
            {
                yield return one;
            }
        }
    }

    private static FieldState[] StatesOfUsed(ComparedField field) => [.. Enumerable.Range(0, field.Count).Where(i => field.Used.Contains(field.AddressAt(i))).Select(field.StateAt)];

    private static bool IsSetSince(FieldState[] used) => used.Length > 0 && Array.TrueForAll(used, static state => state == FieldState.Present);

    private static Finding Report(RuleContext context, FieldComparer comparer, ComparedField field, List<Missed> by)
    {
        FieldState[] used = StatesOfUsed(field);
        bool setSince = IsSetSince(used);
        long others = field.Count - field.CountNotRead - field.CountMissing;
        NoTraitsReason? none = setSince ? NoTraitsReason.SetSince
            : others == 0 ? NoTraitsReason.AllMissing
            : !TraitFinder.CanTell(others + field.CountMissing, field.CountMissing) ? NoTraitsReason.TooFewObjects
            : null;
        IReadOnlyList<SharedTrait> traits = none is null ? comparer.TraitsOf(field) : [];
        Group group = setSince ? Group.SetSince
            : field.CountMissing == field.Count ? Group.All
            : field.CountMissing != 1 ? Group.Several
            : used.Contains(FieldState.Missing) ? Group.OnlyUsed : Group.Only;

        // A sentence that names what the others share would be read as what the one that the code used has.
        SharedTrait? trait = traits.FirstOrDefault(static t => t.Used != false);
        ValueSource source = by[0].Value.Sources[^1];
        string without = What(field.Missing);
        string id = context.AddEvidence(new ValueComparisonEvidence
        {
            Title = string.Create(CultureInfo.InvariantCulture, $"{field.CountMissing:N0} of {field.Count:N0} live {field.Name} objects {(field.CountMissing == 1 ? "has" : "have")} {without} in {field.Path}"),
            Missing = field.Missing,
            Field = source.Name,
            Property = source.Property,
            Type = field.Name,
            Compared = field.Derived ? ComparedGroup.DerivedTypes : ComparedGroup.Type,
            Count = field.Count,
            CountMissing = field.CountMissing,
            CountNotRead = field.CountNotRead,
            Used = [.. by.Select(static m => m.Value.Sources[^1].Holder).OfType<ObjectRef>().Distinct()],
            Traits = traits,
            NoTraits = none,
            Query = field.Query([.. traits.Select(static t => t.Field)]),
        });

        string count = HeapFindings.Count(field.Count);
        string missing = HeapFindings.Count(field.CountMissing);
        List<string> arguments = group switch
        {
            Group.SetSince => [field.Name, field.Path, field.CountMissing == 0 ? "none" : missing, count],
            Group.Several => [count, field.Name, missing, field.Path],
            _ => [count, field.Name, field.Path],
        };
        if (trait is not null)
        {
            string sharing = trait.CountOfOthers == 0 ? "none" : HeapFindings.Count(trait.CountOfOthers);
            arguments.AddRange(group == Group.Several ? [trait.Count < field.CountMissing ? HeapFindings.Count(trait.Count) : trait.Count == 2 ? "both" : $"all {missing}", trait.Field, sharing] : [trait.Field, sharing]);
        }

        return Create(context, Sentences[new Sentence(group, field.Missing, trait?.Kind)], arguments, id, [Subject.Field(source.Name), Subject.Type(field.Name), .. trait is null ? [] : (Subject[])[Subject.Field($"{field.Name}.{trait.Field}")]], by);
    }

    private static Finding Report(RuleContext context, ulong collection, ClrType type, long count, long missing, List<Missed> by)
    {
        MissingValue what = by[0].Value.Missing;
        string typeName = type.DisplayName ?? HeapGraph.UnknownType;

        // The name of an element ends with its index.
        string element = by[0].Value.Sources[^1].Name;
        string name = element[..element.LastIndexOf('[')];
        string id = context.AddEvidence(new ValueComparisonEvidence
        {
            Title = string.Create(CultureInfo.InvariantCulture, $"{missing:N0} of {count:N0} elements of {name} {(missing == 1 ? "is" : "are")} {What(what)}"),
            Missing = what,
            Field = name,
            Type = typeName,
            Compared = ComparedGroup.Elements,
            Count = count,
            CountMissing = missing,
            CountNotRead = 0,
            Used = [new ObjectRef { Address = Hex.Address(collection), Type = typeName }],
            Traits = [],
            NoTraits = NoTraitsReason.Elements,
            Query = null,
        });
        (Group group, string[] arguments) = missing switch
        {
            0 => (Group.NoElement, [HeapFindings.Count(count), name]),
            1 => (Group.OnlyElement, [HeapFindings.Count(count), name]),
            _ when missing == count => (Group.AllElements, [HeapFindings.Count(count), name]),
            _ => (Group.SeveralElements, new[] { HeapFindings.Count(missing), HeapFindings.Count(count), name }),
        };
        return Create(context, Sentences[new Sentence(group, what, null)], arguments, id, [Subject.Field(name), Subject.Type(typeName)], by);
    }

    private static Finding Create(RuleContext context, CompositeFormat format, IReadOnlyList<string> arguments, string evidenceId, IReadOnlyList<Subject> subjects, List<Missed> by) => context.CreateFinding(
        FindingRole.Info,
        Severity.Info,
        Confidence.High,
        arguments: [.. arguments.Select(a => new MessageArgument { Text = a, EvidenceId = evidenceId })],
        subjects: subjects,
        evidenceIds: [evidenceId, .. by.Select(m => context.AddEvidence(m.Exception)).Distinct(StringComparer.Ordinal)],
        messageFormat: format);

    private static string What(MissingValue missing) => missing == MissingValue.Zero ? "0" : "null";

    private static FrozenDictionary<Sentence, CompositeFormat> Compose()
    {
        Dictionary<Sentence, CompositeFormat> sentences = [];
        foreach (MissingValue missing in (MissingValue[])[MissingValue.Null, MissingValue.Zero])
        {
            string what = What(missing);
            Add(Group.All, $"All {{0}} live {{1}} objects have {what} in {{2}}.");
            Add(Group.SetSince, $"The {{0}} object that the code used has a value in {{1}} by now; {{2}} of the {{3}} live objects of its type have {what} there.");
            Add(Group.SeveralElements, $"{{0}} of the {{1}} elements of {{2}} are {what}.");
            Add(Group.OnlyElement, $"Only one of the {{0}} elements of {{1}} is {what}.");
            Add(Group.AllElements, $"All {{0}} elements of {{1}} are {what}.");
            Add(Group.NoElement, $"None of the {{0}} elements of {{1}} is {what} by now.");

            AddWithTraits(Group.Several, $"Of the {{0}} live {{1}} objects, {{2}} have {what} in {{3}}", static kind => $", and {{5}} is {kind switch
            {
                TraitKind.Value => "the same",
                TraitKind.Null => "null",
                TraitKind.Type => "an object of the same type",
                TraitKind.Empty => "empty",
                _ => "negative",
            }} in {{4}} of them, and in {{6}} of the others");
            foreach ((Group group, string which) in ((Group, string)[])[(Group.OnlyUsed, "the one that the code used"), (Group.Only, "one")])
            {
                AddWithTraits(group, $"Of the {{0}} live {{1}} objects, only {which} has {what} in {{2}}", static kind => $", and its {{3}} is {kind switch
                {
                    TraitKind.Value => "the same",
                    TraitKind.Null => "null, which it is",
                    TraitKind.Type => "an object of the same type",
                    TraitKind.Empty => "empty, which it is",
                    _ => "negative, which it is",
                }} in {{4}} of the others");
            }

            void Add(Group group, string text) => sentences.Add(new Sentence(group, missing, null), CompositeFormat.Parse(text));

            void AddWithTraits(Group group, string text, Func<TraitKind, string> tail)
            {
                Add(group, text + ".");
                foreach (TraitKind kind in Enum.GetValues<TraitKind>().Where(static k => k != TraitKind.Unknown))
                {
                    sentences.Add(new Sentence(group, missing, kind), CompositeFormat.Parse($"{text}{tail(kind)}."));
                }
            }
        }

        return sentences.ToFrozenDictionary();
    }

    /// <summary>An exception that was thrown for a null or a zero, and where on the heap that was.</summary>
    private sealed record Missed(ExceptionEvidence Exception, FaultingValue Value, MissingPlace Place);

    /// <summary>What decides how a finding is worded.</summary>
    private readonly record struct Sentence(Group Group, MissingValue Missing, TraitKind? Trait);

    private enum Group
    {
        Several,
        OnlyUsed,
        Only,
        All,
        SetSince,
        SeveralElements,
        OnlyElement,
        AllElements,
        NoElement,
    }
}
