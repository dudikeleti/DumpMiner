// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// Every query a scenario asked of its own objects while it ran, asked again of its dump: each answer must be the one
/// the living process gave, object by object and value by value.
/// </summary>
public sealed class HeapQueryTests
{
    private const string Queries = "queries";

    public static TheoryData<string> Cases =>
        [.. CorpusCase.Ids().Select(static row => row.Data).Where(static id => id == CorpusCase.NoCorpus || CorpusCase.Load(id).Facts.ContainsKey(Queries))];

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
                HeapQuery query = HeapQuery.Parse(question["query"]!.ToJsonString());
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
