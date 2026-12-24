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
using DumpMiner.Diff;
using DumpMiner.Dumps;
using DumpMiner.Engine;
using DumpMiner.Evaluation;
using DumpMiner.Mcp;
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
    /// Exit code when the result is incomplete: a runtime in a dump could not be opened, a rule failed, a module could
    /// not be extracted complete, or the command was cancelled.
    /// </summary>
    public const int Incomplete = 1;

    /// <summary>Exit code for invalid arguments, or a dump, DAC, corpus or output file that cannot be used.</summary>
    public const int UsageError = 2;

    /// <summary>Exit code when DumpMiner failed unexpectedly, which is a bug.</summary>
    public const int InternalError = 3;

    private const string Markdown = "markdown";
    private const string JsonFormat = "json";
    private const string Sarif = "sarif";
    private const string RulesHint = "Run dumpminer rules to list the rules.";

    private static readonly AnalysisJsonContext Json = new(Relaxed(AnalysisJsonContext.Default.Options));

    private static readonly EvaluationJsonContext EvaluationJson = new(Relaxed(EvaluationJsonContext.Default.Options));

    internal static readonly IReadOnlyList<PublishedSchema> Schemas = [.. PublishedSchema.All, EvaluationReport.Schema, InvestigationEvaluation.Schema, .. McpSchemas.All];

    private static readonly StringComparison PathComparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    private readonly TextWriter _output;
    private readonly TextWriter _error;
    private readonly CancellationToken _cancellationToken;
    private readonly Func<string, string?> _environment;
    private readonly AnalysisRunner _runner = AnalysisRunner.CreateDefault();

    // The command being run, for the messages of errors that only the top level catches.
    private string _command = string.Empty;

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
        var programOption = new Option<DirectoryInfo?>("--program")
        {
            Description = "Folder with the program's files, such as its publish folder, for the code a dump leaves to them; a computer that did not write the dump needs it. Its subfolders are searched too, and only files of the builds the dump records are used.",
        };
        programOption.Validators.Add(static result =>
        {
            if (result.GetValueOrDefault<DirectoryInfo?>() is { } folder && ProgramFiles.Unusable(folder.FullName) is { } unusable)
            {
                result.AddError($"--program: {unusable}");
            }
        });
        var jsonOption = new Option<bool>("--json") { Description = "Write the result as JSON." };

        var info = new Command("info", "Show the operating system, architecture and .NET runtimes found in a dump.")
        {
            dumpArgument,
            dacOption,
            noVerifyOption,
            symbolServerOption,
            symbolCacheOption,
            offlineOption,
            programOption,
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
        Option<int> timeLimitOption = CreateTimeLimitOption("the analysis");
        var analyze = new Command("analyze", "Analyse a dump: find problems, show the evidence, and say what was ruled out.")
        {
            dumpArgument,
            formatOption,
            analyzeJsonOption,
            outputOption,
            ruleOption,
            maxCostOption,
            timeLimitOption,
            dacOption,
            noVerifyOption,
            symbolServerOption,
            symbolCacheOption,
            offlineOption,
            programOption,
        };
        analyze.SetAction(parse => Analyze(
            parse.GetRequiredValue(dumpArgument),
            parse.GetValue(analyzeJsonOption) ? JsonFormat : parse.GetRequiredValue(formatOption),
            parse.GetValue(outputOption),
            Options(OpenOptions(parse), RuleIds(parse), MaxCost(parse), TimeLimit(parse.GetValue(timeLimitOption)))));

        var corpusArgument = new Argument<DirectoryInfo>("corpus") { Description = "Folder of a labelled dump corpus, such as the corpus generator writes." };
        var evalFormatOption = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema evaluation-report).",
            DefaultValueFactory = _ => Markdown,
        };
        evalFormatOption.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var evalJsonOption = new Option<bool>("--json") { Description = "Same as --format json." };
        var markdownOutputOption = new Option<FileInfo?>("--markdown-output")
        {
            Description = "Also write the report as Markdown to this file, for example for a CI job summary.",
        };
        Option<int> evalTimeLimitOption = CreateTimeLimitOption("the analysis of each dump");
        var eval = new Command("eval", "Measure the precision and recall of the rules on a labelled dump corpus, per rule, OS and runtime.")
        {
            corpusArgument,
            evalFormatOption,
            evalJsonOption,
            outputOption,
            markdownOutputOption,
            ruleOption,
            maxCostOption,
            evalTimeLimitOption,
            noVerifyOption,
            symbolServerOption,
            symbolCacheOption,
            offlineOption,
            programOption,
        };
        eval.SetAction(parse => Eval(
            parse.GetRequiredValue(corpusArgument),
            parse.GetValue(evalJsonOption) ? JsonFormat : parse.GetRequiredValue(evalFormatOption),
            parse.GetValue(outputOption),
            parse.GetValue(markdownOutputOption),
            Options(OpenOptions(parse), RuleIds(parse), MaxCost(parse), TimeLimit(parse.GetValue(evalTimeLimitOption)))));

        var extractOption = new Option<DirectoryInfo?>("--extract") { Description = "Write the modules as files into this new or empty folder." };
        var nameOption = new Option<string[]>("--name") { Description = "Only modules whose file name contains this text; repeat the option for several." };
        var imageOption = new Option<bool>("--image")
        {
            Description = "Also read what each module's file says about itself: PE headers, CLI and ReadyToRun headers, assembly attributes, PDB, signature, imports, exports and version resource.",
        };
        var modules = new Command("modules", "List the modules in a dump, PE modules and native libraries, and write the PE modules back as files with --extract.")
        {
            dumpArgument,
            extractOption,
            nameOption,
            imageOption,
            dacOption,
            noVerifyOption,
            symbolServerOption,
            symbolCacheOption,
            offlineOption,
            programOption,
            jsonOption,
        };
        modules.SetAction(parse => Modules(
            parse.GetRequiredValue(dumpArgument),
            OpenOptions(parse),
            parse.GetValue(extractOption),
            parse.GetValue(nameOption) ?? [],
            parse.GetValue(imageOption),
            parse.GetValue(jsonOption)));

        var rulesJsonOption = new Option<bool>("--json") { Description = "Write the rules as JSON." };
        var queriesJsonOption = new Option<bool>("--json") { Description = "Write JSON instead of text." };
        var rules = new Command("rules", "List the analysis rules of this version.") { rulesJsonOption };
        rules.SetAction(parse => Rules(parse.GetValue(rulesJsonOption)));

        // Named <name> in usage lines: the accepted names, listed in full, would widen every line of the root help.
        var schemaArgument = new Argument<string>("name")
        {
            Description = $"Which schema to write, one of:\n{string.Join("\n", Schemas.Select(s => s.Name))}\n",
            HelpName = "name",
            DefaultValueFactory = _ => PublishedSchema.AnalysisReport.Name,
        };
        schemaArgument.AcceptOnlyFromAmong([.. Schemas.Select(s => s.Name)]);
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
                ProgramFolder = parse.GetValue(programOption)?.FullName,
            };
        }

        Option[] dumpOptions = [dacOption, noVerifyOption, symbolServerOption, symbolCacheOption, offlineOption, programOption];
        FormattedCommand explain = CreateExplain(dumpOptions, timeLimitOption, OpenOptions);
        FormattedCommand investigate = CreateInvestigate(dumpArgument, noVerifyOption, symbolServerOption, symbolCacheOption, offlineOption, programOption);
        FormattedCommand evalInvestigate = CreateEvalInvestigate(outputOption, markdownOutputOption, noVerifyOption, symbolServerOption, symbolCacheOption, offlineOption, programOption);
        FormattedCommand memory = CreateMemory(dumpArgument, outputOption, dumpOptions, OpenOptions);
        FormattedCommand diff = CreateDiff(dumpOptions, OpenOptions);
        FormattedCommand retained = CreateRetained(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand whatIf = CreateWhatIf(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand threads = CreateThreads(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand locks = CreateLocks(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand types = CreateTypes(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand objects = CreateObjects(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand query = CreateQuery(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand fields = CreateFields(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand heapObject = CreateObject(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand compareObjects = CreateCompareObjects(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand stack = CreateStack(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand method = CreateMethod(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand decompile = CreateDecompile(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand metadata = CreateMetadata(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand usages = CreateUsages(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand roots = CreateRoots(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand referrers = CreateReferrers(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand handles = CreateHandles(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand finalizer = CreateFinalizer(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand segments = CreateSegments(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand strings = CreateStrings(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand syncBlocks = CreateSyncBlocks(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand verifyHeap = CreateVerifyHeap(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand outOfMemory = CreateOutOfMemory(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand runtime = CreateRuntime(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand whatIs = CreateWhatIs(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand read = CreateRead(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand exceptions = CreateExceptions(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand threadPool = CreateThreadPool(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand timers = CreateTimers(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand asyncCalls = CreateAsync(dumpArgument, dumpOptions, OpenOptions);
        FormattedCommand reproduce = CreateReproduce(dumpArgument, [.. dumpOptions.Except([programOption])], OpenOptions);

        Command mcp = CreateMcp(noVerifyOption, symbolServerOption, symbolCacheOption, offlineOption, programOption);
        Command host = CreateHost(noVerifyOption, symbolServerOption, symbolCacheOption, offlineOption);
        var root = new RootCommand("DumpMiner: explained diagnoses from .NET memory dumps.") { analyze, diff.Command, explain.Command, investigate.Command, info, memory.Command, modules, retained.Command, whatIf.Command, threads.Command, locks.Command, types.Command, objects.Command, query.Command, fields.Command, heapObject.Command, compareObjects.Command, stack.Command, method.Command, decompile.Command, metadata.Command, usages.Command, roots.Command, referrers.Command, handles.Command, finalizer.Command, segments.Command, strings.Command, syncBlocks.Command, verifyHeap.Command, outOfMemory.Command, runtime.Command, whatIs.Command, read.Command, exceptions.Command, threadPool.Command, timers.Command, asyncCalls.Command, reproduce.Command, rules, CreateQueries(queriesJsonOption), schema, eval, evalInvestigate.Command, mcp, host, CreateEngine(), CreateRerun() };
        ParseResult parsed = root.Parse(args);
        FormattedCommand[] formatted = [explain, investigate, evalInvestigate, memory, diff, retained, whatIf, threads, locks, types, objects, query, fields, heapObject, compareObjects, stack, method, decompile, metadata, usages, roots, referrers, handles, finalizer, segments, strings, syncBlocks, verifyHeap, outOfMemory, runtime, whatIs, read, exceptions, threadPool, timers, asyncCalls, reproduce];
        bool json = Given(parsed, jsonOption) || Given(parsed, analyzeJsonOption) || Given(parsed, rulesJsonOption) || Given(parsed, queriesJsonOption) || Given(parsed, evalJsonOption) || GivenMachineFormat(parsed, formatOption)
            || GivenMachineFormat(parsed, evalFormatOption) || formatted.Any(c => Given(parsed, c.Json) || GivenMachineFormat(parsed, c.Format));
        if (parsed.Errors.Count > 0)
        {
            return Fail(ErrorCode.InvalidArguments, string.Join(" ", parsed.Errors.SelectMany(e => e.Message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))), "Run the command with --help to see its usage.", json);
        }

        string[] RuleIds(ParseResult parse) => [.. (parse.GetValue(ruleOption) ?? []).Select(id => id.ToUpperInvariant())];

        RuleCost MaxCost(ParseResult parse) => parse.GetRequiredValue(maxCostOption) == "stacks" ? RuleCost.Stacks : RuleCost.Heap;

        _command = parsed.CommandResult.Command.Name;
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
        catch (Exception ex) when (OutOfResources.Error(ex, $"it ran the {_command} command") is { } limit)
        {
            _error.WriteLine(ex);
            return Fail(limit.Code, limit.Message, limit.Hint, json);
        }
        catch (Exception ex) when (DumpSession.ClrMDFailure(ex) is { } failure)
        {
            _error.WriteLine(ex);
            return Fail(ErrorCode.DumpUnreadable, $"Cannot read the dump: {failure}.", DumpSession.ClrMDFailureHint, json);
        }
        catch (Exception ex)
        {
            _error.WriteLine(ex);
            return Fail(ErrorCode.InternalError, $"DumpMiner failed unexpectedly: {ex.GetType().Name}: {ex.Message}", "Please report it at https://github.com/dudikeleti/DumpMiner/issues.", json, InternalError);
        }
    }

    /// <summary>Whether writing <paramref name="output"/> would overwrite the dump or the DAC a command reads.</summary>
    private static bool IsInput(FileInfo output, FileInfo dump, DumpOpenOptions options) =>
        string.Equals(output.FullName, dump.FullName, PathComparison) || string.Equals(output.FullName, options.DacPath, PathComparison);

    private static bool Given(ParseResult parsed, Option<bool> option) => parsed.GetResult(option) is { Implicit: false } && parsed.GetValue(option);

    private static bool GivenMachineFormat(ParseResult parsed, Option<string> format) =>
        parsed.GetResult(format) is { Implicit: false } result && !result.Errors.Any() && parsed.GetValue(format) is JsonFormat or Sarif;

    private static JsonSerializerOptions Relaxed(JsonSerializerOptions options) => new(options) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private int Info(FileInfo dump, DumpOpenOptions options, bool json)
    {
        if (CheckInputs(dump, options, json) is { } failed)
        {
            return failed;
        }

        DumpSummary summary;
        try
        {
            OutOfMemoryHook();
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

    private int Analyze(FileInfo dump, string format, FileInfo? output, AnalysisOptions analysis)
    {
        bool json = format is JsonFormat or Sarif;
        if (CheckRules(analysis.RuleIds, json) is { } unknown)
        {
            return unknown;
        }

        if (CheckInputs(dump, analysis.Dump, json) is { } failed)
        {
            return failed;
        }

        if (output is not null && IsInput(output, dump, analysis.Dump))
        {
            return Fail(ErrorCode.OutputNotWritable, $"Refusing to overwrite {output.FullName}: it is an input of the analysis.", "Choose another --output file.", json);
        }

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
            if (Save(output, text, json) is { } notWritten)
            {
                return notWritten;
            }

            _error.WriteLine($"{report.Verdict.Text} Report written to {output.FullName}.");
        }

        return report.Status == AnalysisStatus.Complete ? Success : Incomplete;
    }

    private bool TryAnalyze(FileInfo dump, AnalysisOptions analysis, bool json, [NotNullWhen(true)] out AnalysisReport? report, out int exitCode)
    {
        exitCode = Success;
        try
        {
            report = RunAnalysis(dump.FullName, analysis, _cancellationToken);
            return true;
        }
        catch (EngineException ex)
        {
            // A crash or a time limit during the analysis ends with a partial report instead; this is the engine failing
            // to start, to open the dump, or to accept the analysis.
            report = null;
            exitCode = Fail(ex.Error.Code, ex.Error.Message, ex.Error.Hint, json, ExitCodeOf(ex.Error));
            return false;
        }
        catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
        {
            report = null;
            exitCode = Fail(ErrorCode.Cancelled, "Cancelled while the dump was being opened.", null, json, Incomplete);
            return false;
        }
    }

    private int Modules(FileInfo dump, DumpOpenOptions options, DirectoryInfo? extractTo, string[] names, bool image, bool json)
    {
        if (CheckInputs(dump, options, json) is { } failed)
        {
            return failed;
        }

        if (extractTo is not null && ModuleExtractor.CannotExtractInto(extractTo.FullName) is { } problem)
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
            IReadOnlyList<DumpModule> selected = extractor.Select(names);
            List<ModuleExtraction> extractions = [];
            if (extractTo is not null)
            {
                try
                {
                    extractions.AddRange(extractor.Extract(selected, extractTo.FullName, _cancellationToken));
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

            List<ModuleImageInfo> images = [];
            if (image)
            {
                try
                {
                    images.AddRange(extractor.ReadImages(selected, _cancellationToken));
                }
                catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
                {
                    return Fail(ErrorCode.Cancelled, $"Cancelled after {images.Count} of {selected.Count} modules were read.", null, json, Incomplete);
                }
            }

            ModuleReport report = extractor.Report(selected, extractions, images, extractor.SelectNative(names));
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

    private int Eval(DirectoryInfo corpus, string format, FileInfo? output, FileInfo? markdownOutput, AnalysisOptions analysis)
    {
        bool json = format == JsonFormat;
        if (CheckRules(analysis.RuleIds, json) is { } unknown)
        {
            return unknown;
        }

        if (!corpus.Exists)
        {
            return Fail(ErrorCode.CorpusNotFound, $"Corpus not found: {corpus.FullName}", null, json);
        }

        IReadOnlyList<CorpusCase> cases;
        IReadOnlyList<SeriesCase> allSeries;
        try
        {
            cases = LabelledCorpus.Read(corpus.FullName);
            allSeries = LabelledCorpus.ReadSeries(corpus.FullName);
        }
        catch (Exception ex) when (ex is CorpusFormatException or IOException or UnauthorizedAccessException)
        {
            return Fail(ErrorCode.CorpusInvalid, ex.Message, null, json);
        }

        if (cases.Count == 0 && allSeries.Count == 0)
        {
            return Fail(ErrorCode.CorpusInvalid, $"There is no {LabelledCorpus.LabelsFileName} or {LabelledCorpus.SeriesLabelsFileName} below {corpus.FullName}.", "Generate a corpus as corpus/README.md describes.", json);
        }

        // A diff walks the heap, so series are left out when only rules that read stacks may run.
        IReadOnlyList<SeriesCase> series = analysis.MaxCost == RuleCost.Heap ? allSeries : [];
        if (cases.Count == 0 && series.Count == 0)
        {
            return Fail(ErrorCode.InvalidArguments, "The corpus holds only series, and comparing them walks the heap, which --max-cost stacks rules out.", "Run without --max-cost stacks.", json);
        }

        if (series.Count < allSeries.Count)
        {
            _error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{allSeries.Count} series left out: comparing them walks the heap, which --max-cost stacks rules out."));
        }

        if (output is not null && markdownOutput is not null && string.Equals(output.FullName, markdownOutput.FullName, PathComparison))
        {
            return Fail(ErrorCode.InvalidArguments, $"--output and --markdown-output are the same file: {output.FullName}", null, json);
        }

        // A case folder holds only inputs: the dumps and their labels.
        FileInfo?[] outputs = [output, markdownOutput];
        IEnumerable<(string Directory, string Case)> folders = cases.Select(c => (c.Directory, c.Labels.Case)).Concat(allSeries.Select(s => (s.Directory, s.Labels.Case)));
        foreach (FileInfo file in outputs.OfType<FileInfo>())
        {
            if (folders.FirstOrDefault(c => string.Equals(file.DirectoryName, c.Directory, PathComparison)) is { Case: { } inside })
            {
                return Fail(ErrorCode.OutputNotWritable, $"Refusing to write {file.FullName}: it is in the folder of the corpus case {inside}.", "Choose an output file outside the case folders.", json);
            }
        }

        int analysed = 0;
        int total = cases.Count + series.Count;
        EvaluationReport report;
        var engines = new AnalysisEngines(EngineLaunch, TextWriter.Synchronized(_error));
        try
        {
            report = Evaluator.Evaluate(
                cases,
                (corpusCase, cancellationToken) =>
                {
                    _error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[{++analysed}/{total}] {corpusCase.Labels.Case}"));
                    engines.Context = $"{corpusCase.Labels.Case}: ";
                    return RunAnalysis(corpusCase.DumpPath, analysis, engines, cancellationToken);
                },
                series,
                (seriesCase, cancellationToken) =>
                {
                    _error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[{++analysed}/{total}] {seriesCase.Labels.Case}"));
                    int current = 0;
                    try
                    {
                        return DumpDiff.Compare(seriesCase.StepPaths, new DiffOptions { Dump = analysis.Dump, Top = 0 }, index => current = index, cancellationToken);
                    }
                    catch (Exception ex) when (DumpSession.IsUnreadable(ex))
                    {
                        throw new IOException($"Cannot read {seriesCase.StepPaths[current]}: {ex.Message}", ex);
                    }
                },
                ToolInfo.Current,
                _cancellationToken);
        }
        catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
        {
            return Fail(ErrorCode.Cancelled, "Cancelled before every case was analysed.", null, json, Incomplete);
        }
        finally
        {
            engines.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        // The Markdown file first: if it fails, standard output gets only the error.
        if (markdownOutput is not null && Save(markdownOutput, ToMarkdown(report, MarkdownReport.Write), json) is { } markdownFailed)
        {
            return markdownFailed;
        }

        string text = json ? JsonSerializer.Serialize(report, EvaluationJson.EvaluationReport) : ToMarkdown(report, MarkdownReport.Write);
        if (output is null)
        {
            _output.WriteLine(text);
        }
        else if (Save(output, text, json) is { } failed)
        {
            return failed;
        }

        _error.WriteLine(series.Count == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{report.Corpus.Analyzed} of {report.Corpus.Cases} cases analysed.")
            : string.Create(CultureInfo.InvariantCulture, $"{report.Corpus.Analyzed} of {report.Corpus.Cases} cases analysed, {report.Series?.Compared ?? 0} of {series.Count} series compared in full."));
        return report.Cases.All(static c => c.Finished()) && (report.Series?.Results.All(r => r.Status == AnalysisStatus.Complete) ?? true) ? Success : Incomplete;
    }

    private int? Save(FileInfo file, string text, bool json) =>
        WriteFile(file, text) is { } failure ? Fail(ErrorCode.OutputNotWritable, $"Cannot write {file.FullName}: {failure}", null, json) : null;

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
        using var reader = new StreamReader(Schemas.Single(s => s.Name == name).Open());
        _output.Write(reader.ReadToEnd());
        return Success;
    }

    private int? CheckRules(IEnumerable<string>? ruleIds, bool json)
    {
        HashSet<string> known = [.. _runner.Rules.Select(r => r.Id)];
        string[] unknown = [.. (ruleIds ?? []).Where(id => !known.Contains(id)).Distinct(StringComparer.Ordinal)];
        return unknown switch
        {
            [] => null,
            [var id] => Fail(ErrorCode.UnknownRule, $"There is no rule {id}.", RulesHint, json),
            _ => Fail(ErrorCode.UnknownRule, $"There are no rules {string.Join(", ", unknown)}.", RulesHint, json),
        };
    }

    private static AnalysisOptions Options(DumpOpenOptions dump, string[] ruleIds, RuleCost maxCost, TimeSpan? timeLimit) => new()
    {
        Dump = dump,
        TimeLimit = timeLimit,
        RuleIds = ruleIds.Length == 0 ? null : ruleIds.ToHashSet(StringComparer.Ordinal),
        MaxCost = maxCost,
    };

    private int? CheckInputs(FileInfo dump, DumpOpenOptions options, bool json) =>
        !dump.Exists ? NotFound(dump, json)
        : options.DacPath is { } dac && !File.Exists(dac) ? Fail(ErrorCode.DacNotFound, $"DAC not found: {dac}", null, json)
        : null;

    // A folder is not a dump, and the error says so rather than that nothing is there.
    private int NotFound(FileInfo dump, bool json)
    {
        ErrorDetail error = FolderDumps.NotFound(dump.FullName);
        return Fail(error.Code, error.Message, error.Hint, json);
    }

    private bool IsOpenFailure(Exception ex) => ex is OperationCanceledException ? _cancellationToken.IsCancellationRequested : DumpSession.IsUnreadable(ex);

    private int OpenFailed(FileInfo dump, Exception ex, bool json) => ex switch
    {
        OperationCanceledException => Fail(ErrorCode.Cancelled, "Cancelled while the dump was being opened.", null, json, Incomplete),
        DumpFileException file => Fail(file.Code, $"Cannot read {dump.FullName}. {file.Message}", file.Hint, json),
        _ => Fail(ErrorCode.DumpUnreadable, $"Cannot read {dump.FullName}: {ex.Message}", null, json),
    };

    /// <summary>Runs out of memory when the test hook <see cref="EngineProtocol.OutOfMemoryOnVariable"/> names this command.</summary>
    private void OutOfMemoryHook()
    {
        if (_environment(EngineProtocol.OutOfMemoryOnVariable) == _command)
        {
            throw new InsufficientMemoryException($"{EngineProtocol.OutOfMemoryOnVariable} asked DumpMiner to run out of memory on {_command}.");
        }
    }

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
            _output.WriteLine(string.Create(c, $"{module.ImageBase,-20}{module.SizeBytes,14:N0}  {listedBy,-17}{module.Path ?? module.Name}{(module.TimesLoaded > 1 ? string.Create(c, $" (loaded {module.TimesLoaded:N0} times)") : "")}"));
        }

        if (report.ModulesWithoutImage.Count > 0)
        {
            _output.WriteLine(string.Create(c, $"Modules without an image in memory: {string.Join(", ", report.ModulesWithoutImage)}"));
        }

        if (report.NativeLibraries is [var first, ..])
        {
            string files = first.Format == NativeLibraryFormat.MachO ? "Mach-O images" : "ELF files";
            _output.WriteLine();
            _output.WriteLine(string.Create(c, $"{report.NativeLibraries.Count} native libraries, {files}, not PE modules: --extract and --image do not read them."));
            _output.WriteLine(string.Create(c, $"{"Address",-20}{"Size",14}  {"Version",-16}{"Build ID",-42}Native library"));
            foreach (NativeLibrary library in report.NativeLibraries)
            {
                _output.WriteLine(string.Create(c, $"{library.ImageBase,-20}{library.SizeBytes,14:N0}  {library.Version ?? "-",-16}{library.BuildId ?? "-",-42}{library.Path ?? library.Name}"));
            }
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

        foreach (ModuleImageInfo image in report.Images)
        {
            WriteText(image, report.Modules.FirstOrDefault(m => m.ImageBase == image.ImageBase)?.Name ?? image.ImageBase);
        }
    }

    private void WriteText(ModuleImageInfo image, string name)
    {
        var c = CultureInfo.InvariantCulture;
        _output.WriteLine();
        _output.WriteLine(string.Create(c, $"Image of {name} at {image.ImageBase}, read from {(image.SourcePath is { } path ? $"{path}, which has the same build" : "the dump")}"));
        if (image.Headers is { } h)
        {
            string machine = h.MachineTargetOS is { } os ? $"{h.Machine} with ReadyToRun code for {os} (machine {h.MachineValue})" : h.Machine;
            Line("Headers", $"{h.Format}, {machine}, subsystem {h.Subsystem}, time stamp {h.TimeStamp}, linker {h.LinkerVersion}, ImageBase {h.HeaderImageBase}, SizeOfImage {h.SizeOfImage:N0}, entry point {h.EntryPoint}");
            Line("Characteristics", string.Join(", ", h.Characteristics));
            Line("DLL characteristics", h.DllCharacteristics.Count == 0 ? "none" : string.Join(", ", h.DllCharacteristics));
            Line("Sections", string.Join(", ", h.Sections.Select(s => $"{s.Name} {s.VirtualAddress} {s.VirtualSize:N0}")));
        }

        if (image.Clr is { } clr)
        {
            Line("CLI header", $"{clr.HeaderVersion}, {string.Join(", ", clr.Flags)}{(clr.MetadataVersion is { } v ? $", metadata {v}" : "")}{(clr.StrongNameSignatureSize > 0 ? $", strong name signature {clr.StrongNameSignatureSize:N0} bytes" : "")}{(clr.NGenImage ? ", NGen image" : "")}");
        }

        if (image.ReadyToRun is { } r2r)
        {
            string composite = r2r.OwnerComposite is { } owner ? $", code in the composite image {owner}"
                : r2r.ComponentAssemblies is { } count ? $", composite image of {count} assemblies"
                : "";
            Line("ReadyToRun", $"{r2r.MajorVersion}.{r2r.MinorVersion}{(r2r.Flags.Count > 0 ? $", {string.Join(", ", r2r.Flags)}" : "")}{composite}{(r2r.Compiler is { } compiler ? $", compiled by {compiler}" : "")}");
        }

        if (image.Assembly is { } a)
        {
            Line("Assembly", $"{a.Name}, Version={a.Version}, Culture={a.Culture ?? "neutral"}, PublicKeyToken={a.PublicKeyToken ?? "null"}");
            Line("File version", a.FileVersion);
            Line("Informational version", a.InformationalVersion);
            Line("Repository", a.RepositoryUrl);
            Line("Target framework", a.TargetFramework);
            Line("Configuration", a.Configuration);
        }

        foreach (DebugDirectoryItem item in image.Debug)
        {
            string detail = item switch
            {
                { Pdb: { } pdb } => $": {pdb.Path}, {pdb.Signature}, age {pdb.Age}{(pdb.Portable ? ", portable" : "")}",
                { ChecksumAlgorithm: { } algorithm } => $": {algorithm} {item.Checksum}",
                { ExDllCharacteristics: { } flags } => $": {string.Join(", ", flags)}",
                { PerfMapFile: { } perfMap } => $": {perfMap}",
                _ => "",
            };
            Line("Debug", $"{item.Type}, version 0x{item.MajorVersion:x}.0x{item.MinorVersion:x}, {item.DataSize:N0} bytes{detail}");
        }

        if (image.Signature is { } signature)
        {
            Line("Signature", signature.Held
                ? $"certificate table of {signature.TableSize:N0} bytes, {signature.CertificateType}; not checked"
                : $"the header points to a certificate table of {signature.TableSize:N0} bytes, which the source does not hold");
        }

        if (image.Imports is { } imports)
        {
            Line("Imports", $"{Functions(imports.Functions)} from {string.Join(", ", imports.Modules.Select(m => $"{m.Name} ({m.Functions:N0})"))}");
        }

        if (image.Exports is { } exports)
        {
            Line("Exports", $"{Functions(exports.Functions)}, {exports.Names:N0} by name{(exports.Name is { } dll ? $", as {dll}" : "")}");
        }

        if (image.Version is { } version)
        {
            Line("Version resource", $"file {version.FileVersion}, product {version.ProductVersion}{(version.FileFlags.Count > 0 ? $", {string.Join(", ", version.FileFlags)}" : "")}");
            foreach (VersionString text in version.Strings)
            {
                Line($"  {text.Key}", text.Value);
            }
        }

        if (image.Missing.Count > 0)
        {
            Line("Not in the source", string.Join(", ", image.Missing.Select(AnalysisJsonContext.Wire)));
        }

        foreach (string note in image.Notes)
        {
            Line("Note", note);
        }

        void Line(string label, string? value)
        {
            if (value is not null)
            {
                _output.WriteLine(string.Create(c, $"  {label + ":",-24}{value}"));
            }
        }

        string Functions(int count) => string.Create(c, $"{count:N0} function{(count == 1 ? "" : "s")}");
    }

    private void WriteText(DumpSummary summary)
    {
        var c = CultureInfo.InvariantCulture;
        _output.WriteLine(string.Create(c, $"Dump:          {summary.Path}"));
        _output.WriteLine(string.Create(c, $"OS:            {summary.OS}"));
        _output.WriteLine(string.Create(c, $"Architecture:  {summary.Architecture}"));
        if (summary.EntryAssembly is { } app)
        {
            _output.WriteLine(string.Create(c, $"App:           {app}"));
        }

        if (summary.CapturedAt is { } captured)
        {
            _output.WriteLine(string.Create(c, $"Written:       {captured.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC"));
        }

        foreach (var (index, note) in summary.SymbolNotes.Index())
        {
            _output.WriteLine(string.Create(c, $"{(index == 0 ? "Symbol files:" : string.Empty),-15}{note}"));
        }

        if (ProgramFilesText.Of(summary.ProgramFiles) is { } programFiles)
        {
            _output.WriteLine($"Program files: {programFiles}");
        }

        if (summary.Runtimes.Count == 0)
        {
            _output.WriteLine("Runtimes:      none (no .NET runtime found in this dump)");
            return;
        }

        foreach (var runtime in summary.Runtimes)
        {
            _output.WriteLine();
            _output.WriteLine(string.Create(c, $"Runtime:       {runtime.Kind} {MarkdownReportWriter.VersionText(runtime)}"));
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
        ModuleFileSource.ProgramFolder => "the program's folder",
        ModuleFileSource.SymbolCache => "the symbol cache",
        ModuleFileSource.SymbolServer => "a symbol server",
        _ => "the dump",
    };

    private static string Origin(DacSource source) => source == DacSource.SymbolServer ? "downloaded" : "symbol cache";

    private static string? Hint(RuntimeOpenError? error) => error switch
    {
        RuntimeOpenError.CrossPlatform => "Of the dumps of another operating system, DumpMiner reads those of Linux on Windows, when their runtime is one of Microsoft's builds of .NET, whose DACs its symbol server has; open any other on a machine, VM or container with its operating system.",
        RuntimeOpenError.CrossArchitecture => "DumpMiner is published for x64 on Windows and Linux and for Arm64 on macOS, and reads the dumps of its own architecture; for an x86 dump, use dotnet-dump for x86 or a 32-bit debugger with SOS.",
        RuntimeOpenError.DacUnavailableOffline => "Run without --offline, or copy the DAC to the symbol cache path named below.",
        RuntimeOpenError.DacFetchFailed => "The notes below say which server failed, which file was rejected or which cached copy could not be used. Check the network or proxy, or pass the matching DAC with --dac.",
        RuntimeOpenError.DacSignatureRejected => "If the DAC comes from a trusted source, run again with --no-verify-dac-signature.",
        RuntimeOpenError.DacNotFound => "Pass the DAC of this exact runtime build with --dac, or add the symbol server that publishes it with --symbol-server.",
        RuntimeOpenError.RuntimeNotIdentified => "The dump is probably damaged. Pass the DAC of the same .NET build with --dac to analyse it anyway.",
        RuntimeOpenError.DumpTruncated => DumpFileException.TruncatedHint,
        RuntimeOpenError.NoManagedHeap => "A runtime the process loaded but had not started has no heap; if this one was already running .NET code, the dump lacks or damages its memory: capture it again.",
        _ => null,
    };

    /// <summary>A command with a report format, and the options that choose it.</summary>
    private sealed record FormattedCommand(Command Command, Option<bool> Json, Option<string> Format);
}
