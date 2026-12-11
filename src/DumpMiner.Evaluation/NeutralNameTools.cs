// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Analysis;

namespace DumpMiner.Evaluation;

/// <summary>
/// The tools of a corpus dump as an investigating model sees them: every result with <see cref="NeutralNames"/>
/// applied, and every argument the model gives mapped back before the call.
/// </summary>
/// <param name="inner">The dump's tools.</param>
/// <param name="names">The case's names; read it after the investigation to restore the conclusion.</param>
public sealed class NeutralNameTools(IInvestigationTools inner, NeutralNames names) : IInvestigationTools
{
    /// <inheritdoc/>
    public string DumpName => names.Mask(inner.DumpName);

    /// <inheritdoc/>
    public IReadOnlyList<InvestigationTool> Tools => inner.Tools;

    /// <inheritdoc/>
    public async Task<ToolObservation> CallAsync(string tool, JsonObject arguments, CancellationToken cancellationToken)
    {
        var restored = (JsonObject)names.Restore(arguments)!;
        ToolObservation observation = await inner.CallAsync(tool, restored, cancellationToken).ConfigureAwait(false);
        return new ToolObservation(
            names.Mask(observation.Document),
            observation.Error is { } error ? error with { Message = names.Mask(error.Message), Hint = error.Hint is null ? null : names.Mask(error.Hint) } : null);
    }
}
