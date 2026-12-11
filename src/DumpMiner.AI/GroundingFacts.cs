// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DumpMiner.AI;

/// <summary>The addresses, threads and texts that a set of cited items contains.</summary>
internal sealed class GroundingFacts
{
    private readonly HashSet<string> _addresses = new(StringComparer.Ordinal);
    private readonly HashSet<long> _threads = [];
    private readonly List<string> _texts = [];

    /// <summary>Whether <paramref name="address"/>, in the form <see cref="Mentions.Addresses"/> returns, appears.</summary>
    public bool HasAddress(string address) => _addresses.Contains(address);

    /// <summary>Whether a managed or OS thread with this number appears.</summary>
    public bool HasThread(long id) => _threads.Contains(id);

    /// <summary>
    /// Whether a text contains <paramref name="name"/> from the start of a name, so "Monitor.Enter" matches a frame of
    /// "System.Threading.Monitor.Enter" and "Printer.Print" does not match "LabelPrinter.Print".
    /// A method also matches the type the compiler made for it: "LabelPrinter.PrintAsync" is in "LabelPrinter+&lt;PrintAsync&gt;d__0",
    /// its state machine, as a reader of the dump would name it.
    /// </summary>
    public bool HasName(string name)
    {
        int dot = name.LastIndexOf('.');
        string? generated = dot > 0 && dot < name.Length - 1 ? $"{name[..dot]}+<{name[(dot + 1)..]}>" : null;
        return _texts.Exists(text => Contains(text, name) || (generated is not null && Contains(text, generated)));
    }

    // From the start of a name, so that "Printer.Print" is not in "LabelPrinter.Print".
    private static bool Contains(string text, string name)
    {
        for (int at = text.IndexOf(name, StringComparison.Ordinal); at >= 0; at = text.IndexOf(name, at + 1, StringComparison.Ordinal))
        {
            if (at == 0 || !(char.IsLetterOrDigit(text[at - 1]) || text[at - 1] == '_'))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Adds what <paramref name="node"/> and everything below it contains.</summary>
    public void Collect(JsonNode? node, string? property = null)
    {
        switch (node)
        {
            case JsonObject obj:
                if (StringOf(obj["kind"]) == "thread" && long.TryParse(StringOf(obj["id"]), CultureInfo.InvariantCulture, out long thread))
                {
                    _threads.Add(thread);
                }

                foreach (var (key, child) in obj)
                {
                    Collect(child, key);
                }

                break;
            case JsonArray array:
                foreach (JsonNode? child in array)
                {
                    Collect(child, property);
                }

                break;
            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                string text = value.GetValue<string>();
                _texts.Add(text);
                _addresses.UnionWith(Mentions.Addresses(text));
                _threads.UnionWith(Mentions.Threads(text));
                break;
            case JsonValue value when property is "managedThreadId" or "osThreadId" && long.TryParse(value.ToJsonString(), CultureInfo.InvariantCulture, out long id):
                _threads.Add(id);
                if (property == "osThreadId")
                {
                    // Debuggers show OS thread IDs in hexadecimal.
                    _addresses.Add(string.Create(CultureInfo.InvariantCulture, $"0x{id:x}"));
                }

                break;
        }
    }

    private static string? StringOf(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
}
