// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Analysis;

namespace DumpMiner.Engine;

/// <summary>
/// The engine host protocol: a host (the MCP server, a desktop app) runs one engine process per open dump and talks
/// to it with JSON-RPC 2.0, one UTF-8 JSON object per line, over the engine's standard input and output. The engine
/// writes logs to standard error. Results are DumpMiner's JSON documents, unredacted. See <c>docs/engine.md</c>.
/// </summary>
public static class EngineProtocol
{
    /// <summary>Version of this protocol; a host refuses an engine with another one.</summary>
    public const string Version = "1";

    /// <summary>First request: returns <see cref="EngineInfo"/>.</summary>
    public const string Initialize = "initialize";

    /// <summary>Opens the engine's dump: <see cref="OpenRequest"/> in, <see cref="DumpInfo"/> out.</summary>
    public const string Open = "open";

    /// <summary>Analyses the open dump: <see cref="AnalyzeRequest"/> in, <see cref="AnalysisReport"/> out.</summary>
    public const string Analyze = "analyze";

    /// <summary>Lists the open dump's modules: <see cref="ModulesRequest"/> in, <see cref="Modules.ModuleReport"/> out.</summary>
    public const string Modules = "modules";

    /// <summary>Notification from the engine while an analysis runs, with <see cref="AnalyzeProgress"/>.</summary>
    public const string AnalyzeProgressNotification = "analyze/progress";

    /// <summary>Notification from the host that cancels a request: <c>{"id": ...}</c>.</summary>
    public const string CancelRequest = "$/cancelRequest";

    /// <summary>JSON-RPC error code of a request that failed; its <c>data</c> is an <see cref="ErrorDetail"/>.</summary>
    public const int RequestFailed = -32000;

    /// <summary>
    /// Environment variable that names a method on which the engine fails fast, so that hosts can test how they
    /// handle an engine that dies, as it does when the runtime's DAC crashes on a damaged dump.
    /// </summary>
    public const string CrashOnVariable = "DUMPMINER_ENGINE_CRASH_ON";

    /// <summary>
    /// Environment variable that names a method on which the engine stops responding and ignores cancellation, so that
    /// hosts can test how they handle an engine that hangs, as native code can on a damaged dump.
    /// </summary>
    public const string HangOnVariable = "DUMPMINER_ENGINE_HANG_ON";

    /// <summary>The request methods an engine of this version serves.</summary>
    public static IReadOnlyList<string> Methods { get; } = [Initialize, Open, Analyze, Modules];
}

/// <summary>What an engine is, returned by <see cref="EngineProtocol.Initialize"/>.</summary>
public sealed record EngineInfo
{
    /// <summary>Version of DumpMiner that runs the engine.</summary>
    public required string EngineVersion { get; init; }

    /// <summary>Version of the engine host protocol, <see cref="EngineProtocol.Version"/>.</summary>
    public required string ProtocolVersion { get; init; }

    /// <summary>Version of the JSON documents the engine returns.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The request methods the engine serves.</summary>
    public required IReadOnlyList<string> Methods { get; init; }

    /// <summary>This build's engine.</summary>
    public static EngineInfo Current { get; } = new()
    {
        EngineVersion = ToolInfo.Current.Version,
        ProtocolVersion = EngineProtocol.Version,
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Methods = EngineProtocol.Methods,
    };
}

/// <summary>Parameters of <see cref="EngineProtocol.Open"/>: the dump and how to find its DAC.</summary>
public sealed record OpenRequest
{
    /// <summary>Path of the dump.</summary>
    public required string Path { get; init; }

    /// <summary>Whether DAC signatures are checked on Windows.</summary>
    public bool VerifyDacSignature { get; init; } = true;

    /// <summary>Symbol servers to download DACs and missing module images from; null for the default.</summary>
    public IReadOnlyList<Uri>? SymbolServers { get; init; }

    /// <summary>Directory for downloaded symbol files; null for the default.</summary>
    public string? SymbolCache { get; init; }

    /// <summary>Whether to use only this machine and the symbol cache.</summary>
    public bool Offline { get; init; }
}

/// <summary>Parameters of <see cref="EngineProtocol.Analyze"/>.</summary>
public sealed record AnalyzeRequest
{
    /// <summary>IDs of the rules to run; null runs every rule.</summary>
    public IReadOnlyList<string>? Rules { get; init; }

    /// <summary>The most expensive rules to run.</summary>
    public RuleCost MaxCost { get; init; } = RuleCost.Heap;
}

/// <summary>Parameters of <see cref="EngineProtocol.Modules"/>.</summary>
public sealed record ModulesRequest
{
    /// <summary>Only modules whose file name contains one of these, ignoring case; empty for all.</summary>
    public IReadOnlyList<string> Names { get; init; } = [];
}

/// <summary>
/// Progress of an analysis, sent as <see cref="EngineProtocol.AnalyzeProgressNotification"/>: either a rule's
/// outcome, or the verdict at the end of a stage of rules of one cost.
/// </summary>
public sealed record AnalyzeProgress
{
    /// <summary>ID of the analyze request this progress belongs to.</summary>
    public required long RequestId { get; init; }

    /// <summary>The outcome of a rule that completed; null for a stage.</summary>
    public RuleRun? Run { get; init; }

    /// <summary>The cost of the stage that completed; null for a rule.</summary>
    public RuleCost? StageCost { get; init; }

    /// <summary>The verdict at the end of the stage; null for a rule.</summary>
    public Verdict? Verdict { get; init; }
}

/// <summary>Serializes the engine protocol's own messages; results use <see cref="AnalysisJsonContext"/>.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(EngineInfo))]
[JsonSerializable(typeof(OpenRequest))]
[JsonSerializable(typeof(AnalyzeRequest))]
[JsonSerializable(typeof(ModulesRequest))]
[JsonSerializable(typeof(AnalyzeProgress))]
[JsonSerializable(typeof(ErrorDetail))]
[JsonSerializable(typeof(EmptyRequest))]
public sealed partial class EngineJsonContext : JsonSerializerContext;

/// <summary>Parameters of a method that takes none.</summary>
public sealed record EmptyRequest;
