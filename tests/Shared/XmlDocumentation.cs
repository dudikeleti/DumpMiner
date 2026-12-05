// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DumpMiner.Tests;

/// <summary>Reads summaries from the XML documentation files of the assemblies that declare the types.</summary>
internal sealed partial class XmlDocumentation
{
    private readonly ConcurrentDictionary<Assembly, Dictionary<string, XElement>> _members = new();

    public string? Type(Type type) => Summary(type.Assembly, $"T:{type.FullName}");

    public string? Member(MemberInfo member) => member switch
    {
        PropertyInfo p => Summary(p.DeclaringType!.Assembly, $"P:{p.DeclaringType.FullName}.{p.Name}") ?? RecordParameter(p),
        FieldInfo f => Summary(f.DeclaringType!.Assembly, $"F:{f.DeclaringType.FullName}.{f.Name}"),
        _ => null,
    };

    // Positional records document their properties as <param> tags on the type.
    private string? RecordParameter(PropertyInfo property) =>
        Members(property.DeclaringType!.Assembly).GetValueOrDefault($"T:{property.DeclaringType.FullName}")?
            .Elements("param")
            .FirstOrDefault(p => (string?)p.Attribute("name") == property.Name) is { } param
            ? Text(param)
            : null;

    private string? Summary(Assembly assembly, string id) =>
        Members(assembly).GetValueOrDefault(id)?.Element("summary") is { } summary ? Text(summary) : null;

    // Framework assemblies ship without their XML files at run time; their types stay undescribed.
    private Dictionary<string, XElement> Members(Assembly assembly) => _members.GetOrAdd(assembly, static a =>
        Path.ChangeExtension(a.Location, ".xml") is var path && File.Exists(path)
            ? XDocument.Load(path).Descendants("member").ToDictionary(m => (string)m.Attribute("name")!, StringComparer.Ordinal)
            : []);

    private static string Text(XElement element)
    {
        string text = string.Concat(element.Nodes().Select(node => node switch
        {
            XText t => t.Value,
            XElement { Name.LocalName: "see" or "seealso" } see => (string?)see.Attribute("langword") ?? ShortName((string?)see.Attribute("cref")),
            XElement e => e.Value,
            _ => string.Empty,
        }));
        return Whitespace().Replace(text, " ").Trim();
    }

    private static string ShortName(string? cref) => cref is null ? string.Empty : cref[(cref.LastIndexOf('.') + 1)..];

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
