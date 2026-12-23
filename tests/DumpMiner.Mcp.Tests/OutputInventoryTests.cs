// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text.Json.Serialization.Metadata;
using DumpMiner.Analysis;
using DumpMiner.Mcp;

namespace DumpMiner.Tests.Mcp;

/// <summary>
/// Every property a tool result can carry, listed in <c>output-inventory.txt</c> with where its value comes from. A new
/// property fails this test until it is classified there, so nothing leaves through MCP without a privacy review.
/// </summary>
public sealed class OutputInventoryTests
{
    private const string InventoryFile = "tests/DumpMiner.Mcp.Tests/output-inventory.txt";

    /// <summary>Where a value comes from, which decides what the server must do before it leaves.</summary>
    private static readonly HashSet<string> Origins =
    [
        "generated",        // DumpMiner's own value: an id, a code, a count, a version, a flag.
        "generated-text",   // DumpMiner's own sentence, which can quote names read from the dump.
        "dump-name",        // A name, number or address read from the dump: verbatim, framed as untrusted data.
        "dump-text",        // Free text the dumped program wrote: withheld unless --include-exception-messages.
        "dump-contents",    // The text of a string or the bytes of an array: withheld unless --include-object-contents.
        "path",             // A file path: file name or <path> unless --include-paths.
    ];

    [Fact]
    public void Every_property_of_every_result_is_classified()
    {
        Dictionary<string, string> inventory = ReadInventory();
        SortedSet<string> properties = Properties();

        string[] unclassified = [.. properties.Where(p => !inventory.ContainsKey(p))];
        string[] stale = [.. inventory.Keys.Where(p => !properties.Contains(p))];

        Assert.True(unclassified.Length == 0, $"Classify these properties in {InventoryFile}:\n{string.Join('\n', unclassified)}");
        Assert.True(stale.Length == 0, $"Remove these properties, which no result carries any more, from {InventoryFile}:\n{string.Join('\n', stale)}");
        Assert.All(inventory, entry => Assert.Contains(entry.Value, Origins));
    }

    private static Dictionary<string, string> ReadInventory() =>
        RepositoryFiles.ReadText(InventoryFile)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith('#'))
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToDictionary(parts => parts[0], parts => parts[1], StringComparer.Ordinal);

    // Each leaf property as <declaring type>.<JSON name>; dictionary keys as <declaring type>.<JSON name>{key}.
    private static SortedSet<string> Properties()
    {
        var properties = new SortedSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<Type>();
        Type[] roots = [.. McpSchemas.All.Select(s => s.Root), typeof(RuleCatalog), typeof(QueryCatalog), typeof(ErrorReport)];
        foreach (Type root in roots)
        {
            Visit(root);
        }

        return properties;

        void Visit(Type type)
        {
            if (!seen.Add(type))
            {
                return;
            }

            JsonTypeInfo info = McpJsonContext.Default.GetTypeInfo(type) ?? throw new InvalidOperationException($"{type} is not in {nameof(McpJsonContext)}.");
            foreach (JsonDerivedType derived in info.PolymorphismOptions?.DerivedTypes ?? [])
            {
                Visit(derived.DerivedType);
            }

            if (info.Kind != JsonTypeInfoKind.Object)
            {
                return;
            }

            // A property that is never written has no getter here.
            foreach (JsonPropertyInfo property in info.Properties.Where(static p => p.Get is not null))
            {
                Type declaring = (property.AttributeProvider as MemberInfo)?.DeclaringType ?? type;
                string name = $"{declaring.Name}.{property.Name}";
                JsonTypeInfo value = McpJsonContext.Default.GetTypeInfo(property.PropertyType)!;
                if (value.Kind == JsonTypeInfoKind.Dictionary)
                {
                    properties.Add($"{name}{{key}}");
                }

                JsonTypeInfo leaf = value;
                while (leaf.Kind is JsonTypeInfoKind.Enumerable or JsonTypeInfoKind.Dictionary)
                {
                    leaf = McpJsonContext.Default.GetTypeInfo(leaf.ElementType!)!;
                }

                if (leaf.Kind == JsonTypeInfoKind.None && leaf.PolymorphismOptions is null)
                {
                    properties.Add(name);
                }
                else
                {
                    Visit(leaf.Type);
                }
            }
        }
    }
}
