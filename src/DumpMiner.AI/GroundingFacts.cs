// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DumpMiner.AI;

/// <summary>The addresses, threads, numbers and texts that a set of cited items contains.</summary>
internal sealed class GroundingFacts
{
    private readonly HashSet<string> _addresses = new(StringComparer.Ordinal);
    private readonly HashSet<long> _threads = [];
    private readonly List<string> _texts = [];
    private readonly List<double> _numbers = [];
    private readonly List<double> _totals = [];

    // The properties that hold a total a statement may give a share of: "99% of the live heap", "72% of private memory".
    private static readonly FrozenSet<string> Totals = FrozenSet.Create(
        StringComparer.Ordinal, "liveBytes", "liveObjects", "privateBytes", "committedBytes", "managedHeapBytes");

    /// <summary>Whether <paramref name="address"/>, in the form <see cref="Mentions.Addresses"/> returns, appears.</summary>
    public bool HasAddress(string address) => _addresses.Contains(address);

    /// <summary>Whether a managed or OS thread with this number appears.</summary>
    public bool HasThread(long id) => _threads.Contains(id);

    /// <summary>
    /// Whether a number these facts hold is what <paramref name="quantity"/> states: within the precision it is written
    /// with, within a tenth when it is approximate, or past its bound. The numbers are the values, the numbers in texts
    /// with their units, a fraction as a percentage, and how many items each list holds. Any number computed from them,
    /// such as a sum, is not among them: with enough numbers to choose from, almost any would be.
    /// </summary>
    public bool HasNumber(Quantity quantity) => quantity.Candidates.Any(candidate => quantity.Bound switch
    {
        Bound.AtLeast => _numbers.Exists(n => n >= candidate.Value - candidate.Tolerance),
        Bound.AtMost => _numbers.Exists(n => n > 0 && n <= candidate.Value + candidate.Tolerance),
        _ => _numbers.Exists(n => Math.Abs(n - candidate.Value) <= candidate.Tolerance),
    });

    /// <summary>
    /// Whether <paramref name="quantity"/> is a percentage that one of these numbers is of a total these facts hold, such
    /// as "23% of the live heap". Only the share of a total counts: from any two of a few numbers, most percentages form.
    /// </summary>
    public bool HasShare(Quantity quantity) =>
        quantity is { IsPercentage: true, Bound: Bound.Exact or Bound.About } && quantity.Candidates.Any(candidate =>
            _totals.Exists(total => total > 0 && _numbers.Exists(n => n <= total && Math.Abs((100 * n / total) - candidate.Value) <= candidate.Tolerance)));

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
                _numbers.Add(array.Count);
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
                _numbers.AddRange(Mentions.Numbers(text));
                break;
            case JsonValue value when value.GetValueKind() == JsonValueKind.Number && double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number):
                _numbers.Add(number);
                if (property is not null && Totals.Contains(property))
                {
                    _totals.Add(number);
                }

                if (number is > 0 and < 1)
                {
                    _numbers.Add(number * 100);
                }

                if (property is "managedThreadId" or "osThreadId" && long.TryParse(value.ToJsonString(), CultureInfo.InvariantCulture, out long id))
                {
                    _threads.Add(id);
                    if (property == "osThreadId")
                    {
                        // Debuggers show OS thread IDs in hexadecimal.
                        _addresses.Add(string.Create(CultureInfo.InvariantCulture, $"0x{id:x}"));
                    }
                }

                break;
        }
    }

    private static string? StringOf(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
}
