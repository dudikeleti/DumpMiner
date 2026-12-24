// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;

namespace DumpMiner.Code;

/// <summary>Says for a reader what the code of a dump does with a member.</summary>
/// <param name="usages">What was found.</param>
/// <param name="sources">The debug information of the dump's modules.</param>
internal sealed class UsageDescriber(MemberUsages usages, SourceLines sources)
{
    private readonly ExpressionText _text = new(sources);

    /// <summary>The places, a page of each list.</summary>
    /// <param name="skip">How many places to leave out first.</param>
    /// <param name="top">The most places listed; 0 for all.</param>
    /// <param name="except">The code that failed already, whose uses are not told again.</param>
    public MemberUsage Describe(int skip, int top, IReadOnlyList<CodePart> except)
    {
        MemberTarget target = usages.Target;
        CodeMember member = target.Member;
        MemberSets? sets = null;
        MemberCreations? creations = null;
        MemberUses? uses = null;
        if (member.IsField)
        {
            (List<MemberStore> stores, ListPage page) = ListPage.Take([.. usages.Stores.OrderByDescending(static s => s.Clears)], skip, top);
            sets = new MemberSets(page.Total, usages.Stores.Count(static s => s.Clears), page.Skip, page.Truncated, stores.ConvertAll(Set));
            if (member is { IsStatic: false, OfStruct: false })
            {
                (List<MemberMake> makes, page) = ListPage.Take([.. usages.Makes.Where(static m => m.Leaves).OrderBy(static m => m.Sets)], skip, top);
                creations = new MemberCreations(page.Total, page.Skip, page.Truncated, makes.ConvertAll(Creation));
            }
        }

        if (target.CanBeMissing)
        {
            (List<MemberNeed> needs, ListPage page) = ListPage.Take(usages.Uses.FindAll(u => !except.Any(p => p.Has(u.Flow.Method, u.Use.At))), skip, top);
            uses = new MemberUses(page.Total, page.Skip, page.Truncated, needs.ConvertAll(Use));
        }

        return new MemberUsage
        {
            Member = Name(member),
            Kind = !member.IsField ? MemberKind.Method : member.IsStatic ? MemberKind.Static : MemberKind.Field,
            Parameters = member.IsField ? null : [.. member.Parameters.Select(static p => p.Type.Name)],
            Module = CodeTarget.FileName(target.Module),
            MetadataToken = ILNames.Token(MetadataTokens.GetToken(target.Handle)),
            Type = member.ValueType.Name,
            Missing = !target.CanBeMissing ? null : target.IsNumber ? MissingValue.Zero : MissingValue.Null,
            Sets = sets,
            Creations = creations,
            Uses = uses,
            CountReaders = usages.Readers,
            NotFollowed = [.. usages.Skipped.Select(SourceName.Of).Distinct(StringComparer.Ordinal)],
            CountModules = usages.Modules,
            ModulesNotRead = usages.Unread,
        };
    }

    /// <summary>The name of a member as reports have it, <c>Namespace.Type.Name</c>, an accessor's by its property.</summary>
    public static string Name(CodeMember member) =>
        $"{member.Type}.{(!member.IsField && member.Name.StartsWith("set_", StringComparison.Ordinal) ? member.Name["set_".Length..] : member.SourceName)}";

    private MemberSet Set(MemberStore store)
    {
        CodePlace? value = store.Value is { } stored ? new CodePlace(new CodeScope(store.Flow), stored) : null;
        CodeMember method = store.Flow.Method.Member;
        return new MemberSet
        {
            Method = Source(store.Flow),
            Module = Module(store.Flow),
            MetadataToken = ILNames.Token(store.Flow.Method.Token),
            ILOffset = Offset(store.Flow, store.At),
            Source = Line(store.Flow, store.At),
            Expression = value is { } of ? _text.Of(of) : store.Clears ? "null" : null,
            Clears = store.Clears,
            InConstructor = usages.Target.Member.IsStatic ? method.Name == ".cctor" : method.IsConstructor && store.Flow.Inputs(store.At) is [var on, ..] && new CodePlace(new CodeScope(store.Flow), on).IsThis,
            Parameter = value is { } given ? Parameter(given) : null,
        };
    }

    // The parameter that a value is, as the method's caller passed it.
    private static string? Parameter(CodePlace value)
    {
        CodePlace at = value.With(value.Expression.Unconverted);
        if (at.Expression is ILLocal && ExpressionReader.Sources(at) is [{ } only])
        {
            at = only.With(only.Expression.Unconverted);
        }

        ILFlow flow = at.Scope.Flow;
        return at.Expression is ILArgument argument && !at.IsThis && flow.HasOneValue(argument) && flow.Method.ArgumentName(argument.Index) is { Length: > 0 } name ? name : null;
    }

    private MemberCreation Creation(MemberMake make) => new()
    {
        Method = Source(make.Flow),
        Module = Module(make.Flow),
        MetadataToken = ILNames.Token(make.Flow.Method.Token),
        ILOffset = Offset(make.Flow, make.At),
        Source = Line(make.Flow, make.At),
        Type = make.Flow.CallAt(make.At)?.Method.Type ?? usages.Target.Member.Type,
        Sometimes = make.Sets,
    };

    private MemberUse Use(MemberNeed need)
    {
        (ILFlow flow, UncheckedUse use) = need;
        string? held = use.Input >= 0 && use.Input < flow.Inputs(use.At).Length ? _text.Of(new CodePlace(new CodeScope(flow), flow.Inputs(use.At)[use.Input])) : null;
        CodeMember member = usages.Target.Member;
        return new MemberUse
        {
            Method = Source(flow),
            Module = Module(flow),
            MetadataToken = ILNames.Token(flow.Method.Token),
            ILOffset = Offset(flow, use.At),
            Source = Line(flow, use.At),

            // A variable without a name, or a value inside a struct, is told by the member it came from.
            Expression = held is null or ExpressionText.Unnamed or ExpressionText.Nameless ? $"{ExpressionText.ShortName(member.Type)}.{member.SourceName}{(member.IsField || member.PropertyName is not null ? string.Empty : "(…)")}" : held,
            Kind = use.Kind,
            Target = use.Kind switch
            {
                MemberUseKind.Passed => use.To is { } to ? Name(to) : null,
                MemberUseKind.Dereferenced => (flow.FieldAt(use.At) ?? flow.CallAt(use.At)?.Method) is { } asked ? Name(asked) : null,
                _ => null,
            },
        };
    }

    private static string Source(ILFlow flow) => SourceName.Of(flow.Method.Member);

    private static string Module(ILFlow flow) => CodeTarget.FileName(flow.Method.Module);

    private static int Offset(ILFlow flow, int at) => flow.Method.Operations[at].Offset;

    private SourceLocation? Line(ILFlow flow, int at) => sources.Find(flow.Method.Module, flow.Method.Token, Offset(flow, at)).Location;
}
