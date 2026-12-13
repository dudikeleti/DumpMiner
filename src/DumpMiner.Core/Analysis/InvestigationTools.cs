// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;

namespace DumpMiner.Analysis;

/// <summary>
/// The tools of one open dump, as an investigating model calls them: DumpMiner's MCP tools, with the dump's handle
/// filled in and the privacy settings of whoever opened the dump applied to every result.
/// </summary>
public interface IInvestigationTools
{
    /// <summary>
    /// The calls every investigation opens with, in order, each with the host's default arguments: the analysis, where
    /// the memory goes, what the threads do, which locks they wait for, what holds the heap, and which types fill it.
    /// </summary>
    static IReadOnlyList<string> OpeningCalls { get; } = ["analyze_dump", "get_memory", "list_threads", "list_locks", "get_retained", "list_types"];

    /// <summary>The dump's file name, without its directory.</summary>
    string DumpName { get; }

    /// <summary>
    /// The tools the model may ask for, in the order they are listed to it. Read after the opening calls, so that a host
    /// can leave out a tool the opening showed has nothing to give.
    /// </summary>
    IReadOnlyList<InvestigationTool> Tools { get; }

    /// <summary>
    /// The tools the model may ask for when it answers a question: <see cref="Tools"/>, and those that only a question
    /// is offered, such as a method's code. Read after the opening calls, as <see cref="Tools"/> is.
    /// </summary>
    IReadOnlyList<InvestigationTool> QuestionTools => Tools;

    /// <summary>
    /// Calls <paramref name="tool"/>: one of <see cref="Tools"/>, or one of <see cref="OpeningCalls"/>.
    /// Failures of the call are returned, not thrown.
    /// </summary>
    /// <param name="tool">The tool's MCP name.</param>
    /// <param name="arguments">The arguments, without the handle; a missing or null argument takes its default.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    Task<ToolObservation> CallAsync(string tool, JsonObject arguments, CancellationToken cancellationToken);

    /// <summary>
    /// The calls that show <paramref name="place"/>, in order, made after the analysis when a question is about it.
    /// DumpMiner chooses them, not the model, so an address the place names counts as shown. Empty when no tool shows
    /// such a place.
    /// </summary>
    IReadOnlyList<PlannedCall> PlaceCalls(InvestigationPlace place) => [];
}

/// <summary>A tool call that DumpMiner makes itself.</summary>
/// <param name="Tool">The tool's MCP name.</param>
/// <param name="Arguments">The arguments, without the handle.</param>
public sealed record PlannedCall(string Tool, JsonObject Arguments);

/// <summary>A tool an investigating model may ask for.</summary>
/// <param name="Name">The tool's MCP name.</param>
/// <param name="Description">What it does, as the MCP server describes it.</param>
/// <param name="Arguments">JSON Schema of its arguments, without the handle.</param>
public sealed record InvestigationTool(string Name, string Description, JsonElement Arguments);

/// <summary>The result of one tool call: a DumpMiner JSON document, or the error that replaced it.</summary>
/// <param name="Document">The result, after the privacy settings; null when the call failed.</param>
/// <param name="Error">Why the call failed; null when it succeeded.</param>
public sealed record ToolObservation(JsonNode? Document, ErrorDetail? Error);
