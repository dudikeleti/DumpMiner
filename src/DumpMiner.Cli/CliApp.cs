// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using DumpMiner.Reporting;
using DumpMiner.Symbols;

namespace DumpMiner.Cli;

/// <summary>
/// Command-line entry point, separated from <c>Program</c> so it can be tested in-process. Results go to standard
/// output and diagnostics to standard error. With JSON output, an error is also written to standard output as an
/// <see cref="ErrorReport"/>, so a program always gets JSON.
/// </summary>
internal sealed partial class CliApp
{
    /// <summary>Exit code when the command ran and its result is complete.</summary>
    public const int Success = 0;

    /// <summary>
    /// Exit code when the result is incomplete: a runtime in the dump could not be opened, a rule failed, a module
    /// could not be extracted complete, or the command was cancelled.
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
    private readonly Func<string, string?> _environment;
    private readonly AnalysisRunner _runner = AnalysisRunner.CreateDefault();

    private CliApp(TextWriter output, TextWriter error, Func<string, string?> environment, CancellationToken cancellationToken)
    {
        _output = output;
        _error = error;
        _environment = environment;
        _cancellationToken = cancellationToken;
    }

    /// <summary>Runs the command line; <paramref name="cancellationToken"/> stops an analysis, which still writes its report.</summary>
    public static int Run(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default) =>
        Run(args, output, error, Environment.GetEnvironmentVariable, cancellationToken);

    /// <summary>Runs the command line with the environment variables that <paramref name="environment"/> reads.</summary>
    public static int Run(string[] args, TextWriter output, TextWriter error, Func<string, string?> environment, CancellationToken cancellationToken) =>
        new CliApp(output, error, environment, cancellationToken).Run(args);

    private int Run(string[] args)
    {
        var dumpArgument = new Argument<FileInfo>("dump") { Description = "Path of the dump file." };
        var dacOption = new Option<FileInfo?>("--dac") { Description = "DAC library to use instead of searching for one." };
        var noVerifyOption = new Option<bool>("--no-verify-dac-signature")
        {
            Description = "Do not check the DAC signature on Windows (for dumps from a trusted source).",
        };
        var symbolServerOption = new Option<Uri[]>("--symbol-server")
        {
            Description = $"Symbol server to download DACs and missing module images from; repeat for several. Default: {SymbolStoreOptions.MicrosoftSymbolServer}",
            CustomParser = ParseServers,
        };
        var symbolCacheOption = new Option<DirectoryInfo?>("--symbol-cache")
        {
            Description = $"Directory for downloaded symbol files. Default: {SymbolStoreOptions.DefaultCacheDirectory()}",
        };
        var offlineOption = new Option<bool>("--offline") { Description = "Use only this machine and the symbol cache; never access the network." };
        var jsonOption = new Option<bool>("--json") { Description = "Write the result as JSON." };

        var info = new Command("info", "Show the operating system, architecture and .NET runtimes found in a dump.")
        {
            dumpArgument,
            dacOption,
            noVerifyOption,
            symbolServerOption,
            symbolCacheOption,
            offlineOption,
            jsonOption,
        };
        info.SetAction(parse => Info(
            parse.GetRequiredValue(dumpArgument),
            OpenOptions(parse),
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
            symbolServerOption,
            symbolCacheOption,
            offlineOption,
        };
        analyze.SetAction(parse => Analyze(
            parse.GetRequiredValue(dumpArgument),
            parse.GetValue(analyzeJsonOption) ? JsonFormat : parse.GetRequiredValue(formatOption),
            parse.GetValue(outputOption),
            [.. (parse.GetValue(ruleOption) ?? []).Select(id => id.ToUpperInvariant())],
            parse.GetRequiredValue(maxCostOption) == "stacks" ? RuleCost.Stacks : RuleCost.Heap,
            OpenOptions(parse)));

        var extractOption = new Option<DirectoryInfo?>("--extract") { Description = "Write the modules as files into this new or empty folder." };
        var nameOption = new Option<string[]>("--name") { Description = "Only modules whose file name contains this text; repeat the option for several." };
        var modules = new Command("modules", "List the PE modules in a dump, and write them back as files with --extract.")
        {
            dumpArgument,
            extractOption,
            nameOption,
            dacOption,
            noVerifyOption,
            symbolServerOption,
            symbolCacheOption,
            offlineOption,
            jsonOption,
        };
        modules.SetAction(parse => Modules(
            parse.GetRequiredValue(dumpArgument),
            OpenOptions(parse),
            parse.GetValue(extractOption),
            parse.GetValue(nameOption) ?? [],
            parse.GetValue(jsonOption)));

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

        DumpOpenOptions OpenOptions(ParseResult parse)
        {
            var symbols = new SymbolStoreOptions { CacheDirectory = parse.GetValue(symbolCacheOption)?.FullName, Offline = parse.GetValue(offlineOption) };
            return new DumpOpenOptions
            {
                DacPath = parse.GetValue(dacOption)?.FullName,
                VerifyDacSignature = !parse.GetValue(noVerifyOption),
                Symbols = parse.GetValue(symbolServerOption) is { Length: > 0 } servers ? symbols with { Servers = servers } : symbols,
            };
        }

        ExplainCommand explain = CreateExplain([dacOption, noVerifyOption, symbolServerOption, symbolCacheOption, offlineOption], OpenOptions);

        var root = new RootCommand("DumpMiner: explained diagnoses from .NET memory dumps.") { analyze, explain.Command, info, modules, rules, schema };
        ParseResult parsed = root.Parse(args);
        bool json = Given(parsed, jsonOption) || Given(parsed, analyzeJsonOption) || Given(parsed, rulesJsonOption) || Given(parsed, explain.Json)
            || GivenMachineFormat(parsed, formatOption) || GivenMachineFormat(parsed, explain.Format);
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

    private static bool GivenMachineFormat(ParseResult parsed, Option<string> format) =>
        parsed.GetResult(format) is { Implicit: false } result && !result.Errors.Any() && parsed.GetValue(format) is JsonFormat or Sarif;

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
        catch (Exception ex) when (IsOpenFailure(ex))
        {
            return OpenFailed(dump, ex, json);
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
        if (!TryAnalyze(dump, analysis, json, out AnalysisReport? report, out int notAnalyzed))
        {
            return notAnalyzed;
        }

        string text = format switch
        {
            JsonFormat => JsonSerializer.Serialize(report, Json.AnalysisReport),
            Sarif => ToSarif(report),
            _ => ToMarkdown(report, MarkdownReportWriter.Write),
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

    private bool TryAnalyze(FileInfo dump, AnalysisOptions analysis, bool json, [NotNullWhen(true)] out AnalysisReport? report, out int exitCode)
    {
        report = null;
        exitCode = Success;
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
        catch (Exception ex) when (IsOpenFailure(ex))
        {
            exitCode = OpenFailed(dump, ex, json);
            return false;
        }

        return report is null ? throw new InvalidOperationException("The analysis ended without a report.") : true;
    }

    private int Modules(FileInfo dump, DumpOpenOptions options, DirectoryInfo? extractTo, string[] names, bool json)
    {
        if (CheckInputs(dump, options, json) is { } failed)
        {
            return failed;
        }

        // Module names come from the dump, so files are only ever created, never replaced.
        if (extractTo is not null && CannotExtractInto(extractTo) is { } problem)
        {
            return Fail(ErrorCode.OutputNotWritable, $"Refusing to extract into {extractTo.FullName}: {problem}", "Choose a new or empty folder.", json);
        }

        DumpSession session;
        try
        {
            session = DumpSession.Open(dump.FullName, options, _cancellationToken);
        }
        catch (Exception ex) when (IsOpenFailure(ex))
        {
            return OpenFailed(dump, ex, json);
        }

        using (session)
        {
            var extractor = new ModuleExtractor(session);
            List<DumpModule> selected = [.. extractor.Modules.Where(m => names.Length == 0 || names.Any(n => m.Name.Contains(n, StringComparison.OrdinalIgnoreCase)))];
            List<ModuleExtraction> extractions = [];
            if (extractTo is not null)
            {
                try
                {
                    foreach (DumpModule module in selected)
                    {
                        _cancellationToken.ThrowIfCancellationRequested();
                        extractions.Add(extractor.Extract(module, extractTo.FullName));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return Fail(ErrorCode.OutputNotWritable, $"Cannot write to {extractTo.FullName}: {ex.Message}", null, json);
                }
                catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
                {
                    return Fail(ErrorCode.Cancelled, $"Cancelled after {extractions.Count} of {selected.Count} modules were extracted.", null, json, Incomplete);
                }
            }

            // Lookups for missing pages add symbol notes after the dump was opened.
            var report = ModuleReport.Create(session.Summary with { SymbolNotes = session.SymbolNotes }, selected, extractor.ModulesWithoutImage, extractions);
            if (json)
            {
                _output.WriteLine(JsonSerializer.Serialize(report, Json.ModuleReport));
            }
            else
            {
                WriteText(report);
            }

            return report.Dump.Runtimes.Any(r => r.Error is not null) || extractions.Any(e => !e.IsComplete) ? Incomplete : Success;
        }
    }

    private static string? CannotExtractInto(DirectoryInfo folder)
    {
        try
        {
            return folder.Exists && folder.EnumerateFileSystemInfos().Any() ? "the folder is not empty." : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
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

    private static string ToMarkdown<T>(T document, Action<T, TextWriter> write)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        write(document, writer);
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

    private bool IsOpenFailure(Exception ex) => ex is OperationCanceledException ? _cancellationToken.IsCancellationRequested : IsUnreadableDump(ex);

    private int OpenFailed(FileInfo dump, Exception ex, bool json) => ex is OperationCanceledException
        ? Fail(ErrorCode.Cancelled, "Cancelled while the dump was being opened.", null, json, Incomplete)
        : Fail(ErrorCode.DumpUnreadable, $"Cannot read {dump.FullName}: {ex.Message}", null, json);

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

    private void WriteText(ModuleReport report)
    {
        var c = CultureInfo.InvariantCulture;
        if (report.Dump.Runtimes.FirstOrDefault(r => r.Error is not null) is { } failed)
        {
            _output.WriteLine(string.Create(c, $"A .NET runtime in the dump could not be opened ({failed.Error}); the modules only it lists are missing."));
        }

        _output.WriteLine(string.Create(c, $"{"Address",-20}{"Size",14}  {"Listed by",-17}Name"));
        foreach (DumpModule module in report.Modules)
        {
            string listedBy = (module.InLoaderList, module.InRuntimeList) switch
            {
                (true, true) => "loader, runtime",
                (true, false) => "loader",
                _ => "runtime",
            };
            _output.WriteLine(string.Create(c, $"{module.ImageBase,-20}{module.SizeBytes,14:N0}  {listedBy,-17}{module.Path ?? module.Name}"));
        }

        if (report.ModulesWithoutImage.Count > 0)
        {
            _output.WriteLine(string.Create(c, $"Modules without an image in memory: {string.Join(", ", report.ModulesWithoutImage)}"));
        }

        foreach (ModuleExtraction extraction in report.Extractions)
        {
            string outcome = extraction switch
            {
                { OutputPath: null } => $"not written: {extraction.Error}",
                { IsComplete: true } => $"{extraction.OutputPath} (from {Origin(extraction.Source)})",
                _ => $"{extraction.OutputPath} (from {Origin(extraction.Source)}, {extraction.PagesMissing} pages missing, written as zeros)",
            };
            _output.WriteLine(string.Create(c, $"Extracted {extraction.Module.Name}: {outcome}"));
        }
    }

    private void WriteText(DumpSummary summary)
    {
        var c = CultureInfo.InvariantCulture;
        _output.WriteLine(string.Create(c, $"Dump:          {summary.Path}"));
        _output.WriteLine(string.Create(c, $"OS:            {summary.OS}"));
        _output.WriteLine(string.Create(c, $"Architecture:  {summary.Architecture}"));
        foreach (var (index, note) in summary.SymbolNotes.Index())
        {
            _output.WriteLine(string.Create(c, $"{(index == 0 ? "Symbol files:" : string.Empty),-15}{note}"));
        }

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
                if (Hint(runtime.ErrorCode) is { } hint)
                {
                    _output.WriteLine(string.Create(c, $"Hint:          {hint}"));
                }

                foreach (string note in runtime.DacNotes)
                {
                    _output.WriteLine(string.Create(c, $"               {note}"));
                }

                continue;
            }

            _output.WriteLine(string.Create(c, $"Threads:       {runtime.Threads}"));
            _output.WriteLine(string.Create(c, $"Managed heap:  {runtime.ManagedHeapBytes:N0} bytes ({(runtime.IsServerGC == true ? "server" : "workstation")} GC), {HeapState.Of(runtime)}"));
        }
    }

    private static string DescribeDac(DacCandidate? dac) => dac switch
    {
        null => "not found",
        { Verification: DacVerification.None } => $"{dac.Path} (given by the user, not verified)",
        { Source: DacSource.RuntimeDirectory or DacSource.InstalledRuntime } => $"{dac.Path} (same runtime build, verified)",
        { Verification: DacVerification.BuildIdentity } => $"{dac.Path} ({Origin(dac.Source)}, same DAC build, verified)",
        { Verification: DacVerification.SameVersionAndCommit } => $"{dac.Path} ({Origin(dac.Source)}, same runtime version and commit, verified)",
        _ => $"{dac.Path} ({Origin(dac.Source)}, matched only by its symbol server key)",
    };

    private static Uri[] ParseServers(ArgumentResult result)
    {
        var servers = new List<Uri>(result.Tokens.Count);
        foreach (var token in result.Tokens)
        {
            if (!Uri.TryCreate(token.Value, UriKind.Absolute, out var server))
            {
                result.AddError($"'{token.Value}' is not an absolute URI.");
            }
            else if (SymbolStoreOptions.ValidateServer(server) is { } problem)
            {
                result.AddError(problem);
            }
            else
            {
                servers.Add(server);
            }
        }

        return [.. servers];
    }

    private static string Origin(ModuleFileSource? source) => source switch
    {
        ModuleFileSource.LocalFile => "this machine",
        ModuleFileSource.SymbolCache => "the symbol cache",
        ModuleFileSource.SymbolServer => "a symbol server",
        _ => "the dump",
    };

    private static string Origin(DacSource source) => source == DacSource.SymbolServer ? "downloaded" : "symbol cache";

    private static string? Hint(RuntimeOpenError? error) => error switch
    {
        RuntimeOpenError.CrossPlatform => "A DAC only runs on the operating system it was built for; open the dump on a machine, VM or container with that OS.",
        RuntimeOpenError.CrossArchitecture => "Run a DumpMiner built for the dumped process's architecture, on a machine that can run it.",
        RuntimeOpenError.DacUnavailableOffline => "Run without --offline, or copy the DAC to the symbol cache path named below.",
        RuntimeOpenError.DacFetchFailed => "The notes below say which server failed, which file was rejected or which cached copy could not be used. Check the network or proxy, or pass the matching DAC with --dac.",
        RuntimeOpenError.DacSignatureRejected => "If the DAC comes from a trusted source, run again with --no-verify-dac-signature.",
        RuntimeOpenError.DacNotFound => "Pass the DAC of this exact runtime build with --dac, or add the symbol server that publishes it with --symbol-server.",
        _ => null,
    };
}
