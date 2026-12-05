// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>
/// Command-line entry point, separated from <c>Program</c> so it can be tested in-process. Results go to standard
/// output and diagnostics to standard error. With JSON output, an error is also written to standard output as an
/// <see cref="ErrorReport"/>, so a program always gets JSON.
/// </summary>
internal sealed class CliApp
{
    /// <summary>Exit code when the command ran and its result is complete.</summary>
    public const int Success = 0;

    /// <summary>
    /// Exit code when the result is incomplete: a runtime in the dump could not be opened, a rule failed, or the
    /// analysis was cancelled.
    /// </summary>
    public const int Incomplete = 1;

    /// <summary>Exit code for invalid arguments, or a dump, DAC or output file that cannot be used.</summary>
    public const int UsageError = 2;

    /// <summary>Exit code when DumpMiner failed unexpectedly, which is a bug.</summary>
    public const int InternalError = 3;

    private const string Markdown = "markdown";
    private const string JsonFormat = "json";
    private const string Sarif = "sarif";

    private static readonly AnalysisJsonContext Json = new(new JsonSerializerOptions(AnalysisJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    private static readonly StringComparison PathComparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    private readonly TextWriter _output;
    private readonly TextWriter _error;
    private readonly CancellationToken _cancellationToken;
    private readonly AnalysisRunner _runner = AnalysisRunner.CreateDefault();

    private CliApp(TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        _output = output;
        _error = error;
        _cancellationToken = cancellationToken;
    }

    /// <summary>Runs the command line; <paramref name="cancellationToken"/> stops an analysis, which still writes its report.</summary>
    public static int Run(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default) =>
        new CliApp(output, error, cancellationToken).Run(args);

    private int Run(string[] args)
    {
        var dumpArgument = new Argument<FileInfo>("dump") { Description = "Path of the dump file." };
        var dacOption = new Option<FileInfo?>("--dac") { Description = "DAC library to use instead of searching for one." };
        var noVerifyOption = new Option<bool>("--no-verify-dac-signature")
        {
            Description = "Do not check the DAC signature on Windows (for dumps from a trusted source).",
        };
        var jsonOption = new Option<bool>("--json") { Description = "Write the result as JSON." };

        var info = new Command("info", "Show the operating system, architecture and .NET runtimes found in a dump.")
        {
            dumpArgument,
            dacOption,
            noVerifyOption,
            jsonOption,
        };
        info.SetAction(parse => Info(
            parse.GetRequiredValue(dumpArgument),
            OpenOptions(parse.GetValue(dacOption), parse.GetValue(noVerifyOption)),
            parse.GetValue(jsonOption)));

        var formatOption = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema), sarif for static-analysis tools.",
            DefaultValueFactory = _ => Markdown,
        };
        formatOption.AcceptOnlyFromAmong(Markdown, JsonFormat, Sarif);
        var outputOption = new Option<FileInfo?>("--output", "-o") { Description = "Write the report to this file instead of standard output." };
        var ruleOption = new Option<string[]>("--rule") { Description = "Run only this rule; repeat the option to run several. Default: all rules (see dumpminer rules)." };
        var maxCostOption = new Option<string>("--max-cost")
        {
            Description = "Skip rules that cost more: stacks runs only the rules that read thread stacks, heap runs all.",
            DefaultValueFactory = _ => "heap",
        };
        maxCostOption.AcceptOnlyFromAmong("stacks", "heap");
        var analyzeJsonOption = new Option<bool>("--json") { Description = "Same as --format json." };
        var analyze = new Command("analyze", "Analyse a dump: find problems, show the evidence, and say what was ruled out.")
        {
            dumpArgument,
            formatOption,
            analyzeJsonOption,
            outputOption,
            ruleOption,
            maxCostOption,
            dacOption,
            noVerifyOption,
        };
        analyze.SetAction(parse => Analyze(
            parse.GetRequiredValue(dumpArgument),
            parse.GetValue(analyzeJsonOption) ? JsonFormat : parse.GetRequiredValue(formatOption),
            parse.GetValue(outputOption),
            [.. (parse.GetValue(ruleOption) ?? []).Select(id => id.ToUpperInvariant())],
            parse.GetRequiredValue(maxCostOption) == "stacks" ? RuleCost.Stacks : RuleCost.Heap,
            OpenOptions(parse.GetValue(dacOption), parse.GetValue(noVerifyOption))));

        var rulesJsonOption = new Option<bool>("--json") { Description = "Write the rules as JSON." };
        var rules = new Command("rules", "List the analysis rules of this version.") { rulesJsonOption };
        rules.SetAction(parse => Rules(parse.GetValue(rulesJsonOption)));

        var schemaArgument = new Argument<string>("name")
        {
            Description = "Which schema to write.",
            DefaultValueFactory = _ => PublishedSchema.AnalysisReport.Name,
        };
        schemaArgument.AcceptOnlyFromAmong([.. PublishedSchema.All.Select(s => s.Name)]);
        var schema = new Command("schema", "Write the JSON Schema of one of DumpMiner's JSON outputs.") { schemaArgument };
        schema.SetAction(parse => Schema(parse.GetRequiredValue(schemaArgument)));

        var root = new RootCommand("DumpMiner: explained diagnoses from .NET memory dumps.") { analyze, info, rules, schema };
        ParseResult parsed = root.Parse(args);
        bool json = Given(parsed, jsonOption) || Given(parsed, analyzeJsonOption) || Given(parsed, rulesJsonOption)
            || parsed.GetResult(formatOption) is { Implicit: false } format && !format.Errors.Any() && parsed.GetValue(formatOption) is JsonFormat or Sarif;
        if (parsed.Errors.Count > 0)
        {
            return Fail(ErrorCode.InvalidArguments, string.Join(" ", parsed.Errors.SelectMany(e => e.Message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))), "Run the command with --help to see its usage.", json);
        }

        try
        {
            // DumpMiner's own Ctrl+C handling, in Program, lets a cancelled analysis finish writing its report.
            return parsed.Invoke(new InvocationConfiguration
            {
                Output = _output,
                Error = _error,
                EnableDefaultExceptionHandler = false,
                ProcessTerminationTimeout = null,
            });
        }
        catch (Exception ex)
        {
            _error.WriteLine(ex);
            return Fail(ErrorCode.InternalError, $"DumpMiner failed unexpectedly: {ex.GetType().Name}: {ex.Message}", "Please report it at https://github.com/dudikeleti/DumpMiner/issues.", json, InternalError);
        }
    }

    private static bool Given(ParseResult parsed, Option<bool> option) => parsed.GetResult(option) is { Implicit: false } && parsed.GetValue(option);

    private static DumpOpenOptions OpenOptions(FileInfo? dac, bool noVerify) => new() { DacPath = dac?.FullName, VerifyDacSignature = !noVerify };

    private int Info(FileInfo dump, DumpOpenOptions options, bool json)
    {
        if (CheckInputs(dump, options, json) is { } failed)
        {
            return failed;
        }

        DumpSummary summary;
        try
        {
            summary = DumpInspector.Summarize(dump.FullName, options, _cancellationToken);
        }
        catch (Exception ex) when (IsUnreadableDump(ex))
        {
            return Fail(ErrorCode.DumpUnreadable, $"Cannot read {dump.FullName}: {ex.Message}", null, json);
        }
        catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
        {
            return Fail(ErrorCode.Cancelled, "Cancelled while the dump was being opened.", null, json, Incomplete);
        }

        if (json)
        {
            _output.WriteLine(JsonSerializer.Serialize(DumpInfo.Create(summary), Json.DumpInfo));
        }
        else
        {
            WriteText(summary);
        }

        return summary.Runtimes.Any(r => r.Error is not null) ? Incomplete : Success;
    }

    private int Analyze(FileInfo dump, string format, FileInfo? output, string[] ruleIds, RuleCost maxCost, DumpOpenOptions options)
    {
        bool json = format is JsonFormat or Sarif;
        HashSet<string> known = [.. _runner.Rules.Select(r => r.Id)];
        if (ruleIds.FirstOrDefault(id => !known.Contains(id)) is { } unknown)
        {
            return Fail(ErrorCode.UnknownRule, $"There is no rule {unknown}.", "Run dumpminer rules to list the rules.", json);
        }

        if (CheckInputs(dump, options, json) is { } failed)
        {
            return failed;
        }

        if (output is not null && (string.Equals(output.FullName, dump.FullName, PathComparison) || string.Equals(output.FullName, options.DacPath, PathComparison)))
        {
            return Fail(ErrorCode.OutputNotWritable, $"Refusing to overwrite {output.FullName}: it is an input of the analysis.", "Choose another --output file.", json);
        }

        var analysis = new AnalysisOptions
        {
            Dump = options,
            RuleIds = ruleIds.Length == 0 ? null : ruleIds.ToHashSet(StringComparer.Ordinal),
            MaxCost = maxCost,
        };
        AnalysisReport? report = null;
        try
        {
            foreach (AnalysisUpdate update in _runner.Run(dump.FullName, analysis, _cancellationToken))
            {
                switch (update.Value)
                {
                    case RuleCompleted { Error: { } error } completed:
                        _error.WriteLine($"Rule {completed.Run.RuleId} failed: {error}");
                        break;
                    case AnalysisCompleted completed:
                        report = completed.Report;
                        break;
                }
            }
        }
        catch (Exception ex) when (IsUnreadableDump(ex))
        {
            return Fail(ErrorCode.DumpUnreadable, $"Cannot read {dump.FullName}: {ex.Message}", null, json);
        }
        catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
        {
            return Fail(ErrorCode.Cancelled, "Cancelled while the dump was being opened.", null, json, Incomplete);
        }

        if (report is null)
        {
            throw new InvalidOperationException("The analysis ended without a report.");
        }

        string text = format switch
        {
            JsonFormat => JsonSerializer.Serialize(report, Json.AnalysisReport),
            Sarif => ToSarif(report),
            _ => ToMarkdown(report),
        };
        if (output is null)
        {
            _output.WriteLine(text);
        }
        else
        {
            if (WriteFile(output, text) is { } failure)
            {
                return Fail(ErrorCode.OutputNotWritable, $"Cannot write {output.FullName}: {failure}", null, json);
            }

            _error.WriteLine($"{report.Verdict.Text} Report written to {output.FullName}.");
        }

        return report.Status == AnalysisStatus.Complete ? Success : Incomplete;
    }

    // Written beside the target and moved over it, so a link at the output path is replaced, never the file it
    // points to, which could be the dump itself.
    private static string? WriteFile(FileInfo output, string text)
    {
        string temporary = Path.Combine(output.DirectoryName ?? ".", $".{output.Name}.{Path.GetRandomFileName()}");
        try
        {
            File.WriteAllText(temporary, text + Environment.NewLine);
            File.Move(temporary, output.FullName, overwrite: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                // The move failed and so did the cleanup; the first error is the one to report.
            }

            return ex.Message;
        }
    }

    private string ToSarif(AnalysisReport report)
    {
        using var buffer = new MemoryStream();
        SarifReportWriter.Write(report, _runner.Rules, buffer);
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static string ToMarkdown(AnalysisReport report)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        MarkdownReportWriter.Write(report, writer);
        return writer.ToString().TrimEnd();
    }

    private int Rules(bool json)
    {
        if (json)
        {
            _output.WriteLine(JsonSerializer.Serialize(RuleCatalog.Create(_runner.Rules), Json.RuleCatalog));
            return Success;
        }

        foreach (RuleDescriptor rule in _runner.Rules)
        {
            _output.WriteLine($"{rule.Id}  {rule.Title} ({rule.Problem}, cost: {rule.Cost.ToString().ToLowerInvariant()})");
            _output.WriteLine($"        {rule.HelpUri}");
        }

        return Success;
    }

    private int Schema(string name)
    {
        using var reader = new StreamReader(PublishedSchema.All.Single(s => s.Name == name).Open());
        _output.Write(reader.ReadToEnd());
        return Success;
    }

    private int? CheckInputs(FileInfo dump, DumpOpenOptions options, bool json) =>
        !dump.Exists ? Fail(ErrorCode.DumpNotFound, $"Dump not found: {dump.FullName}", null, json)
        : options.DacPath is { } dac && !File.Exists(dac) ? Fail(ErrorCode.DacNotFound, $"DAC not found: {dac}", null, json)
        : null;

    private static bool IsUnreadableDump(Exception ex) =>
        ex is InvalidDataException or IOException or NotSupportedException or UnauthorizedAccessException or BadImageFormatException;

    private int Fail(ErrorCode code, string message, string? hint, bool json, int exitCode = UsageError)
    {
        _error.WriteLine(hint is null ? message : $"{message} {hint}");
        if (json)
        {
            _output.WriteLine(JsonSerializer.Serialize(ErrorReport.Create(code, message, hint), Json.ErrorReport));
        }

        return exitCode;
    }

    private void WriteText(DumpSummary summary)
    {
        var c = CultureInfo.InvariantCulture;
        _output.WriteLine(string.Create(c, $"Dump:          {summary.Path}"));
        _output.WriteLine(string.Create(c, $"OS:            {summary.OS}"));
        _output.WriteLine(string.Create(c, $"Architecture:  {summary.Architecture}"));
        if (summary.Runtimes.Count == 0)
        {
            _output.WriteLine("Runtimes:      none (no .NET runtime found in this dump)");
            return;
        }

        foreach (var runtime in summary.Runtimes)
        {
            _output.WriteLine();
            _output.WriteLine(string.Create(c, $"Runtime:       {runtime.Kind} {runtime.Version ?? "(version unknown)"}"));
            _output.WriteLine(string.Create(c, $"Module:        {runtime.RuntimeModulePath}"));
            _output.WriteLine(string.Create(c, $"DAC:           {DescribeDac(runtime.Dac)}"));
            if (runtime.Error is not null)
            {
                _output.WriteLine(string.Create(c, $"Error:         {runtime.Error}"));
                foreach (string note in runtime.DacNotes)
                {
                    _output.WriteLine(string.Create(c, $"               {note}"));
                }

                continue;
            }

            _output.WriteLine(string.Create(c, $"Threads:       {runtime.Threads}"));
            _output.WriteLine(string.Create(c, $"Managed heap:  {runtime.ManagedHeapBytes:N0} bytes ({(runtime.IsServerGC == true ? "server" : "workstation")} GC)"));
        }
    }

    private static string DescribeDac(DacCandidate? dac) => dac switch
    {
        null => "not found",
        { Source: DacSource.ClrMD } => "located by ClrMD",
        { Source: DacSource.UserSpecified } => $"{dac.Path} (given by the user, not verified)",
        _ => $"{dac.Path} (same runtime build, verified)",
    };
}
