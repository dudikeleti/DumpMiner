// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>
/// Runs <c>query</c>, <c>fields</c> and <c>queries</c>. The answers themselves are checked in the corpus tests, against
/// what the program that wrote the dump knew of its objects, and here against SOS.
/// </summary>
public sealed class QueryCommandTests
{
    private const string Orders = "stored-orders.net11.0";
    private const string Held = "held-objects.net11.0";
    private const string Shapes = "collection-shapes.net11.0";
    private const string Order = "DumpMiner.Corpus.Scenarios.Marketplace.Order";

    [Theory]
    [InlineData("Ask something: --ready with the name of a ready-made query, --file with a query in JSON, or --type with --where or --group-by.")]
    [InlineData("Give a ready-made query with --ready or one in a file with --file, not both.", "--ready", "biggest-collections", "--file", "q.json")]
    [InlineData("--type, --where write a query here, and --ready gives another. Change a ready-made query with --set.", "--ready", "biggest-collections", "--type", "A", "--where", "B = 1")]
    [InlineData("--holders writes a query here, and --file gives another. Change the file.", "--file", "q.json", "--holders")]
    [InlineData("--set changes a ready-made query: name one with --ready.", "--type", "A", "--set", "items=1")]
    [InlineData("--set items is not a name and a value, as items=5000.", "--ready", "biggest-collections", "--set", "items")]
    [InlineData("biggest-collections has no parameter size. It has items.", "--ready", "biggest-collections", "--set", "size=1")]
    [InlineData("items of biggest-collections must be a whole number of 1 or more, not \"many\".", "--ready", "biggest-collections", "--set", "items=many")]
    [InlineData("objects-by-field needs type, field, value.", "--ready", "objects-by-field")]
    [InlineData("minCount needs groupBy", "--type", "A", "--min-count", "2")]
    public void A_question_that_is_not_one_is_refused_before_the_dump_is_read(string message, params string[] args)
    {
        var (exitCode, output, _) = Run(["query", "missing.dmp", "--json", .. args]);

        ErrorDetail error = JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error;
        Assert.Equal((CliApp.UsageError, ErrorCode.InvalidArguments), (exitCode, error.Code));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_that_holds_no_query_is_refused_and_a_query_is_never_written_over_the_dump()
    {
        string folder = Directory.CreateTempSubdirectory("dumpminer-query-").FullName;
        try
        {
            string file = Path.Combine(folder, "q.json");
            string dump = Path.Combine(folder, "app.dmp");
            File.WriteAllText(dump, "not a dump");

            Assert.StartsWith($"Cannot read the query in {file}:", Refused("--file", file), StringComparison.Ordinal);
            File.WriteAllText(file, """{"from":{"type":"A"},"having":2}""");
            Assert.Contains("having", Refused("--file", file), StringComparison.Ordinal);
            Assert.StartsWith($"Refusing to overwrite {dump}: it is an input.", Refused("--type", "A", "--save-query", dump), StringComparison.Ordinal);
            Assert.Equal("not a dump", File.ReadAllText(dump));

            string Refused(params string[] args)
            {
                var (exitCode, output, _) = Run(["query", dump, "--json", .. args]);
                Assert.Equal(CliApp.UsageError, exitCode);
                return JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error.Message;
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_query_written_with_options_saved_and_read_from_the_file_gets_the_same_answer()
    {
        string dump = CorpusDump(Orders);
        string file = Path.GetTempFileName();
        try
        {
            HeapQueryReport written = Query(
                dump, "--type", Order, "--derived", "--where", "Status = Paid", "--where", "TenantId contains OU", "--ignore-case", "--group-by", "TenantId", "--group-by", "Gift", "--min-count", "2",
                "--sum", "Units", "--order-by", "sum", "--ascending", "--holders", "--generation", "gen2", "--save-query", file);
            HeapQueryReport saved = Query(dump, "--file", file);

            Assert.Equal(AnalysisStatus.Complete, written.Status);
            Assert.InRange(written.Result!.Groups!.Items.Count, 2, 50);
            Assert.NotEmpty(written.Result.Holders!.Items);
            Assert.Equal(Answer(written), Answer(saved));
            Assert.Contains("\"$schema\"", File.ReadAllText(file), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(file);
        }

        static string Answer(HeapQueryReport report) => JsonSerializer.Serialize(report with { Timing = new HeapQueryTiming(0) }, AnalysisJsonContext.Default.HeapQueryReport);
    }

    [Fact]
    public void Top_and_skip_select_a_page_of_the_objects_and_of_the_groups()
    {
        string dump = CorpusDump(Orders);
        string[] objects = ["--type", Order, "--order-by", "Id", "--show", "Id"];
        string[] groups = ["--type", Order, "--group-by", "TenantId"];
        HeapQueryObjects all = Query([dump, .. objects, "--top", "0"]).Result!.Objects!;
        HeapQueryObjects page = Query([dump, .. objects, "--top", "3", "--skip", "2"]).Result!.Objects!;
        HeapQueryGroups allGroups = Query([dump, .. groups, "--top", "0"]).Result!.Groups!;
        HeapQueryGroups groupPage = Query([dump, .. groups, "--top", "3", "--skip", "2"]).Result!.Groups!;

        Assert.Equal((all.Total, 2, true), (page.Total, page.Skip, page.Truncated));
        Assert.Equal(all.Items.Skip(2).Take(3).Select(static o => (o.Address, o.Values[0])), page.Items.Select(static o => (o.Address, o.Values[0])));
        Assert.Equal((allGroups.Total, 2, true), (groupPage.Total, groupPage.Skip, groupPage.Truncated));
        Assert.Equal(allGroups.Items.Skip(2).Take(3).Select(static g => (g.Example, g.Keys[0], g.Objects)), groupPage.Items.Select(static g => (g.Example, g.Keys[0], g.Objects)));
    }

    [Theory]
    [InlineData(Orders, "objects-by-field", "type=" + Order, "field=Status", "value=Paid")]
    [InlineData(Orders, "group-by-field", "type=" + Order, "field=Buyer.Country")]
    [InlineData(Orders, "repeated-keys", "type=" + Order, "key=TenantId")]
    [InlineData(Shapes, "biggest-collections", "items=100")]
    [InlineData(Shapes, "nearly-empty-collections", "capacity=100")]
    [InlineData(Held, "disposed-objects")]
    [InlineData(Held, "event-subscribers", "subscribers=2")]
    [InlineData(Orders, "text-in-strings", "text=south")]
    public void Every_ready_made_query_finds_something_and_names_itself(string corpusCase, string name, params string[] set)
    {
        string dump = CorpusDump(corpusCase);
        string[] args = ["--ready", name, .. set.SelectMany(static s => (string[])["--set", s])];

        HeapQueryReport report = Query([dump, .. args]);

        Assert.Equal((AnalysisStatus.Complete, name), (report.Status, report.Query.Name));
        Assert.NotEqual(0, report.Result!.Matched.Count);
        var (exitCode, markdown, error) = Run(["query", dump, .. args]);
        Assert.True(exitCode == CliApp.Success, error);
        Assert.Contains("- Asked: live objects", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("has a field Stat.", "--where", "Stat = Paid")]
    [InlineData("Status has no member Payed.", "--where", "Status = Payed")]
    [InlineData("Units", "--where", "Units = many")]
    [InlineData("Total", "--group-by", "Total")]
    public void A_name_or_value_the_objects_do_not_have_is_refused_with_those_they_have(string message, params string[] args)
    {
        var (exitCode, output, _) = Run(["query", CorpusDump(Orders), "--json", "--type", Order, .. args]);

        ErrorDetail error = JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error;
        Assert.Equal((CliApp.UsageError, ErrorCode.InvalidArguments), (exitCode, error.Code));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_type_that_no_object_is_of_gets_an_empty_answer_and_the_types_that_resemble_it()
    {
        string dump = CorpusDump(Orders);
        HeapQueryResult cutShort = Query(dump, "--type", "Order").Result!;
        HeapQueryResult unknown = Query(dump, "--type", "No.Such.Thing", "--where", "Status = Paid").Result!;
        FieldListReport fields = Read(AnalysisJsonContext.Default.FieldListReport, "fields", dump, "--type", "marketplace.order");

        Assert.Equal((0L, 0L), (cutShort.Examined, cutShort.Matched.Count));
        Assert.Contains(Order, cutShort.SimilarTypes!);
        Assert.Null(unknown.SimilarTypes);
        Assert.Empty(fields.Types!);
        Assert.Contains(Order, fields.SimilarTypes!);
    }

    [Fact]
    public void Fields_lists_what_a_query_takes_and_a_path_the_fields_behind_it()
    {
        string dump = CorpusDump(Orders);
        FieldListReport derived = Read(AnalysisJsonContext.Default.FieldListReport, "fields", dump, "--type", Order);
        FieldListReport exact = Read(AnalysisJsonContext.Default.FieldListReport, "fields", dump, "--type", Order, "--exact");
        FieldListReport buyer = Read(AnalysisJsonContext.Default.FieldListReport, "fields", dump, "--type", Order, "--path", "Buyer");

        Assert.Equal([Order], exact.Types);
        Assert.True(derived.Types!.Count > 1);
        Assert.True(derived.Fields!.Count > exact.Fields!.Count);
        Assert.Contains("Paid", Assert.Single(exact.Fields, static f => f.Name == "Status").Members!);
        Assert.All(buyer.Fields!, static f => Assert.StartsWith("Buyer.", f.Name, StringComparison.Ordinal));
        foreach (QueryField field in buyer.Fields!)
        {
            Assert.NotEqual(0, Query(dump, "--type", Order, "--show", field.Name, "--top", "1").Result!.Matched.Count);
        }
    }

    [Fact]
    public void Queries_lists_every_ready_made_query_with_its_parameters_and_what_a_query_can_use()
    {
        var (exitCode, text, _) = Run("queries");
        QueryCatalog catalog = Read(AnalysisJsonContext.Default.QueryCatalog, "queries");

        Assert.Equal(CliApp.Success, exitCode);
        Assert.Equal(ReadyQueries.All.Select(static q => q.Name), catalog.Queries.Select(static q => q.Name));
        Assert.All(catalog.Queries, q => Assert.Contains($"{q.Name}{Environment.NewLine}    {q.Description}", text, StringComparison.Ordinal));
        Assert.All(catalog.Queries.SelectMany(static q => q.Parameters), p => Assert.Contains($"--set {p.Name}=", text, StringComparison.Ordinal));
        Assert.All(catalog.ComputedValues, c => Assert.Contains($"    {c.Name}: {c.Description}", text, StringComparison.Ordinal));
        Assert.All(catalog.Operators, o => Assert.Contains(HeapQueryCondition.Read($"A {AnalysisJsonContext.Wire(o.Operator)} 0x10", ignoreCase: false).Field, text, StringComparison.Ordinal));
    }

    private static HeapQueryReport Query(params string[] args) => Read(AnalysisJsonContext.Default.HeapQueryReport, ["query", .. args]);

    private static T Read<T>(JsonTypeInfo<T> type, params string[] args)
    {
        var (exitCode, json, error) = Run([.. args, "--json"]);
        Assert.True(exitCode == CliApp.Success, error + json);
        return JsonSerializer.Deserialize(json, type)!;
    }
}
