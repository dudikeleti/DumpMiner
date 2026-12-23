// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;

namespace DumpMiner.AI;

/// <summary>
/// The places that results show, by what a statement can name them by: an address, a managed thread ID, a code name or
/// a finding or evidence ID, each with the kind of place the result shows it as.
/// </summary>
internal sealed partial class PlaceIndex
{
    private readonly Dictionary<string, (PlaceKind Kind, string Value)> _addresses = new(StringComparer.Ordinal);
    private readonly HashSet<long> _threads = [];
    private readonly Dictionary<string, (PlaceKind Kind, string Value)> _names = new(StringComparer.Ordinal);
    private readonly HashSet<string> _items = new(StringComparer.Ordinal);

    // Properties that hold the full name of a type.
    private static readonly string[] TypeProperties = ["type", "objectType", "elementType", "declaringType"];

    private PlaceIndex()
    {
    }

    /// <summary>Indexes <paramref name="nodes"/>, with names read through <paramref name="show"/>.</summary>
    public static PlaceIndex Of(IEnumerable<JsonNode> nodes, Func<string, string> show)
    {
        var index = new PlaceIndex();
        foreach (JsonNode node in nodes)
        {
            index.Walk(node, null, show);
        }

        return index;
    }

    /// <summary>The places <paramref name="text"/> names that the indexed results show, in the order the text names them.</summary>
    public IReadOnlyList<Mention> Find(string text)
    {
        List<Mention> mentions = [];
        foreach ((string address, int start, int length) in Mentions.AddressSpans(text))
        {
            if (_addresses.TryGetValue(address, out var place))
            {
                mentions.Add(new Mention { Text = text.Substring(start, length), Start = start, Kind = place.Kind, Value = place.Value });
            }
        }

        foreach ((long id, int start, int length) in Mentions.ThreadSpans(text))
        {
            if (_threads.Contains(id))
            {
                mentions.Add(new Mention { Text = text.Substring(start, length), Start = start, Kind = PlaceKind.Thread, Value = id.ToString(CultureInfo.InvariantCulture) });
            }
        }

        foreach ((string id, int start) in Mentions.ItemSpans(text))
        {
            if (_items.Contains(id))
            {
                mentions.Add(new Mention { Text = id, Start = start, Kind = id[0] == 'F' ? PlaceKind.Finding : PlaceKind.Evidence, Value = id });
            }
        }

        foreach ((string name, int start) in Mentions.NameSpans(text))
        {
            if (Named(name) is { } place)
            {
                mentions.Add(new Mention { Text = name, Start = start, Kind = place.Kind, Value = place.Value });
            }
        }

        mentions.Sort((a, b) => a.Start.CompareTo(b.Start));
        return mentions;
    }

    // A name as the results write it, or the end of one, as in "Ledger.Transfer" for "Shop.Ledger.Transfer": the start of
    // a name, such as "Shop.Ledger", names its namespace or type, not the method.
    private (PlaceKind Kind, string Value)? Named(string name)
    {
        if (_names.TryGetValue(name, out var exact))
        {
            return exact;
        }

        string suffix = "." + name;
        (PlaceKind Kind, string Value)? found = null;
        foreach ((string full, var place) in _names)
        {
            if (full.EndsWith(suffix, StringComparison.Ordinal) && (found is null || Rank(place.Kind) < Rank(found.Value.Kind)))
            {
                found = place;
            }
        }

        return found;
    }

    private void Walk(JsonNode? node, string? property, Func<string, string> show)
    {
        switch (node)
        {
            case JsonObject obj:
                Place(obj, property, show);
                foreach (var (key, child) in obj)
                {
                    if (child is JsonObject && EvidenceId().IsMatch(key))
                    {
                        _items.Add(key);
                    }

                    Walk(child, key, show);
                }

                break;
            case JsonArray array:
                foreach (JsonNode? child in array)
                {
                    Walk(child, property, show);
                }

                break;
        }
    }

    // What one object of a result shows: a subject, a frame, a method, an object, a module, a type or a thread.
    private void Place(JsonObject obj, string? property, Func<string, string> show)
    {
        string? id = Text(obj["id"]);
        if (id is not null && Item().IsMatch(id))
        {
            _items.Add(id);
        }

        switch (Text(obj["kind"]), id)
        {
            case ("thread", { } threadId) when long.TryParse(threadId, NumberStyles.None, CultureInfo.InvariantCulture, out long managed):
                _threads.Add(managed);
                break;
            case ("type", { } type):
                Name(show(type), PlaceKind.Type, show(type));
                break;
            case ("module", { } module):
                Name(show(module), PlaceKind.Module, show(module));
                break;
            case ("object", { } address):
                Address(address, PlaceKind.HeapObject, address);
                break;
            // A value of a field, as a query of the heap shows it.
            case ("object", null) when Text(obj["text"]) is { } referenced && ObjectReport.TryParseAddress(referenced, out _):
                Address(referenced, PlaceKind.HeapObject, referenced);
                break;
        }

        string? method = Text(obj["name"]) ?? Text(obj["method"]);
        if (Text(obj["methodDesc"]) is { } methodDesc)
        {
            Address(methodDesc, PlaceKind.Method, methodDesc);
            if (method is not null)
            {
                Name(show(method), PlaceKind.Method, methodDesc);
            }
        }

        if (Text(obj["instructionPointer"]) is { } instructionPointer)
        {
            Address(instructionPointer, PlaceKind.Method, instructionPointer);
            if (method is not null)
            {
                Name(show(method), PlaceKind.Method, instructionPointer);
            }
        }

        if (Text(obj["address"]) is { } objectAddress && (TypeProperties.Any(p => obj[p] is JsonValue) || property == "arguments"))
        {
            Address(objectAddress, PlaceKind.HeapObject, objectAddress);
        }

        if (Text(obj["example"]) is { } example && ObjectReport.TryParseAddress(example, out _))
        {
            Address(example, PlaceKind.HeapObject, example);
        }

        if (Text(obj["imageBase"]) is { } imageBase && Text(obj["name"]) is { } file)
        {
            Address(imageBase, PlaceKind.Module, show(file));
            Name(show(file), PlaceKind.Module, show(file));
        }

        foreach (string typeProperty in TypeProperties)
        {
            if (Text(obj[typeProperty]) is { } type)
            {
                Name(show(type), PlaceKind.Type, show(type));
            }
        }

        if (Text(obj["module"]) is { } moduleName)
        {
            Name(show(moduleName), PlaceKind.Module, show(moduleName));
        }

        if (obj["managedThreadId"] is JsonValue managedThreadId && managedThreadId.GetValueKind() == JsonValueKind.Number && managedThreadId.TryGetValue(out long thread))
        {
            _threads.Add(thread);
        }
    }

    private void Address(string text, PlaceKind kind, string value)
    {
        if (Mentions.Addresses(text).FirstOrDefault() is { } address && !_addresses.ContainsKey(address))
        {
            _addresses[address] = (kind, value);
        }
    }

    // A name that stands for several kinds of place stands for the one ranked first.
    private void Name(string name, PlaceKind kind, string value)
    {
        if (!_names.TryGetValue(name, out var known) || Rank(kind) < Rank(known.Kind))
        {
            _names[name] = (kind, value);
        }
    }

    private static int Rank(PlaceKind kind) => kind switch
    {
        PlaceKind.Type => 0,
        PlaceKind.Method => 1,
        _ => 2,
    };

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    [GeneratedRegex(@"^[EF][1-9]\d*$")]
    private static partial Regex Item();

    [GeneratedRegex(@"^E[1-9]\d*$")]
    private static partial Regex EvidenceId();
}
