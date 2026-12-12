// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.AI;

/// <summary>What a model was given, by the IDs it can cite, so <see cref="StatementCheck"/> can check its statements.</summary>
internal interface IGrounding
{
    /// <summary>Whether <paramref name="id"/> is an ID the model was given.</summary>
    bool Contains(string id);

    /// <summary>The IDs that <paramref name="text"/> names, in the forms the model was given.</summary>
    IEnumerable<string> IdsIn(string text);

    /// <summary>What the items with <paramref name="ids"/> contain, with the items they refer to. Unknown IDs add nothing.</summary>
    GroundingFacts FactsOf(IEnumerable<string> ids);

    /// <summary>What everything the model was given contains, cited or not.</summary>
    GroundingFacts Given { get; }
}
