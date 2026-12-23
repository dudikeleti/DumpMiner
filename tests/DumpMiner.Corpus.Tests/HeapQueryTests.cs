// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// Every query a scenario asked of its own objects while it ran, asked again of its dump: each answer must be the one
/// the living process gave, object by object and value by value.
/// </summary>
public sealed class HeapQueryTests
{
    private const string Queries = "queries";
    private const string Fields = "fields";

    public static TheoryData<string> Cases =>
        [.. CorpusCase.Ids().Select(static row => row.Data).Where(static id => id == CorpusCase.NoCorpus || CorpusCase.Load(id).Facts.ContainsKey(Queries))];

    public static TheoryData<string> WebCases
    {
        get
        {
            string[] ids = [.. Cases.Select(static row => row.Data).Where(static id => id.StartsWith("requests-in-flight", StringComparison.Ordinal))];
            return ids.Length > 0 ? [.. ids] : [CorpusCase.NoCorpus];
        }
    }

    public static TheoryData<string> FieldCases =>
        [.. CorpusCase.Ids().Select(static row => row.Data).Where(static id => id == CorpusCase.NoCorpus || CorpusCase.Load(id).Facts.ContainsKey(Fields))];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_query_gets_the_answer_the_process_gave(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using var measurements = new HeapMeasurements(session);
        var wrong = new StringBuilder();
        int count = 0;
        foreach (JsonNode? question in corpusCase.Facts[Queries]!.AsArray())
        {
            count++;
            string name = question!["name"]!.GetValue<string>();
            try
            {
                HeapQuery query = Query(question["query"]!);
                HeapQueryReport report = measurements.Query(query, new HeapQueryOptions { Top = 0, MaxTextLength = 0 }, onePage: false, TestContext.Current.CancellationToken);
                foreach (string problem in Compare(question["answer"]!, report.Result!))
                {
                    wrong.AppendLine(CultureInfo.InvariantCulture, $"{name}: {problem}");
                }
            }
            catch (ArgumentException ex)
            {
                wrong.AppendLine(CultureInfo.InvariantCulture, $"{name}: {ex.Message}");
            }
        }

        Assert.NotEqual(0, count);
        Assert.True(wrong.Length == 0, wrong.ToString());
    }

    /// <summary>Listed or grouped, the same objects match, and the same fields hold them.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void Grouping_a_query_changes_neither_what_matches_nor_what_holds_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using var measurements = new HeapMeasurements(session);
        HeapQuery[] queries = [.. corpusCase.Facts[Queries]!.AsArray().Select(static q => Query(q!["query"]!)).Where(static q => q is { IsGrouped: false, Holders: true })];
        foreach (HeapQuery query in queries)
        {
            HeapQueryResult listed = Ask(query);
            HeapQueryResult grouped = Ask(query with { GroupBy = ["type()"], Show = null, OrderBy = null, Descending = null });

            Assert.Equal(listed.Matched, grouped.Matched);
            Assert.Equal(listed.Types.Items, grouped.Types.Items);
            Assert.Equal(listed.Holders!.Items, grouped.Holders!.Items);
        }

        HeapQueryResult Ask(HeapQuery query) => measurements.Query(query, new HeapQueryOptions { Top = 0 }, onePage: false, TestContext.Current.CancellationToken).Result!;
    }

    /// <summary>
    /// The query for the objects of a group finds as many as the group counts, and they take up as much; a query written
    /// out as a person types it is the same query.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_group_leads_to_its_objects(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using var measurements = new HeapMeasurements(session);
        var wrong = new StringBuilder();
        int followed = 0;
        foreach (JsonNode? question in corpusCase.Facts[Queries]!.AsArray())
        {
            HeapQuery query = Query(question!["query"]!);
            Assert.All(query.Where ?? [], static c => Assert.Equal(c, HeapQueryCondition.Read(c.Write(), c.IgnoreCase)));
            if (!query.IsGrouped)
            {
                continue;
            }

            foreach (HeapQueryGroup group in Ask(query).Groups!.Items.Take(20))
            {
                if (query.ObjectsOf(group) is not { } members)
                {
                    wrong.AppendLine(CultureInfo.InvariantCulture, $"{question["name"]}: nothing leads to the objects of {Row(group.Keys)}");
                    continue;
                }

                followed++;
                HeapQueryResult found = Ask(members);
                if (found.Matched != group.Objects)
                {
                    wrong.AppendLine(CultureInfo.InvariantCulture, $"{question["name"]}: {Row(group.Keys)} is {group.Objects}, and its query finds {found.Matched}");
                }
            }
        }

        Assert.True(wrong.Length == 0, wrong.ToString());
        Assert.True(followed > 0 || !id.StartsWith("stored-orders", StringComparison.Ordinal));

        HeapQueryResult Ask(HeapQuery query) => measurements.Query(query, new HeapQueryOptions { Top = 0 }, onePage: false, TestContext.Current.CancellationToken).Result!;
    }

    /// <summary>
    /// A name that no object has is refused, wherever in a query it is and however far its path leads: an answer of
    /// nothing would say that no object has the value.
    /// </summary>
    [Theory]
    [InlineData("Tenant", "has a field Tenant. DumpMiner.Corpus.Scenarios.Marketplace.Order has ")]
    [InlineData("length()", "No object of type DumpMiner.Corpus.Scenarios.Marketplace.Order has a value length().")]
    [InlineData("Buyer.Cty", "Buyer leads to an object of type DumpMiner.Corpus.Scenarios.Marketplace.Buyer, which has no Cty. DumpMiner.Corpus.Scenarios.Marketplace.Buyer has ")]
    [InlineData("Buyer.Address.Cty", "Buyer.Address leads to an object of type DumpMiner.Corpus.Scenarios.Marketplace.Address, which has no Cty.")]
    [InlineData("Buyer.length()", "Buyer references no object that has length().")]
    [InlineData("Total.Amnt", "Total is a struct of type DumpMiner.Corpus.Scenarios.Marketplace.Money, which has no Amnt. DumpMiner.Corpus.Scenarios.Marketplace.Money has ")]
    [InlineData("Total.count()", "Total holds a value (struct), which has no count(): that is of an object.")]
    [InlineData("Units.Boxes", "Units holds a value (integer), which has no fields.")]
    [InlineData("Units.length()", "Units holds a value (integer), which has no length(): that is of an object.")]
    [InlineData("Discount.size()", "which has no size(): that is of an object.")]
    [InlineData("TenantId._firstChar", "TenantId leads to an object of type System.String, which has no _firstChar. A string has value(), its text, and length().")]
    public void A_name_no_object_has_is_refused_wherever_it_is(string path, string says)
    {
        var corpusCase = CorpusCase.Load(StoredOrders());
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using var measurements = new HeapMeasurements(session);
        var orders = new HeapQuery { From = new HeapQuerySource { Type = "DumpMiner.Corpus.Scenarios.Marketplace.Order", Derived = true } };
        HeapQueryCondition none = HeapQueryCondition.Read("Id = -1");

        Assert.All(
            [
                orders with { Show = [path] },
                orders with { Where = [none], Show = [path] },
                orders with { Where = [HeapQueryCondition.Read($"{path} = null")] },
                orders with { Where = [none, HeapQueryCondition.Read($"{path} != null")] },
                orders with { GroupBy = [path] },
                orders with { OrderBy = path },
                orders with { Sum = path },
            ],
            query => Assert.Contains(says, Assert.Throws<ArgumentException>(() => measurements.Query(query, new HeapQueryOptions(), onePage: false, TestContext.Current.CancellationToken)).Message, StringComparison.Ordinal));
    }

    /// <summary>
    /// Which object a field declared as an interface holds is up to the program: IIS keeps a request in another type than
    /// Kestrel, with the same path and no endpoint. What is shown of a request then says what is missing; a condition or
    /// a group would find nothing, and is refused.
    /// </summary>
    [Theory]
    [MemberData(nameof(WebCases))]
    public void What_an_interface_holds_may_lack_a_field_that_is_shown(string id)
    {
        const string Missing = "_features.Collection.NotOfKestrel";
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using var measurements = new HeapMeasurements(session);
        HeapQuery requests = ReadyQueries.Get("web-requests").With([]);

        HeapQueryResult shown = Ask(requests with { Show = ["_features.Collection.Path", Missing] });

        Assert.Equal(26, shown.Matched.Count);
        Assert.All(shown.Objects!.Items, static r => Assert.Equal([QueryValueKind.Text, QueryValueKind.Absent], r.Values.Select(static v => v.Kind)));
        Assert.All(
            [
                requests with { Show = ["_features.Collection.Path", "_features.Gathered"] },
                requests with { Show = null, GroupBy = [Missing] },
                requests with { Show = null, OrderBy = Missing },
                requests with { Where = [HeapQueryCondition.Read($"{Missing} = null")] },
            ],
            query => Assert.Contains("which has no ", Assert.Throws<ArgumentException>(() => Ask(query)).Message, StringComparison.Ordinal));

        HeapQueryResult Ask(HeapQuery query) => measurements.Query(query, new HeapQueryOptions { Top = 0 }, onePage: false, TestContext.Current.CancellationToken).Result!;
    }

    /// <summary>
    /// What the metadata declares as a nullable number is what the runtime's data access library says, wherever it says
    /// anything, laid out as the reader takes it to be: its flag first, then the value at an offset of its own size.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void The_metadata_declares_a_nullable_number_as_the_runtime_lays_it_out(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        var signatures = new FieldSignatures(session);
        var objects = new ObjectReader(session.Runtime!.Heap, signatures, TestContext.Current.CancellationToken);
        int declared = 0;
        foreach (ClrInstanceField field in session.Runtime.Heap.EnumerateObjects().Select(static o => o.Type!).Distinct().SelectMany(static t => t.Fields).Where(static f => f.ElementType == ClrElementType.Struct))
        {
            string name = $"{field.ContainingType.Name}.{field.Name}, a {field.Type?.Name}";
            ClrElementType? number = signatures.NullablePrimitive(field);
            declared += number is null ? 0 : 1;

            // A generic definition stands for a type the library did not find.
            if (field.Type is not { MethodTable: not 0, Fields: [{ Name: "hasValue" } flag, { Name: "value" } value] } type || objects.IsOtherLayout(type))
            {
                continue;
            }

            bool isNumber = !value.IsObjectReference && value.ElementType != ClrElementType.Struct && value.Type is not { IsEnum: true };
            if (number is not null)
            {
                Assert.True(isNumber && value.ElementType == number, $"{name}: {number} in the metadata, {value.ElementType} in the runtime.");
                Assert.Equal((0, objects.ValueSize(value.ElementType, null)), (flag.Offset, value.Offset));
            }
            else
            {
                Assert.True(!isNumber || ObjectReader.IsGeneric(field.ContainingType), $"{name}: not a nullable number in the metadata.");
            }
        }

        Assert.NotEqual(0, declared);
    }

    [Fact]
    public void A_null_on_the_way_is_a_null_and_tells_nothing_about_the_names_after_it()
    {
        var corpusCase = CorpusCase.Load(StoredOrders());
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using var measurements = new HeapMeasurements(session);
        var exceptions = new HeapQuery { From = new HeapQuerySource { Type = "System.OutOfMemoryException" }, Show = ["_innerException._message", "_innerException.length()", "_message.length()"] };

        HeapQueryResult result = measurements.Query(exceptions, new HeapQueryOptions(), onePage: false, TestContext.Current.CancellationToken).Result!;

        // The runtime makes one at startup, never thrown, which no exception caused.
        Assert.NotEmpty(result.Objects!.Items);
        Assert.All(result.Objects.Items, static o => Assert.Equal((QueryValueKind.Null, QueryValueKind.Null), (o.Values[0].Kind, o.Values[1].Kind)));
        Assert.Contains("Buyer leads to", Assert.Throws<ArgumentException>(() => measurements.Fields(new FieldListOptions { Type = "DumpMiner.Corpus.Scenarios.Marketplace.Order", Path = "Buyer.Addres" }, TestContext.Current.CancellationToken)).Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// With text withheld, no answer gives any, and none is given to a query that compares what is in a text: how many
    /// strings contain a guess tells as much as the text does.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void With_text_withheld_no_query_gives_away_what_is_in_a_text(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using var measurements = new HeapMeasurements(session);
        int texts = 0;
        foreach (JsonNode? question in corpusCase.Facts[Queries]!.AsArray())
        {
            string name = question!["name"]!.GetValue<string>();
            HeapQuery query = Query(question["query"]!);
            HeapQueryResult open = Ask(query, withhold: false);
            if (query.Where?.Any(c => ComparesText(query, c)) == true)
            {
                Exception? refusal = Record.Exception(() => Ask(query, withhold: true));
                Assert.True(refusal is ArgumentException { Message: { } message } && message.Contains("withheld", StringComparison.Ordinal), name);
                continue;
            }

            HeapQueryResult withheld = Ask(query, withhold: true);
            Assert.True(open.Matched.Count == withheld.Matched.Count, name);
            foreach ((HeapQueryValue given, HeapQueryValue kept) in Values(open).Zip(Values(withheld)))
            {
                bool isText = given.Kind == QueryValueKind.Text;
                texts += isText ? 1 : 0;
                Assert.Equal(isText ? given with { Text = null, Length = given.Text!.Length } : given, kept);
            }
        }

        Assert.True(id == CorpusCase.NoCorpus || texts > 0 || !id.StartsWith("stored-orders", StringComparison.Ordinal));

        HeapQueryResult Ask(HeapQuery query, bool withhold) =>
            measurements.Query(query, new HeapQueryOptions { Top = 0, MaxTextLength = 0, WithholdText = withhold }, onePage: false, TestContext.Current.CancellationToken).Result!;

        // Whether a condition compared a text of an object, asked of the values it compared.
        bool ComparesText(HeapQuery query, HeapQueryCondition condition) =>
            condition.Op != QueryOperator.SameAs && condition.Value.Kind == JsonValueKind.String &&
            Ask(new HeapQuery { From = query.From, Where = [HeapQueryCondition.Read("size() > 0", ignoreCase: false)], Show = [condition.Field] }, withhold: false).Objects!.Items.Any(static o => o.Values[0].Kind == QueryValueKind.Text);

        static IEnumerable<HeapQueryValue> Values(HeapQueryResult result) =>
            (result.Objects?.Items.SelectMany(static o => o.Values) ?? []).Concat(result.Groups?.Items.SelectMany(static g => g.Keys) ?? []);
    }

    /// <summary>The names a page or an agent offers to choose from are the fields the objects have, and hold what they say.</summary>
    [Theory]
    [MemberData(nameof(FieldCases))]
    public void Every_field_list_is_what_reflection_gave(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using var measurements = new HeapMeasurements(session);
        var wrong = new StringBuilder();
        foreach (JsonNode? list in corpusCase.Facts[Fields]!.AsArray())
        {
            string type = list!["type"]!.GetValue<string>();
            string? path = list["path"]?.GetValue<string>();
            FieldListReport report = measurements.Fields(new FieldListOptions { Type = type, Path = path }, TestContext.Current.CancellationToken);
            foreach (string problem in Difference(
                list["fields"]!.AsArray().Select(static f => $"{f!["name"]} {Joined(f["kinds"]!)} {f["nullable"]} {Joined(f["members"])}"),
                report.Fields!.Select(static f => $"{f.Name} {string.Join('/', f.Kinds.Select(AnalysisJsonContext.Wire).Order(StringComparer.Ordinal))} {(f.Nullable ? "true" : "false")} {string.Join('/', (f.Members ?? []).Order(StringComparer.Ordinal))}"),
                ordered: false))
            {
                wrong.AppendLine(CultureInfo.InvariantCulture, $"{type} {path}: {problem}");
            }
        }

        Assert.True(wrong.Length == 0, wrong.ToString());

        static string Joined(JsonNode? values) => string.Join('/', (values?.AsArray() ?? []).Select(static v => v!.GetValue<string>()).Order(StringComparer.Ordinal));
    }

    private static string StoredOrders() => Cases.Select(static row => row.Data).FirstOrDefault(static id => id.StartsWith("stored-orders", StringComparison.Ordinal)) ?? CorpusCase.NoCorpus;

    // A query, or the name of one that comes with DumpMiner and its parameters.
    private static HeapQuery Query(JsonNode asked) => asked["ready"]?.GetValue<string>() is { } ready
        ? ReadyQueries.Get(ready).With(asked["set"]!.AsObject().ToDictionary(static p => p.Key, static p => QueryLiteral.Read(p.Value?.ToJsonString() ?? "null"), StringComparer.Ordinal))
        : HeapQuery.Parse(asked.ToJsonString());

    private static IEnumerable<string> Compare(JsonNode answer, HeapQueryResult result)
    {
        if (result.NotRead != 0)
        {
            yield return $"{result.NotRead} objects were not read";
        }

        if (result.Matched.Count != result.Types.Items.Sum(static t => t.Count))
        {
            yield return $"{result.Matched.Count} objects, but their types have {result.Types.Items.Sum(static t => t.Count)}";
        }

        string? among = answer["among"]?.GetValue<string>();
        if (among is null && result.Matched.Count != answer["count"]!.GetValue<long>())
        {
            yield return $"{result.Matched.Count} objects, not {answer["count"]}";
        }

        if (answer["groups"] is JsonArray groups)
        {
            foreach (string problem in Difference(groups.Select(static g => GroupLabel(g!)), result.Groups!.Items.Select(static g => $"{Row(g.Keys)} x{g.Objects.Count}{(g.Objects.Sum is { } sum ? $" sum {sum.Text}" : null)}"), ordered: false))
            {
                yield return problem;
            }

            yield break;
        }

        IEnumerable<HeapQueryObject> objects = result.Objects!.Items.Where(o => among is null || o.HeldBy!.Any(h => h.StartsWith(among, StringComparison.Ordinal)));
        foreach (string problem in Difference(answer["shown"]!.AsArray().Select(static r => Label(r!.AsArray())), objects.Select(static o => Row(o.Values)), answer["ordered"]!.GetValue<bool>()))
        {
            yield return problem;
        }

        if (answer["holders"] is JsonObject holders)
        {
            foreach (string problem in Difference(
                holders.Select(static h => $"{h.Key} x{h.Value}"),
                result.Holders!.Items.Where(h => among is null || h.Name.StartsWith(among, StringComparison.Ordinal)).Select(static h => $"{h.Name} x{h.Count}"),
                ordered: false))
            {
                yield return $"holders: {problem}";
            }
        }
    }

    private static IEnumerable<string> Difference(IEnumerable<string> expected, IEnumerable<string> actual, bool ordered)
    {
        const int Most = 5;
        string[] wanted = [.. expected];
        string[] got = [.. actual];
        if (ordered)
        {
            int at = Enumerable.Range(0, Math.Min(wanted.Length, got.Length)).FirstOrDefault(i => wanted[i] != got[i], -1);
            if (at >= 0)
            {
                yield return $"row {at} is {got[at]}, not {wanted[at]}";
            }
        }

        List<string> extra = [.. got];
        List<string> missing = [.. wanted.Where(w => !extra.Remove(w))];
        if (missing.Count > 0 || extra.Count > 0)
        {
            yield return $"{missing.Count} of {wanted.Length} missing: {string.Join(" | ", missing.Take(Most))}; {extra.Count} too many: {string.Join(" | ", extra.Take(Most))}";
        }
    }

    private static string GroupLabel(JsonNode group) =>
        $"{Label(group["keys"]!.AsArray())} x{group["count"]}{(group["sum"] is { } sum ? $" sum {sum}" : null)}";

    private static string Label(JsonArray values) => string.Join(", ", values.Select(static v => Text(
        v!["kind"]!.GetValue<string>(), v["text"]?.GetValue<string>(), v["member"]?.GetValue<string>(), v["type"]?.GetValue<string>())));

    private static string Row(IEnumerable<HeapQueryValue> values) => string.Join(", ", values.Select(static v => Text(AnalysisJsonContext.Wire(v.Kind), v.Text, v.Member, v.Type)));

    private static string Text(string kind, string? text, string? member, string? type) =>
        $"{kind}{(text is null ? null : $" \"{text}\"")}{(member is null ? null : $" {member}")}{(type is null ? null : $" of {type}")}";
}
