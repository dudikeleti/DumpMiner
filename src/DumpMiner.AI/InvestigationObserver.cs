// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;

namespace DumpMiner.AI;

/// <summary>
/// Told what an investigation does while it does it, so that a person can follow it. Names that the model was shown as
/// placeholders are shown with their words.
/// </summary>
public interface IInvestigationObserver
{
    /// <summary>A tool call starts.</summary>
    void Calling(InvestigationCall starting);

    /// <summary>A tool call ended, with what it gave.</summary>
    void Called(InvestigationStep ended);

    /// <summary>A request to the model starts; the first of a question is 1.</summary>
    void Asking(int request);
}

/// <summary>A tool call as it starts.</summary>
/// <param name="ObservationId">The ID its result will have: <c>O1</c>, <c>O2</c>, and so on.</param>
/// <param name="Origin">Who chose it.</param>
/// <param name="Tool">The tool, as the MCP server names it.</param>
/// <param name="Arguments">The arguments, as an object, without the dump's handle.</param>
/// <param name="Reason">Why the model asked for it, in its words; null for a call DumpMiner chose.</param>
public sealed record InvestigationCall(string ObservationId, StepOrigin Origin, string Tool, JsonElement Arguments, string? Reason);
