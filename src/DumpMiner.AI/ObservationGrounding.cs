// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DumpMiner.AI;

/// <summary>
/// What an investigating model was shown, by the IDs it can cite: each tool result as <c>O1</c>, <c>O2</c>, ..., and
/// inside the results, the analysis's findings (<c>F1</c>), evidence (<c>E1</c>) and rules (<c>DM0001</c>).
/// </summary>
/// <remarks>
/// Only the analysis of the opening names findings and evidence, so their IDs mean the same in every result. A finding
/// or rule also stands for the items it refers to, as in the report: its evidence, and a rule's findings.
/// </remarks>
internal sealed partial class ObservationGrounding : IGrounding
{
    private readonly Dictionary<string, List<JsonNode>> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _references = new(StringComparer.Ordinal);

    // The results each ID was shown in: a result's own ID, and each finding, evidence item and rule inside it.
    private readonly Dictionary<string, List<string>> _shownIn = new(StringComparer.Ordinal);
    private string _adding = "";

    /// <summary>Adds the result shown to the model as <paramref name="observationId"/>.</summary>
    public void Add(string observationId, JsonNode shown)
    {
        _adding = observationId;
        Item(observationId).Add(shown);
        Index(shown);
        Given.Collect(shown);
    }

    /// <summary>
    /// The results that hold the items with <paramref name="ids"/> and the items they refer to, as <see cref="NodesOf"/>
    /// finds them, in the order they are first reached. Unknown IDs add nothing.
    /// </summary>
    public IReadOnlyList<string> ResultsOf(IEnumerable<string> ids)
    {
        List<string> results = [];
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(ids.Reverse());
        while (pending.TryPop(out string? id))
        {
            if (!visited.Add(id) || !_shownIn.TryGetValue(id, out List<string>? shownIn))
            {
                continue;
            }

            results.AddRange(shownIn.Where(r => !results.Contains(r)));
            foreach (string reference in _references.GetValueOrDefault(id) ?? [])
            {
                pending.Push(reference);
            }
        }

        return results;
    }

    /// <inheritdoc/>
    public GroundingFacts Given { get; } = new();

    /// <inheritdoc/>
    public bool Contains(string id) => _items.ContainsKey(id);

    /// <inheritdoc/>
    public IEnumerable<string> IdsIn(string text) => CitableId().Matches(text).Select(m => m.Value);

    /// <inheritdoc/>
    public GroundingFacts FactsOf(IEnumerable<string> ids)
    {
        var facts = new GroundingFacts();
        foreach (JsonNode node in NodesOf(ids))
        {
            facts.Collect(node);
        }

        return facts;
    }

    /// <summary>The items with <paramref name="ids"/>, with the items they refer to. Unknown IDs add nothing.</summary>
    public IEnumerable<JsonNode> NodesOf(IEnumerable<string> ids)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(ids);
        while (pending.TryPop(out string? id))
        {
            if (!visited.Add(id) || !_items.TryGetValue(id, out List<JsonNode>? nodes))
            {
                continue;
            }

            foreach (JsonNode node in nodes)
            {
                yield return node;
            }

            foreach (string reference in _references.GetValueOrDefault(id) ?? [])
            {
                pending.Push(reference);
            }
        }
    }

    private List<JsonNode> Item(string id)
    {
        if (!_items.TryGetValue(id, out List<JsonNode>? nodes))
        {
            _items[id] = nodes = [];
        }

        if (!_shownIn.TryGetValue(id, out List<string>? shownIn))
        {
            _shownIn[id] = shownIn = [];
        }

        if (!shownIn.Contains(_adding))
        {
            shownIn.Add(_adding);
        }

        return nodes;
    }

    private void Index(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                // A finding or a listed evidence item: {"id": "F1", ...}.
                if (Text(obj["id"]) is { } id && ReportItem().IsMatch(id))
                {
                    Register(id, obj);
                }

                // A rule's outcome: {"ruleId": "DM0003", "outcome": ...}. A finding names its rule too, but is not one.
                if (Text(obj["ruleId"]) is { } ruleId && obj.ContainsKey("outcome"))
                {
                    Register(ruleId, obj);
                }

                foreach (var (key, child) in obj)
                {
                    // Evidence keyed by its ID: {"evidence": {"E1": {...}}}.
                    if (child is JsonObject && EvidenceId().IsMatch(key))
                    {
                        Register(key, child);
                    }

                    Index(child);
                }

                break;
            case JsonArray array:
                foreach (JsonNode? child in array)
                {
                    Index(child);
                }

                break;
        }
    }

    private void Register(string id, JsonNode node)
    {
        Item(id).Add(node);
        if (!_references.TryGetValue(id, out HashSet<string>? references))
        {
            _references[id] = references = new HashSet<string>(StringComparer.Ordinal);
        }

        if (node is not JsonObject obj)
        {
            return;
        }

        foreach (string list in (ReadOnlySpan<string>)["evidenceIds", "findingIds"])
        {
            if (obj[list] is JsonArray referenced)
            {
                references.UnionWith(referenced.Select(Text).OfType<string>());
            }
        }

        // A finding's message names evidence by argument; a rule outcome's message is plain text.
        if (obj["message"] is JsonObject message && message["arguments"] is JsonArray arguments)
        {
            references.UnionWith(arguments.Select(a => Text(a?["evidenceId"])).OfType<string>());
        }
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    [GeneratedRegex(@"\b(?:[OEF][1-9]\d*|DM\d{4})\b")]
    private static partial Regex CitableId();

    [GeneratedRegex(@"^[EF][1-9]\d*$")]
    private static partial Regex ReportItem();

    [GeneratedRegex(@"^E[1-9]\d*$")]
    private static partial Regex EvidenceId();
}
