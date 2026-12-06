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

    /// <summary>Whether a text contains <paramref name="name"/>, so "Monitor.Enter" matches a frame of "System.Threading.Monitor.Enter".</summary>
    public bool HasName(string name) => _texts.Exists(text => text.Contains(name, StringComparison.Ordinal));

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
