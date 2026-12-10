// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DumpMiner.Evaluation;

/// <summary>
/// Renames what gives a corpus dump away as a test of one problem: the corpus's namespaces, the class of each scenario
/// (<c>DeadlockScenario</c>), the host that runs it, and the methods that arrange it. A model that reads
/// <c>DeadlockScenario</c> on a stack needs no investigation. Every name maps back, so that the model's arguments reach
/// the dump as it is and its conclusion is scored against the labels.
/// </summary>
/// <remarks>
/// Names are whole identifiers: <c>DumpMiner.Corpus.Scenarios</c> becomes <c>Shop</c>, the rest of
/// <c>DumpMiner.Corpus</c> becomes <c>ShopApp</c>, an identifier that contains "scenario" becomes <c>Runner</c>,
/// <c>RunnerContext</c> or <c>Workload</c>, <c>Workload2</c>, ..., and one that starts with <c>Arrange</c> becomes
/// <c>Setup</c>, <c>Setup2</c>, .... Domain names such as <c>Banking.Account</c> stay: they are what a real program
/// would show. One instance serves one case; it is not thread-safe.
/// </remarks>
public sealed partial class NeutralNames
{
    private const string Scenarios = "DumpMiner.Corpus.Scenarios";
    private const string Corpus = "DumpMiner.Corpus";

    private static readonly Dictionary<string, string> Fixed = new(StringComparer.Ordinal)
    {
        [Scenarios] = "Shop",
        [Corpus] = "ShopApp",
        ["ScenarioHost"] = "Runner",
        ["ScenarioContext"] = "RunnerContext",
    };

    private readonly Dictionary<string, string> _masked = new(Fixed, StringComparer.Ordinal);
    private readonly Dictionary<string, string> _restored = Fixed.ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);
    private int _workloads;
    private int _setups;

    /// <summary>Each neutral name given so far, with the name it stands for.</summary>
    public IReadOnlyDictionary<string, string> Restored => _restored;

    /// <summary>Renames every identifier of <paramref name="text"/> that gives the corpus away.</summary>
    /// <exception cref="NeutralNameException">The text already holds one of the neutral names, so it could not be told apart.</exception>
    public string Mask(string text) => Name().Replace(text, m => MaskName(m.Value));

    /// <summary>Gives back the names that <see cref="Mask(string)"/> replaced. Names it never gave are left as they are.</summary>
    public string Restore(string text) => Identifier().Replace(text, m => _restored.GetValueOrDefault(m.Value, m.Value));

    /// <summary>A copy of <paramref name="node"/> with every string value and property name masked.</summary>
    /// <exception cref="NeutralNameException">The node already holds one of the neutral names.</exception>
    public JsonNode? Mask(JsonNode? node) => Map(node, Mask);

    /// <summary>A copy of <paramref name="node"/> with every string value and property name restored.</summary>
    public JsonNode? Restore(JsonNode? node) => Map(node, Restore);

    private string MaskName(string name)
    {
        if (_masked.TryGetValue(name, out string? neutral))
        {
            return neutral;
        }

        if (_restored.ContainsKey(name) || NeutralShape().IsMatch(name))
        {
            throw new NeutralNameException($"The dump already names {name}, so it cannot be renamed apart from the names that hide the corpus.");
        }

        if (name.Contains("scenario", StringComparison.OrdinalIgnoreCase))
        {
            neutral = Numbered("Workload", ref _workloads);
        }
        else if (name.StartsWith("Arrange", StringComparison.Ordinal))
        {
            neutral = Numbered("Setup", ref _setups);
        }
        else
        {
            return name;
        }

        _masked.Add(name, neutral);
        _restored.Add(neutral, name);
        return neutral;
    }

    private static string Numbered(string name, ref int count) => ++count == 1 ? name : $"{name}{count}";

    private static JsonNode? Map(JsonNode? node, Func<string, string> map) => node switch
    {
        null => null,
        JsonObject obj => new JsonObject(obj.Select(p => KeyValuePair.Create(map(p.Key), Map(p.Value, map)))),
        JsonArray array => new JsonArray([.. array.Select(item => Map(item, map))]),
        JsonValue value when value.TryGetValue(out string? text) => JsonValue.Create(map(text)),
        _ => node.DeepClone(),
    };

    // An identifier, or one of the two namespaces as a whole, so that each maps to a single neutral identifier.
    [GeneratedRegex(@"(?<![\w.])DumpMiner\.Corpus\.Scenarios(?!\w)|(?<![\w.])DumpMiner\.Corpus(?!\w)|[A-Za-z_]\w*")]
    private static partial Regex Name();

    [GeneratedRegex(@"[A-Za-z_]\w*")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"^(?:Shop|ShopApp|Runner|RunnerContext|Workload\d*|Setup\d*)$")]
    private static partial Regex NeutralShape();
}

/// <summary>A dump already holds a name that <see cref="NeutralNames"/> gives, so its names cannot be told apart.</summary>
public sealed class NeutralNameException : Exception
{
    /// <summary>Creates the exception.</summary>
    public NeutralNameException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public NeutralNameException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and the error that caused it.</summary>
    public NeutralNameException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
