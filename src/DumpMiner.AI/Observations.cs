// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;

namespace DumpMiner.AI;

/// <summary>
/// Turns tool results into what a model reads: the same JSON without what only programs use, with each stack frame as
/// one string, and arrays shortened until the result fits the share of the context one result may take.
/// </summary>
internal static class Observations
{
    /// <summary>Most characters one result may take; arrays are shortened from the end until it fits.</summary>
    public const int MaxCharacters = 12_000;

    // The content goes to a model, not into HTML, so "<", ">" and "+" in type names stay readable and cheap.
    private static readonly JsonSerializerOptions Compact = new() { WriteIndented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // Properties that only a program needs: versions and handles, raw instruction pointers, OS thread IDs (findings and
    // subjects name managed threads), signatures, links to documentation, and message templates that repeat the text.
    private static readonly FrozenSet<string> Dropped = FrozenSet.Create(
        StringComparer.Ordinal,
        "schemaVersion", "handle", "instructionPointer", "stackSignature", "signatureVersion", "osThreadId", "helpUri", "template");

    /// <summary>
    /// The part of <paramref name="document"/> a model reads, and whether arrays were shortened to fit in
    /// <paramref name="maxCharacters"/>. A result without arrays to shorten can stay longer.
    /// </summary>
    public static (JsonNode Shown, bool Truncated) Shown(JsonNode document, int maxCharacters = MaxCharacters)
    {
        JsonNode shown = Strip(document.DeepClone())!;
        bool truncated = false;
        while (shown.ToJsonString(Compact).Length > maxCharacters && Longest(shown) is { } array)
        {
            int keep = array.Count / 2;
            while (array.Count > keep)
            {
                array.RemoveAt(array.Count - 1);
            }

            truncated = true;
        }

        return (shown, truncated);
    }

    /// <summary>The error a failed call returned, as a model reads it.</summary>
    public static JsonNode Shown(ErrorDetail error) => new JsonObject
    {
        ["error"] = new JsonObject
        {
            ["code"] = AnalysisJsonContext.Wire(error.Code),
            ["message"] = error.Message,
            ["hint"] = error.Hint,
        },
    };

    /// <summary>Compact JSON of <paramref name="node"/>.</summary>
    public static string Json(JsonNode node) => node.ToJsonString(Compact);

    private static JsonNode? Strip(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj when IsFrame(obj):
                string name = obj["name"]?.GetValue<string>() ?? "?";
                return obj["kind"]?.GetValue<string>() is "managed" or null ? name : $"[{obj["kind"]!.GetValue<string>()}] {name}";
            case JsonObject obj:
                foreach (string key in obj.Select(p => p.Key).ToArray())
                {
                    if (Dropped.Contains(key) || obj[key] is null || (key == "redactions" && obj[key] is JsonObject redactions && !Redacted(redactions)))
                    {
                        obj.Remove(key);
                    }
                    else if (key == "redactions")
                    {
                        Prune((JsonObject)obj[key]!);
                    }
                    else
                    {
                        JsonNode? stripped = Strip(obj[key]);
                        if (!ReferenceEquals(stripped, obj[key]))
                        {
                            obj[key] = stripped;
                        }
                    }
                }

                return obj;
            case JsonArray array:
                for (int i = 0; i < array.Count; i++)
                {
                    JsonNode? stripped = Strip(array[i]);
                    if (!ReferenceEquals(stripped, array[i]))
                    {
                        array[i] = stripped;
                    }
                }

                return array;
            default:
                return node;
        }
    }

    // A stack frame: {kind, name, module, instructionPointer}.
    private static bool IsFrame(JsonObject obj) => obj.ContainsKey("name") && obj.ContainsKey("kind") && obj.ContainsKey("instructionPointer");

    // Paths are always reduced by default, so only counts of what was left out tell a model something.
    private static bool Redacted(JsonObject redactions) => redactions.Any(p => p.Key != "paths" && p.Value is JsonValue v && v.TryGetValue(out long n) && n > 0);

    private static void Prune(JsonObject redactions)
    {
        foreach (string key in redactions.Where(p => p.Key == "paths" || p.Value is JsonValue v && v.TryGetValue(out long n) && n == 0).Select(p => p.Key).ToArray())
        {
            redactions.Remove(key);
        }
    }

    private static JsonArray? Longest(JsonNode node)
    {
        JsonArray? longest = null;
        int longestLength = 0;
        Visit(node);
        return longest;

        void Visit(JsonNode? current)
        {
            switch (current)
            {
                case JsonObject obj:
                    foreach (var (_, child) in obj)
                    {
                        Visit(child);
                    }

                    break;
                case JsonArray array:
                    if (array.Count > 1 && array.ToJsonString(Compact).Length is var length && length > longestLength)
                    {
                        longest = array;
                        longestLength = length;
                    }

                    foreach (JsonNode? child in array)
                    {
                        Visit(child);
                    }

                    break;
            }
        }
    }
}
