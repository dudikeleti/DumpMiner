// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>
/// The <c>query</c> command, which finds the objects of a dump's heap by the values of their fields, or counts them by
/// those values; <c>queries</c>, which lists the queries that come with DumpMiner; and <c>fields</c>, which lists what a
/// query can read of a type's objects.
/// </summary>
internal sealed partial class CliApp
{
    private const string QueriesHint = "dumpminer queries lists the ready-made queries, the operators and the computed values; dumpminer fields lists the fields of a type.";

    private FormattedCommand CreateQuery(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var ready = new Option<string>("--ready") { Description = "A query that comes with DumpMiner, by name, as dumpminer queries lists them.", HelpName = "name" };
        ready.AcceptOnlyFromAmong([.. ReadyQueries.All.Select(static q => q.Name)]);
        var set = new Option<string[]>("--set") { Description = "A parameter of the ready-made query, as name=value. Repeat for more.", HelpName = "name=value" };
        var file = new Option<FileInfo>("--file") { Description = "A file with a query in JSON (schema: dumpminer schema heap-query), as --save-query writes it." };
        var type = new Option<string>("--type") { Description = "The full name of the type whose objects to look at, as the types command lists it. Without it, the objects of every type." };
        var derived = new Option<bool>("--derived") { Description = "Look at the objects of the types that derive from --type, or implement it, too." };
        var where = new Option<string[]>("--where")
        {
            Description = "What an object must match: a field, an operator and a value, as \"Status = Paid\", \"Customer.Name contains van\" or \"count() >= 1000\". A field goes through structs and referenced objects by dots. Repeat for more; an object must match all.",
            HelpName = "condition",
        };
        var ignoreCase = new Option<bool>("--ignore-case") { Description = "Compare text without regard to upper and lower case." };
        var groupBy = new Option<string[]>("--group-by") { Description = $"Count the objects by this field instead of listing them. Repeat to count by a combination, of at most {HeapQuery.MaxGroupBy}.", HelpName = "field" };
        var minCount = new Option<long?>("--min-count") { Description = "With --group-by, list only values that at least this many objects share." };
        var sum = new Option<string>("--sum") { Description = "A number to add up over the objects that match, and over each group.", HelpName = "field" };
        var orderBy = new Option<string>("--order-by") { Description = "What to order by, largest first: a field, size() by default; with --group-by, count (the default), bytes or sum.", HelpName = "field" };
        var ascending = new Option<bool>("--ascending") { Description = "Smallest first." };
        var show = new Option<string[]>("--show") { Description = "A field to show of each object listed. Repeat for more.", HelpName = "field" };
        var holders = new Option<bool>("--holders") { Description = "Show the fields and roots that hold the objects, directly or through collections. Takes longer: it needs who references whom." };
        var liveness = LivenessOption("look at");
        var generation = GenerationOption("look at");
        var maxLength = NonNegative("--max-length", "Show at most this many characters of each text; 0 shows all.", HeapQueryOptions.DefaultMaxTextLength);
        var saveQuery = new Option<FileInfo>("--save-query") { Description = "Also write the query, as JSON for --file, to this file." };
        var format = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema heap-query-report).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Write the report to this file instead of standard output." };
        var top = NonNegative("--top", "List at most this many objects or groups; 0 lists all.", HeapQueryOptions.DefaultTop);
        var skip = NonNegative("--skip", "Leave out this many of the first objects or groups.", 0);

        Option[] parts = [type, derived, where, ignoreCase, groupBy, minCount, sum, orderBy, ascending, show, holders, liveness, generation];
        var command = new Command("query", "Find the objects of a dump's heap by the values of their fields, or count them by those values: a query that comes with DumpMiner (--ready), one in a file (--file), or one written here (--type, --where, --group-by). It lists what matches and judges nothing.")
        {
            dump,
            ready,
            set,
            file,
        };
        foreach (Option option in (Option[])[.. parts, maxLength, saveQuery, format, json, output, top, skip, .. dumpOptions])
        {
            command.Options.Add(option);
        }

        command.Validators.Add(result =>
        {
            bool isReady = result.GetResult(ready) is not null;
            bool isFile = result.GetResult(file) is not null;
            string[] written = [.. parts.Where(p => result.GetResult(p) is { Implicit: false }).Select(static p => p.Name)];
            if (isReady && isFile)
            {
                result.AddError("Give a ready-made query with --ready or one in a file with --file, not both.");
            }
            else if ((isReady || isFile) && written.Length > 0)
            {
                result.AddError($"{string.Join(", ", written)} {(written.Length == 1 ? "writes" : "write")} a query here, and {(isReady ? "--ready" : "--file")} gives another. {(isReady ? "Change a ready-made query with --set." : "Change the file.")}");
            }

            if (result.GetResult(set) is not null && !isReady)
            {
                result.AddError("--set changes a ready-made query: name one with --ready.");
            }

            if (!isReady && !isFile && written.Length == 0)
            {
                result.AddError("Ask something: --ready with the name of a ready-made query, --file with a query in JSON, or --type with --where or --group-by.");
            }
        });
        command.SetAction(parse =>
        {
            bool asJson = parse.GetValue(json) || parse.GetRequiredValue(format) == JsonFormat;
            HeapQuery query;
            try
            {
                query = QueryOf(parse);
            }
            catch (ArgumentException ex)
            {
                return Fail(ErrorCode.InvalidArguments, ex.Message, QueriesHint, asJson);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Fail(ErrorCode.InvalidArguments, $"Cannot read the query in {parse.GetValue(file)!.FullName}: {ex.Message}", null, asJson);
            }

            if (parse.GetValue(saveQuery) is { } saved)
            {
                if (IsInput(saved, parse.GetRequiredValue(dump), openOptions(parse)))
                {
                    return Fail(ErrorCode.OutputNotWritable, $"Refusing to overwrite {saved.FullName}: it is an input.", "Choose another --save-query file.", asJson);
                }

                if (Save(saved, query.ToFile(), asJson) is { } notWritten)
                {
                    return notWritten;
                }
            }

            var options = new HeapQueryOptions { Top = parse.GetValue(top), Skip = parse.GetValue(skip), MaxTextLength = parse.GetValue(maxLength) };
            return ReadDump(
                parse.GetRequiredValue(dump),
                asJson,
                parse.GetValue(output),
                openOptions(parse),
                session => HeapQueryReport.Read(session, query, options, _cancellationToken),
                Json.HeapQueryReport,
                MarkdownHeapQueryWriter.Write,
                report => report.Status);
        });
        return new FormattedCommand(command, json, format);

        HeapQuery QueryOf(ParseResult parse)
        {
            if (parse.GetValue(ready) is { } name)
            {
                ReadyQuery chosen = ReadyQueries.Get(name);
                Dictionary<string, QueryLiteral> values = new(StringComparer.Ordinal);
                foreach (string pair in parse.GetValue(set) ?? [])
                {
                    int equals = pair.IndexOf('=', StringComparison.Ordinal);
                    if (equals <= 0)
                    {
                        throw new ArgumentException($"--set {pair} is not a name and a value, as items=5000.");
                    }

                    values[pair[..equals]] = chosen.Read(pair[..equals], pair[(equals + 1)..]);
                }

                return chosen.With(values);
            }

            if (parse.GetValue(file) is { } saved)
            {
                return HeapQuery.Parse(File.ReadAllText(saved.FullName));
            }

            bool anyCase = parse.GetValue(ignoreCase);
            var query = new HeapQuery
            {
                From = new HeapQuerySource
                {
                    Type = parse.GetValue(type),
                    Derived = parse.GetValue(derived),
                    Liveness = LivenessValues[parse.GetRequiredValue(liveness)],
                    Generation = parse.GetValue(generation) is { } part ? GenerationValues[part] : null,
                },
                Where = parse.GetValue(where) is { Length: > 0 } conditions ? [.. conditions.Select(c => HeapQueryCondition.Read(c, anyCase))] : null,
                GroupBy = parse.GetValue(groupBy) is { Length: > 0 } keys ? keys : null,
                MinCount = parse.GetValue(minCount),
                Sum = parse.GetValue(sum),
                OrderBy = parse.GetValue(orderBy),
                Descending = parse.GetValue(ascending) ? false : null,
                Show = parse.GetValue(show) is { Length: > 0 } shown ? shown : null,
                Holders = parse.GetValue(holders),
            };
            HeapQuery.Validate(query);
            return query;
        }
    }

    private FormattedCommand CreateFields(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var type = new Option<string>("--type") { Description = "The full name of the type, as the types command lists it.", Required = true };
        var exact = new Option<bool>("--exact") { Description = "Leave out the fields that only types that derive from it have." };
        var path = new Option<string>("--path") { Description = "A field that references objects, as Customer or Customer.Address, to list the fields of those objects.", HelpName = "field" };
        var format = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema field-list-report).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Write the report to this file instead of standard output." };
        var command = new Command("fields", "List the fields of a type's objects by the names dumpminer query takes, with what each holds: also those of structs they hold, and with --path those of objects they reference.") { dump };
        foreach (Option option in (Option[])[type, exact, path, format, json, output, .. dumpOptions])
        {
            command.Options.Add(option);
        }

        command.SetAction(parse =>
        {
            var options = new FieldListOptions { Type = parse.GetRequiredValue(type), Derived = !parse.GetValue(exact), Path = parse.GetValue(path) };
            return ReadDump(
                parse.GetRequiredValue(dump),
                parse.GetValue(json) || parse.GetRequiredValue(format) == JsonFormat,
                parse.GetValue(output),
                openOptions(parse),
                session => FieldListReport.Read(session, options, _cancellationToken),
                Json.FieldListReport,
                MarkdownFieldListWriter.Write,
                report => report.Status);
        });
        return new FormattedCommand(command, json, format);
    }

    private Command CreateQueries(Option<bool> json)
    {
        var command = new Command("queries", "List the heap queries that come with DumpMiner, with what can be changed in each, and the operators and computed values a query can use.") { json };
        command.SetAction(parse => Queries(parse.GetValue(json)));
        return command;
    }

    private int Queries(bool json)
    {
        QueryCatalog catalog = QueryCatalog.Create();
        if (json)
        {
            _output.WriteLine(JsonSerializer.Serialize(catalog, Json.QueryCatalog));
            return Success;
        }

        foreach (ReadyQuery query in catalog.Queries)
        {
            _output.WriteLine(query.Name);
            _output.WriteLine($"    {query.Description}");
            foreach (QueryParameter parameter in query.Parameters)
            {
                _output.WriteLine($"    --set {parameter.Name}={(parameter.Default is { } value ? value.Kind == JsonValueKind.String ? value.Text : value : $"<{parameter.Name}>")}{(parameter.Required ? " (required)" : string.Empty)}: {parameter.Description}");
            }

            _output.WriteLine();
        }

        _output.WriteLine("Computed values, of an object or, after a field and a dot, of the object it references:");
        foreach (ComputedValueInfo computed in catalog.ComputedValues)
        {
            _output.WriteLine($"    {computed.Name}: {computed.Description}");
        }

        _output.WriteLine();
        _output.WriteLine($"Operators: =, !=, <, <=, >, >= and {string.Join(", ", catalog.Operators.Select(static o => AnalysisJsonContext.Wire(o.Operator)))}.");
        return Success;
    }
}
