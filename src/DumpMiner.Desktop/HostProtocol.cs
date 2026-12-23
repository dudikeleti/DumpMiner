// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;
using DumpMiner.AI;
using DumpMiner.Analysis;
using DumpMiner.Diff;
using DumpMiner.Dumps;
using DumpMiner.Engine;

namespace DumpMiner.Desktop;

/// <summary>
/// Methods and notifications of the desktop host protocol, which the app's page speaks with <c>dumpminer host</c>
/// through the shell (see docs/desktop.md). The framing and the rules are the engine's: JSON-RPC 2.0, one JSON object
/// per line.
/// </summary>
public static class HostProtocol
{
    /// <summary>
    /// Version of the protocol. A new parameter, method or notification that a page depends on comes with a new version;
    /// the page and the host ship together, and the page refuses a host of another version.
    /// </summary>
    public const string Version = "24";

    /// <summary>What the host is: no parameters, <see cref="HostInfo"/> out. Send it first.</summary>
    public const string Initialize = "initialize";

    /// <summary>The rules of this version: no parameters, the <see cref="RuleCatalog"/> of <c>dumpminer rules --json</c> out.</summary>
    public const string Rules = "rules";

    /// <summary>Opens a dump in an engine of its own: <see cref="OpenParams"/> in, <see cref="OpenResult"/> out.</summary>
    public const string Open = "open";

    /// <summary>
    /// Analyses an open dump: <see cref="AnalyzeParams"/> in, the <see cref="AnalysisReport"/> out, and an
    /// <see cref="AnalyzeProgressNotification"/> for each rule and stage as it completes. The report is complete, or
    /// partial when the analysis was cancelled, cut at its time limit or its engine crashed.
    /// </summary>
    public const string Analyze = "analyze";

    /// <summary>
    /// Compares open dumps of one process, oldest first, to find which live objects grew and what keeps them alive:
    /// <see cref="DiffParams"/> in, the <see cref="DiffReport"/> of <c>dumpminer diff --json</c> out. Each dump's engine
    /// measures its heap after the dump's earlier requests; the engines of the dumps work at the same time.
    /// </summary>
    public const string Diff = "diff";

    /// <summary>
    /// Asks a language model to explain the report of the dump's last analysis, or prepares what would be sent without
    /// sending it: <see cref="ExplainParams"/> in, the <see cref="Explanation"/> of <c>dumpminer explain --json</c> out.
    /// The report is the one the last <see cref="Analyze"/> on the dump returned, so the statements cite what the page
    /// shows. Needs no engine, so it does not wait for the dump's other requests.
    /// </summary>
    public const string Explain = "explain";

    /// <summary>
    /// Asks a language model a question about an open dump, which it answers with DumpMiner's tools on the dump's own
    /// engine, or prepares what would be sent without sending it: <see cref="AskParams"/> in, the
    /// <see cref="Investigation"/> of <c>dumpminer investigate --question --json</c> out, and an
    /// <see cref="AskProgressNotification"/> as each tool call and each request to the model starts and ends. The
    /// opening shows the report the dump's last <see cref="Analyze"/> returned, so the model cites the findings and
    /// evidence by the IDs the page shows. A question can continue the dump's conversation: the model then sees the
    /// questions before it, their results and its answers. The dump's conversation ends when a new one starts or the
    /// dump is closed. One question about a dump at a time.
    /// </summary>
    public const string Ask = "ask";

    /// <summary>
    /// Lists the models a provider has, and whether the API key it needs is set, so the page offers names that exist:
    /// <see cref="ModelsParams"/> in, a <see cref="ModelList"/> out. A provider that cannot be asked is reported in the
    /// list's error. The key, from <see cref="ShellApiKey"/> or the host's environment, is never returned.
    /// </summary>
    public const string Models = "models";

    /// <summary>
    /// Downloads the default Ollama model into the Ollama the host's environment names: <see cref="PullModelParams"/> in,
    /// <c>{}</c> out, and a <see cref="PullModelProgressNotification"/> for each step. Only the default model, so a page
    /// cannot fill the disk.
    /// </summary>
    public const string PullModel = "pullModel";

    /// <summary>
    /// Writes an open dump's modules into a new folder inside the folder the user chose: <see cref="SaveModulesParams"/>
    /// in, the <see cref="Modules.ModuleReport"/> of <c>dumpminer modules --extract --json</c> out. The folder is named after the
    /// dump, as <c>&lt;dump&gt;-modules</c>, <c>-2</c> and so on, so nothing the user has is replaced.
    /// </summary>
    public const string SaveModules = "saveModules";

    /// <summary>
    /// Writes one object of an open dump's heap to a new file, in a folder for the dump inside the folder the user chose:
    /// <see cref="SaveObjectParams"/> in, the <see cref="ObjectReport"/> of <c>dumpminer object --save --json</c> out,
    /// whose <c>saved</c> names the file. The file is named after the object's address and type and replaces nothing.
    /// </summary>
    public const string SaveObject = "saveObject";

    /// <summary>
    /// Writes a range of an open dump's memory to a new file, in the same folder for the dump inside the folder the user
    /// chose as <see cref="SaveObject"/>: <see cref="SaveMemoryParams"/> in, the <see cref="MemoryReadReport"/> of
    /// <c>dumpminer read --save --json</c> out, whose <c>saved</c> names the file. The file is named after the range's
    /// address and length and replaces nothing. A range the dump does not hold whole is saved only with
    /// <see cref="SaveMemoryParams.FillUnreadable"/>.
    /// </summary>
    public const string SaveMemory = "saveMemory";

    /// <summary>
    /// The heap queries that come with DumpMiner, with what to fill in, the operators and the computed values: the
    /// <see cref="QueryCatalog"/> of <c>dumpminer queries --json</c> out.
    /// </summary>
    public const string Queries = "queries";

    /// <summary>
    /// Asks one of the queries of <see cref="Queries"/> of an open dump: <see cref="ReadyQueryParams"/> in, the
    /// <see cref="HeapQueryReport"/> of <c>dumpminer query --ready --json</c> out. The page sends what was picked or typed
    /// as text and the host reads it, so that a number keeps every digit, which the page's own numbers do not.
    /// </summary>
    public const string ReadyQuery = "readyQuery";

    /// <summary>Closes an open dump and ends its engine: <see cref="HandleParams"/> in, <c>{}</c> out.</summary>
    public const string Close = "close";

    /// <summary>
    /// Notification from the shell, never the page, with <see cref="ShellApiKeyParams"/>: the OpenAI API key the person
    /// saved in the app, which the host then uses instead of the one in its environment. Only a message that carries
    /// the token the shell gave the host when it started it counts; the page never learns the token, so it can neither
    /// set a key nor read one. The host answers nothing, not even to a message with an ID.
    /// </summary>
    public const string ShellApiKey = "$/shell/apiKey";

    /// <summary>
    /// Environment variable in which the shell gives the host the token of <see cref="ShellApiKey"/>. The host removes it
    /// from its environment as it starts, so its engines do not inherit it.
    /// </summary>
    public const string ShellTokenVariable = "DUMPMINER_SHELL_TOKEN";

    /// <summary>
    /// Environment variable in which the shell gives the host the path of the log that keeps what the host and its
    /// engines write to standard error, so that the errors a person should report name the file to attach.
    /// </summary>
    public const string ShellLogVariable = "DUMPMINER_SHELL_LOG";

    /// <summary>Notification from the host while an analysis runs, with <see cref="AnalysisProgress"/>.</summary>
    public const string AnalyzeProgressNotification = "analyze/progress";

    /// <summary>Notification from the host while a question is answered, with <see cref="AskProgress"/>.</summary>
    public const string AskProgressNotification = "ask/progress";

    /// <summary>Notification from the host while a model downloads, with <see cref="PullModelProgress"/>.</summary>
    public const string PullModelProgressNotification = "pullModel/progress";

    /// <summary>
    /// Lists the other dumps in the folder of an open dump, found by their first bytes whatever their names, so the page
    /// offers them to compare instead of asking for their paths: <see cref="HandleParams"/> in, a
    /// <see cref="DumpFolder"/> out. Needs no engine, so it does not wait for the dump's other requests.
    /// </summary>
    public const string DumpsBeside = "dumpsBeside";

    /// <summary>
    /// Lists the dumps in a folder, found by their first bytes whatever their names, so that the page offers them when
    /// the path the user gave to open is a folder: <see cref="FolderParams"/> in, a <see cref="DumpList"/> out.
    /// </summary>
    public const string DumpsIn = "dumpsIn";

    /// <summary>
    /// Runs the program's own frames of an exception in an open dump again, in a sandbox, and tells whether one throws
    /// the dump's exception again: <see cref="ReproduceParams"/> in, the <see cref="ReproduceReport"/> of
    /// <c>dumpminer reproduce --json</c> out. Runs code from the dump, so the page asks for it only when the user does.
    /// Where no sandbox can be made, the frames are read but not run and the report says why. Each frame's reruns can take
    /// up to the time limit; a cancelled request ends the rerun that runs.
    /// </summary>
    public const string Reproduce = "reproduce";

    /// <summary>
    /// Engine methods the host serves for an open dump: the parameters are the engine method's with a <c>handle</c>
    /// added, and the result is the engine's document (docs/engine.md). They only read the dump: the engine's
    /// <c>extract</c>, <c>object</c>'s <c>save</c> and <c>read-memory</c>'s <c>save</c>, which write files, come through
    /// <see cref="SaveModules"/>, <see cref="SaveObject"/> and <see cref="SaveMemory"/>, which choose the files themselves.
    /// </summary>
    public static IReadOnlyList<string> EngineMethods { get; } =
    [
        EngineProtocol.Modules, EngineProtocol.Threads, EngineProtocol.Locks, EngineProtocol.Types, EngineProtocol.Objects, EngineProtocol.Handles,
        EngineProtocol.Finalizer, EngineProtocol.Segments, EngineProtocol.Exceptions, EngineProtocol.ReadObject, EngineProtocol.CompareObjects, EngineProtocol.Stack,
        EngineProtocol.ReadMethod, EngineProtocol.Decompile, EngineProtocol.Metadata, EngineProtocol.Usages, EngineProtocol.Roots, EngineProtocol.Referrers, EngineProtocol.Retained, EngineProtocol.WhatIf, EngineProtocol.Memory,
        EngineProtocol.Runtime, EngineProtocol.WhatIs, EngineProtocol.ReadMemory, EngineProtocol.ThreadPool, EngineProtocol.Timers, EngineProtocol.Async,
        EngineProtocol.Strings, EngineProtocol.Fields, EngineProtocol.SyncBlocks, EngineProtocol.VerifyHeap, EngineProtocol.OutOfMemory,
    ];

    /// <summary>The request methods a host of this version serves.</summary>
    public static IReadOnlyList<string> Methods { get; } = [Initialize, Rules, Open, Analyze, Diff, Explain, Ask, Models, PullModel, SaveModules, SaveObject, SaveMemory, DumpsBeside, DumpsIn, Reproduce, Queries, ReadyQuery, Close, .. EngineMethods];
}

/// <summary>What the host is, returned by <see cref="HostProtocol.Initialize"/>.</summary>
public sealed record HostInfo
{
    /// <summary>Version of DumpMiner that runs the host and its engines.</summary>
    public required string HostVersion { get; init; }

    /// <summary>Version of the host protocol, <see cref="HostProtocol.Version"/>.</summary>
    public required string ProtocolVersion { get; init; }

    /// <summary>Version of the JSON documents the host returns.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The request methods the host serves.</summary>
    public required IReadOnlyList<string> Methods { get; init; }

    /// <summary>This host.</summary>
    public static HostInfo Current { get; } = new()
    {
        HostVersion = ToolInfo.Current.Version,
        ProtocolVersion = HostProtocol.Version,
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Methods = HostProtocol.Methods,
    };
}

/// <summary>Parameters of <see cref="HostProtocol.Open"/>.</summary>
public sealed record OpenParams
{
    /// <summary>Full path of the dump, on this machine.</summary>
    public required string Path { get; init; }

    /// <summary>Full path of the folder with the program's files, on this machine, for the code the dump leaves to them; null for none.</summary>
    public string? ProgramFolder { get; init; }
}

/// <summary>Result of <see cref="HostProtocol.Open"/>.</summary>
public sealed record OpenResult
{
    /// <summary>Names the dump in later requests, until it is closed.</summary>
    public required string Handle { get; init; }

    /// <summary>The dump information of <c>dumpminer info --json</c>.</summary>
    public required DumpInfo Info { get; init; }

    /// <summary>Why <see cref="HostProtocol.Diff"/> would leave the dump out of a comparison; null when it would compare it.</summary>
    public required CompareShortfall? NotCompared { get; init; }
}

/// <summary>Parameters of a request on one open dump.</summary>
public sealed record HandleParams
{
    /// <summary>The handle <see cref="HostProtocol.Open"/> returned.</summary>
    public required string Handle { get; init; }
}

/// <summary>Parameters of <see cref="HostProtocol.ReadyQuery"/>.</summary>
public sealed record ReadyQueryParams
{
    /// <summary>The handle <see cref="HostProtocol.Open"/> returned.</summary>
    public required string Handle { get; init; }

    /// <summary>The query's name.</summary>
    public required string Ready { get; init; }

    /// <summary>Its parameters, as <c>dumpminer query --set</c> takes them: <c>items=5000</c>.</summary>
    public IReadOnlyList<string> Set { get; init; } = [];

    /// <summary>A group of the query's answer, as the answer lists it, to list its objects; null for the query itself.</summary>
    public HeapQueryGroup? Group { get; init; }

    /// <summary>Objects or groups left out before those listed.</summary>
    public int Skip { get; init; }

    /// <summary>Most objects or groups to list; 0 for all.</summary>
    public int Top { get; init; } = new HeapQueryOptions().Top;
}

/// <summary>Parameters of <see cref="HostProtocol.DumpsIn"/>.</summary>
public sealed record FolderParams
{
    /// <summary>Full path of the folder, on this machine.</summary>
    public required string Folder { get; init; }
}

/// <summary>Parameters of <see cref="HostProtocol.Analyze"/>.</summary>
public sealed record AnalyzeParams
{
    /// <summary>The handle <see cref="HostProtocol.Open"/> returned.</summary>
    public required string Handle { get; init; }

    /// <summary>IDs of the rules to run; null for all.</summary>
    public IReadOnlyList<string>? Rules { get; init; }

    /// <summary>The most expensive rules to run; null for all.</summary>
    public RuleCost? MaxCost { get; init; }

    /// <summary>Most seconds the analysis may take; null for the host's limit on every request.</summary>
    public double? TimeLimitSeconds { get; init; }
}

/// <summary>Parameters of <see cref="HostProtocol.Diff"/>, with the defaults of <c>dumpminer diff</c>.</summary>
public sealed record DiffParams
{
    /// <summary>Handles of the open dumps to compare, oldest first: at least two, each once.</summary>
    public required IReadOnlyList<string> Handles { get; init; }

    /// <summary>Whether to compare what keeps the objects alive as well as their types, which takes a second pass over each heap.</summary>
    public bool Owners { get; init; } = true;

    /// <summary>A type or an owner grows when its bytes rise in every interval by their share of this many bytes.</summary>
    public long MinBytes { get; init; } = DiffOptions.DefaultMinBytes;

    /// <summary>A type or an owner grows when its count rises in every interval by its share of this many objects.</summary>
    public long MinCount { get; init; } = DiffOptions.DefaultMinCount;

    /// <summary>Most changed types, and as many owners, to list, growing ones first; 0 lists all.</summary>
    public int Top { get; init; } = DiffOptions.DefaultTop;
}

/// <summary>Parameters of <see cref="HostProtocol.SaveModules"/>.</summary>
public sealed record SaveModulesParams
{
    /// <summary>The open dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Full path of the folder the user chose, on this machine; the modules go into a new folder inside it.</summary>
    public required string Folder { get; init; }

    /// <summary>Only modules whose file name contains one of these, ignoring case; empty for all.</summary>
    public IReadOnlyList<string> Names { get; init; } = [];

    /// <summary>Only the modules loaded at these addresses, as the module report gives them; not with <see cref="Names"/>.</summary>
    public IReadOnlyList<string> ImageBases { get; init; } = [];
}

/// <summary>Parameters of <see cref="HostProtocol.Reproduce"/>, with the command-line tool's defaults.</summary>
public sealed record ReproduceParams
{
    /// <summary>The most seconds a rerun may take.</summary>
    public const int MaxTimeLimitSeconds = 300;

    /// <summary>The open dump.</summary>
    public required string Handle { get; init; }

    /// <summary>The managed ID of the thread whose exception to run again; null for the crash's thread, else the first with an exception.</summary>
    public int? Thread { get; init; }

    /// <summary>The only frame to run, by position in the exception's stack trace; null for every frame of the program.</summary>
    public int? Frame { get; init; }

    /// <summary>Full path of a folder the user chose with the program's build to run; null for the dump's own build.</summary>
    public string? Program { get; init; }

    /// <summary>Full path of a folder the user chose with a fixed build, to run each frame that reproduces again with; null for none.</summary>
    public string? Fixed { get; init; }

    /// <summary>Seconds each rerun may take, from 1 to <see cref="MaxTimeLimitSeconds"/>.</summary>
    public int TimeLimitSeconds { get; init; } = (int)ReproduceOptions.DefaultTimeLimit.TotalSeconds;
}

/// <summary>Parameters of <see cref="HostProtocol.SaveObject"/>.</summary>
public sealed record SaveObjectParams
{
    /// <summary>The open dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Where the object starts: <c>0x</c> and hexadecimal digits.</summary>
    public required string Address { get; init; }

    /// <summary>Full path of the folder the user chose, on this machine; the file goes into a folder for the dump inside it.</summary>
    public required string Folder { get; init; }

    /// <summary>Whether to write the object as the heap stores it, also for a string or an array.</summary>
    public bool Raw { get; init; }
}

/// <summary>Parameters of <see cref="HostProtocol.SaveMemory"/>.</summary>
public sealed record SaveMemoryParams
{
    /// <summary>The open dump.</summary>
    public required string Handle { get; init; }

    /// <summary>The first address to save: <c>0x</c> and hexadecimal digits.</summary>
    public required string Address { get; init; }

    /// <summary>Bytes to save, from 1 to <see cref="MemoryReadReport.MaxLength"/>.</summary>
    public required int Length { get; init; }

    /// <summary>Full path of the folder the user chose, on this machine; the file goes into a folder for the dump inside it.</summary>
    public required string Folder { get; init; }

    /// <summary>Whether to write zeros for the bytes the dump does not hold, rather than refuse to save the range.</summary>
    public bool FillUnreadable { get; init; }
}

/// <summary>
/// Parameters of <see cref="HostProtocol.Explain"/>: what to ask, what to send, and which model to ask, with the
/// command-line tool's options and defaults. API keys never come from the page: the host reads them from its environment.
/// </summary>
public sealed record ExplainParams
{
    /// <summary>The most characters of <see cref="Question"/>.</summary>
    public const int MaxQuestionLength = 2000;

    /// <summary>The handle <see cref="HostProtocol.Open"/> returned; the dump must have been analysed.</summary>
    public required string Handle { get; init; }

    /// <summary>The user's question; null to explain the verdict and the findings.</summary>
    public string? Question { get; init; }

    /// <summary>Findings to explain, such as <c>F1</c>; null or empty for all of them.</summary>
    public IReadOnlyList<string>? FindingIds { get; init; }

    /// <summary>Whether to send exception messages, which are text from the process's memory.</summary>
    public bool IncludeExceptionMessages { get; init; }

    /// <summary>Whether to send file paths found in the report's text as they are.</summary>
    public bool IncludePaths { get; init; }

    /// <summary>Whether to ask the model; false prepares what would be sent and sends nothing.</summary>
    public bool Send { get; init; }

    /// <summary><c>ollama</c> or <c>openai</c>; null for the environment's choice, else Ollama.</summary>
    public string? Provider { get; init; }

    /// <summary>The model's name; null for the environment's choice, else the provider's default.</summary>
    public string? Model { get; init; }

    /// <summary>
    /// The API's base URL; null for the environment's choice, else the provider's own. The app sends only to a model on
    /// this machine or to api.openai.com.
    /// </summary>
    public string? Endpoint { get; init; }
}

/// <summary>
/// Parameters of <see cref="HostProtocol.Ask"/>: the question, what tool results may keep, and which model to ask, with
/// the defaults of <c>dumpminer investigate</c>. API keys never come from the page.
/// </summary>
public sealed record AskParams
{
    /// <summary>The handle <see cref="HostProtocol.Open"/> returned; the dump must have been analysed.</summary>
    public required string Handle { get; init; }

    /// <summary>The question, at most <see cref="ExplainParams.MaxQuestionLength"/> characters.</summary>
    public required string Question { get; init; }

    /// <summary>What the question is about, which the model is shown first; null for the whole dump.</summary>
    public InvestigationPlace? Place { get; init; }

    /// <summary>
    /// Whether the question follows the dump's conversation; false starts a new one, which ends the one before. A
    /// conversation continues only with the model and the privacy settings it started with.
    /// </summary>
    public bool Continue { get; init; }

    /// <summary>The most tool calls the model may choose for this question, from 0 to 24.</summary>
    public int MaxToolCalls { get; init; } = DumpMiner.AI.Investigator.DefaultMaxToolCalls;

    /// <summary>Whether tool results keep file paths.</summary>
    public bool IncludePaths { get; init; }

    /// <summary>Whether tool results keep exception messages, which are text from the process's memory.</summary>
    public bool IncludeExceptionMessages { get; init; }

    /// <summary>Whether tool results keep the text of strings and the elements of arrays, which can hold secrets.</summary>
    public bool IncludeObjectContents { get; init; }

    /// <summary>
    /// Whether to ask the model; false makes the opening calls and prepares the first request without sending it, and
    /// starts no conversation. Only a new conversation can be prepared.
    /// </summary>
    public bool Send { get; init; }

    /// <summary><c>ollama</c> or <c>openai</c>; null for the environment's choice, else Ollama.</summary>
    public string? Provider { get; init; }

    /// <summary>The model's name; null for the environment's choice, else the provider's default.</summary>
    public string? Model { get; init; }

    /// <summary>The API's base URL; null for the environment's choice. Only a model on this machine or api.openai.com.</summary>
    public string? Endpoint { get; init; }
}

/// <summary>
/// Parameters of <see cref="HostProtocol.AskProgressNotification"/>: a tool call that starts, one that ended, or a
/// request to the model that is being sent; exactly one of them is set.
/// </summary>
public sealed record AskProgress
{
    /// <summary>The ID of the ask request this progress belongs to.</summary>
    public required JsonElement RequestId { get; init; }

    /// <summary>The dump the question is about.</summary>
    public required string Handle { get; init; }

    /// <summary>A tool call that starts, with the reason the model gave; null otherwise.</summary>
    public InvestigationCall? Calling { get; init; }

    /// <summary>A tool call that ended, as the investigation's steps list it; null otherwise.</summary>
    public InvestigationStep? Called { get; init; }

    /// <summary>The number, from 1, of the request to the model being sent for this question; null otherwise.</summary>
    public int? Asking { get; init; }
}

/// <summary>Parameters of <see cref="HostProtocol.Models"/>: the provider to ask, as in <see cref="ExplainParams"/>.</summary>
public sealed record ModelsParams
{
    /// <summary><c>ollama</c> or <c>openai</c>; null for the environment's choice, else Ollama.</summary>
    public string? Provider { get; init; }

    /// <summary>
    /// The API's base URL; null for the environment's choice, else the provider's own. Only a server on this machine or
    /// api.openai.com.
    /// </summary>
    public string? Endpoint { get; init; }
}

/// <summary>Parameters of <see cref="HostProtocol.ShellApiKey"/>.</summary>
public sealed record ShellApiKeyParams
{
    /// <summary>The token the shell gave the host when it started it, in <see cref="HostSettings.ShellToken"/>.</summary>
    public required string Token { get; init; }

    /// <summary>The key the person saved; null when none is saved, or when it could not be read.</summary>
    public string? Key { get; init; }

    /// <summary>Why the saved key could not be read; null when it was read, or none is saved.</summary>
    public string? Error { get; init; }
}

/// <summary>Parameters of <see cref="HostProtocol.PullModel"/>.</summary>
public sealed record PullModelParams
{
    /// <summary>The model to download: the default Ollama model.</summary>
    public required string Model { get; init; }
}

/// <summary>Parameters of <see cref="HostProtocol.PullModelProgressNotification"/>: a step of a download.</summary>
public sealed record PullModelProgress
{
    /// <summary>The ID of the pullModel request this progress belongs to.</summary>
    public required JsonElement RequestId { get; init; }

    /// <summary>The step.</summary>
    public required PullProgress Step { get; init; }
}

/// <summary>
/// Parameters of <see cref="HostProtocol.AnalyzeProgressNotification"/>: a rule that completed, with its outcome and
/// findings, or a stage of rules of one cost that completed, with the verdict so far.
/// </summary>
public sealed record AnalysisProgress
{
    /// <summary>The ID of the analyze request this progress belongs to.</summary>
    public required JsonElement RequestId { get; init; }

    /// <summary>The dump being analysed.</summary>
    public required string Handle { get; init; }

    /// <summary>The outcome of a rule that completed; null for a stage.</summary>
    public RuleRun? Run { get; init; }

    /// <summary>The findings the rule reported; empty for a stage.</summary>
    public IReadOnlyList<Finding> Findings { get; init; } = [];

    /// <summary>The cost of the stage that completed; null for a rule.</summary>
    public RuleCost? StageCost { get; init; }

    /// <summary>The verdict at the end of the stage; null for a rule.</summary>
    public Verdict? Verdict { get; init; }
}

/// <summary>
/// Serializes the host protocol's own messages, and refuses parameters it does not know. The documents in results are
/// serialized with <see cref="AnalysisJsonContext"/>, as the CLI writes them.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(HostInfo))]
[JsonSerializable(typeof(OpenParams))]
[JsonSerializable(typeof(OpenResult))]
[JsonSerializable(typeof(HandleParams))]
[JsonSerializable(typeof(AnalyzeParams))]
[JsonSerializable(typeof(DiffParams))]
[JsonSerializable(typeof(ExplainParams))]
[JsonSerializable(typeof(SaveModulesParams))]
[JsonSerializable(typeof(SaveObjectParams))]
[JsonSerializable(typeof(SaveMemoryParams))]
[JsonSerializable(typeof(ReproduceParams))]
[JsonSerializable(typeof(ReadyQueryParams))]
[JsonSerializable(typeof(DumpFolder))]
[JsonSerializable(typeof(FolderParams))]
[JsonSerializable(typeof(DumpList))]
[JsonSerializable(typeof(AnalysisProgress))]
[JsonSerializable(typeof(AskParams))]
[JsonSerializable(typeof(AskProgress))]
[JsonSerializable(typeof(ModelsParams))]
[JsonSerializable(typeof(ModelList))]
[JsonSerializable(typeof(PullModelParams))]
[JsonSerializable(typeof(PullModelProgress))]
[JsonSerializable(typeof(ShellApiKeyParams))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(Empty))]
public sealed partial class HostJsonContext : JsonSerializerContext;
