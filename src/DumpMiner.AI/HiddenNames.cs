// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;

namespace DumpMiner.AI;

/// <summary>
/// Hides from the model the names that the dumped program wrote as sentences, and shows the words of the model's
/// answers and calls again in their place.
/// </summary>
/// <remarks>
/// A program names its own types, methods and fields, and the metadata of .NET holds any text as a name, so a name can
/// tell a model reading the dump what to conclude. Each part of such a name that holds words, between the dots and
/// brackets of the name, is shown as <c>Hidden1</c>, <c>Hidden2</c>, ..., the same part as the same placeholder in every
/// result, also where DumpMiner's own sentences quote the name. The model can still name what it means; the words are
/// put back before a call runs and in the investigation it returns, but never in what is sent to the model.
/// </remarks>
internal sealed partial class HiddenNames
{
    /// <summary>The prefix of a placeholder.</summary>
    public const string Prefix = "Hidden";

    // Spaces inside a name, other than those after the commas of a list of generic arguments, that make it a sentence.
    // A thread name such as ".NET Long Running Task" has three.
    private const int SentenceSpaces = 5;

    // Properties of DumpMiner's results that hold a name read from the dump, or a list of them.
    private static readonly FrozenSet<string> NameProperties = FrozenSet.Create(
        StringComparer.Ordinal,
        "id", "type", "name", "field", "method", "module", "frames", "objectType", "elementType", "declaringType", "enumMember", "entryAssembly", "operationName");

    private readonly Dictionary<string, string> _placeholders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _words = new(StringComparer.Ordinal);

    /// <summary>Whether a name has been hidden.</summary>
    public bool Any => _words.Count > 0;

    /// <summary>
    /// The result with each part of a name that reads as a sentence replaced by its placeholder, wherever it appears;
    /// the result itself when it has none.
    /// </summary>
    public JsonNode Hide(JsonNode document)
    {
        string json = document.ToJsonString();
        foreach (string name in Names(document, property: null))
        {
            if (IsSentence(name))
            {
                foreach (string part in WordParts(name))
                {
                    Register(part, json);
                }
            }
        }

        return _placeholders.Count == 0 ? document : Map(document, Replace)!;
    }

    /// <summary>The model's arguments with the words of each placeholder put back.</summary>
    public JsonObject Show(JsonObject arguments) => Any ? (JsonObject)Map(arguments, Show)! : arguments;

    /// <summary>
    /// The investigation with the words of each placeholder put back in everything but what was sent to the model,
    /// which keeps the placeholders it showed.
    /// </summary>
    public Investigation Show(Investigation investigation)
    {
        if (!Any)
        {
            return investigation;
        }

        JsonObject node = JsonSerializer.SerializeToNode(investigation, AnalysisJsonContext.Default.Investigation)!.AsObject();
        JsonNode? sent = node["sent"];
        node.Remove("sent");
        var shown = (JsonObject)Map(node, Show)!;
        shown["sent"] = sent;
        return shown.Deserialize(AnalysisJsonContext.Default.Investigation)!;
    }

    /// <summary>Whether a name has so many spaces between words that it is a sentence rather than a name.</summary>
    internal static bool IsSentence(string name)
    {
        int spaces = 0;
        for (int i = 0; i < name.Length; i++)
        {
            if (char.IsControl(name[i]))
            {
                return true;
            }

            if (char.IsWhiteSpace(name[i]) && (i == 0 || name[i - 1] != ','))
            {
                spaces++;
            }
        }

        return spaces >= SentenceSpaces;
    }

    /// <summary>The parts of a name, between its dots and brackets, that hold more than one word.</summary>
    internal static IEnumerable<string> WordParts(string name) =>
        Separators().Split(name).Select(p => p.Trim()).Where(p => p.Any(char.IsWhiteSpace));

    private void Register(string part, string json)
    {
        if (_placeholders.ContainsKey(part))
        {
            return;
        }

        // A placeholder the dump already shows would be taken for that name.
        int number = _placeholders.Count;
        string placeholder;
        do
        {
            placeholder = string.Create(CultureInfo.InvariantCulture, $"{Prefix}{++number}");
        }
        while (_words.ContainsKey(placeholder) || json.Contains(placeholder, StringComparison.Ordinal));

        _placeholders.Add(part, placeholder);
        _words.Add(placeholder, part);
    }

    // The longest part first, so that a part that holds a shorter one is replaced whole.
    private string Replace(string text)
    {
        if (!_placeholders.Keys.Any(text.Contains))
        {
            return text;
        }

        var builder = new StringBuilder(text);
        foreach ((string part, string placeholder) in _placeholders.OrderByDescending(p => p.Key.Length))
        {
            builder.Replace(part, placeholder);
        }

        return builder.ToString();
    }

    private string Show(string text) => Placeholder().Replace(text, m => _words.GetValueOrDefault(m.Value, m.Value));

    // The values of name properties, and the texts of a message's arguments, which are the names its text quotes.
    private static IEnumerable<string> Names(JsonNode? node, string? property, bool argument = false) => node switch
    {
        JsonObject obj => obj.SelectMany(p => Names(p.Value, p.Key, argument)),
        JsonArray array => array.SelectMany(item => Names(item, property, argument: property == "arguments")),
        JsonValue value when property is not null && (NameProperties.Contains(property) || (argument && property == "text")) && Text(value) is { } text => [text],
        _ => [],
    };

    private static string? Text(JsonValue value) => value.TryGetValue(out string? text) ? text : null;

    private static JsonNode? Map(JsonNode? node, Func<string, string> map) => node switch
    {
        null => null,
        JsonObject obj => new JsonObject(obj.Select(p => KeyValuePair.Create(p.Key, Map(p.Value, map)))),
        JsonArray array => new JsonArray([.. array.Select(item => Map(item, map))]),
        JsonValue value when Text(value) is { } text => JsonValue.Create(map(text)),
        _ => node.DeepClone(),
    };

    [GeneratedRegex(@"[.+<>\[\](),`]")]
    private static partial Regex Separators();

    [GeneratedRegex($@"\b{Prefix}\d+\b")]
    private static partial Regex Placeholder();
}
